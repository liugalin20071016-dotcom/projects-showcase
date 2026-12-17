/*
 * AAudio 全双工直通引擎。
 *
 * 只有一个实时线程：输出流的数据回调。回调里用 timeout=0 非阻塞地从输入流取
 * 同样多的帧，处理后写给输出（即 Oboe 的 FullDuplexStream 做法）。
 * 输入队列超过上限时丢掉多余的帧，所以端到端延迟不会越积越大。
 *
 * 指定了设备 id 时，设备一断开 AAudio 就会断流（而不是悄悄切回手机麦克风），
 * 错误码通过 poll 交给 Kotlin 层决定停止还是重开。
 *
 * 第二路输出（如蓝牙音箱，和手机扬声器一起放）：主回调把处理后的声音写进环形缓冲，
 * 第二路输出流在自己的回调里取。两路时钟不同步，水位偏离目标时每次回调丢/补 1 帧消化漂移。
 * 开了「两路同步」时，poll 里实测两路延迟，给快的一路补延迟（主路用延迟线，第二路抬高水位）。
 * 第二路出错只停它自己，主路照常。
 *
 * 第二路也可以是局域网里另一台装了本 App 的手机（接收模式）：发送线程从同一个环形缓冲取数据，
 * 每 5 ms 打一个 UDP 包发过去；对方每 500 ms 回报自己的播放延迟，用来算这一路的端到端延迟。
 */
#include <jni.h>
#include <aaudio/AAudio.h>
#include <android/log.h>
#include <arpa/inet.h>
#include <netinet/in.h>
#include <pthread.h>
#include <stdatomic.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <time.h>
#include <unistd.h>
#include "dsp.h"

#define TAG "LiveMicNative"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, TAG, __VA_ARGS__)

#define MAX_FRAMES 8192
#define IDLE_LEVEL 0.0056f   /* -45 dBFS */
#define RING 32768           /* 环形缓冲/延迟线长度，2 的幂；48 kHz 下约 680 ms */
#define RING_MASK (RING - 1)
#define MAX_ALIGN_MS 500
#define CAL_MAX (96000 * 3)  /* 校准录音最长 3 秒（按 96 kHz 留够） */
#define PULSE 4096           /* 校准提示音长度（帧），48 kHz 下约 85 ms */
#define CAL_N2 3             /* 第二路连放几声 */

enum { MODE_LOW = 0, MODE_BALANCED = 1, MODE_SAVER = 2 };
enum { ST_DRAIN, ST_CUSHION, ST_RUN };

/* poll 返回数组的下标，与 Kotlin 端 NativeEngine 保持一致 */
enum {
    S_RUNNING, S_IN_PEAK, S_OUT_PEAK, S_LATENCY_MS, S_NOTCHES, S_ERROR,
    S_IN_DEVICE, S_OUT_DEVICE, S_IN_EXCLUSIVE, S_OUT_EXCLUSIVE, S_QUIET_SEC,
    S_OUT_BUFFER, S_OUT_BURST, S_IN_BURST, S_STARVED, S_RATE,
    S_OUT2_DEVICE, S_OUT2_LATENCY_MS, S_ALIGN_MS, S_ERROR2, S_STARVED2,
    S_NET0,                     /* 每台外放手机 2 个值：状态、端到端延迟 ms */
    S_COUNT = S_NET0 + 2 * 4
};

/*
 * 局域网传输（与 Kotlin 端 ReceiverService / NetLink 一致，小端）。
 * 音频包头 40 字节：magic, seq, rate, u16 帧数, u16 配对码, i64 帧序号, i64 发送时刻, 保留 8。
 * 两路同步只在「只有一个第二路」（一个蓝牙音箱或一台外放手机）时做；一对多时各台收到就放，主路不延后。
 */
#define NET_MAX 4                     /* 最多同时外放到几台手机 */
#define NET_AUDIO_MAGIC 0x31414D4Cu   /* "LMA1" 音频包 */
#define NET_REPORT_MAGIC 0x31524D4Cu  /* "LMR1" 回报包：24 字节 */
#define NET_REJECT_MAGIC 0x31584D4Cu  /* "LMX1" 配对码不对 */
#define NET_HDR 40
#define NET_MAX_FRAMES 960
#define NET_TIMEOUT_NS 3000000000LL   /* 3 秒没回报就当对方没在收 */

enum { NET_UNUSED = -2, NET_REJECTED = -1, NET_SILENT = 0, NET_OK = 1 };

typedef struct {
    int sock;                   /* -1 表示这个位置没用 */
    uint16_t code;
    atomic_int rttUs, playUs;
    atomic_llong reportNs, rejectNs;
} NetTarget;

typedef struct {
    AAudioStream *in, *out;
    int32_t rate, outBurst, inBurst, cbFrames, cushion, mode;
    int state, drainCallbacks;
    int32_t lastXrun;
    float buf[MAX_FRAMES];
    float scratch[MAX_FRAMES];
    Chain chain;
    atomic_int running;
    atomic_int error;
    atomic_uint inPeakBits, outPeakBits;
    atomic_llong quietFrames;
    atomic_int starved;

    /* 主路延迟线（只有主回调读写） */
    float dly[RING];
    int64_t dlyPos;
    int32_t curDelay;
    atomic_int delayFrames;

    /* 第二路：主回调写 ring/ringW，第二路回调读并推进 ringR */
    AAudioStream *out2;
    float ring[RING];
    atomic_llong ringW, ringR;
    atomic_int ring2Target;     /* 第二路目标水位（帧）= 基础缓冲 + 对齐补偿 */
    int32_t ring2Base, ring2Slack, out2Burst;
    int out2State;
    atomic_int error2, starved2;
    int align;
    double diffEma;             /* 第二路比主路慢多少毫秒（平滑后） */
    int haveDiff;
    int64_t lastAlignNs;
    /*
     * 时间戳算不到的那部分延迟（实测 − 时间戳），由声学校准得出。
     * 蓝牙耳机/音箱内部的解码缓冲常常不在时间戳里（Pixel + FreeClip 2：时间戳 81 ms，耳机自报 300 ms）。
     */
    double offsetMs;

    /*
     * 局域网外放手机（与 out2 互不影响，可以同时有蓝牙音箱和几台手机）。
     * 一个发送线程从环形缓冲读（自己的读指针 netR，漂移由接收端消化），同一份数据发给每一台。
     */
    NetTarget net[NET_MAX];
    int netCount;
    pthread_t netThread;
    atomic_int netRun;
    atomic_llong netR;

    /*
     * 声学校准：主回调里录输入，按计划时刻（以输入帧计）在第二路放 CAL_N2 声、主路放 1 声扫频，
     * 录完后在调用线程里做互相关。第二路几声的间隔故意不等，只有几声在同一个延迟上同时对上才算数。
     */
    atomic_int calState;
    int32_t calLen;
    int64_t calPos;
    int64_t calAt2[CAL_N2], calAt1;
    float cal[CAL_MAX];
    float corr[CAL_MAX];
} Engine;

enum { CAL_IDLE, CAL_RUN, CAL_DONE };
static float g_pulse[PULSE];

static Engine g;
static pthread_mutex_t g_lock = PTHREAD_MUTEX_INITIALIZER;

static inline unsigned f2u(float f) { unsigned u; memcpy(&u, &f, sizeof u); return u; }
static inline float u2f(unsigned u) { float f; memcpy(&f, &u, sizeof f); return f; }

static inline void peak_hold(atomic_uint *a, float v) {
    if (v > u2f(atomic_load_explicit(a, memory_order_relaxed)))
        atomic_store_explicit(a, f2u(v), memory_order_relaxed);
}

static inline int64_t input_queued(void) {
    return AAudioStream_getFramesWritten(g.in) - AAudioStream_getFramesRead(g.in);
}

static inline float pulse_at(int64_t f, int64_t start) {
    int64_t k = f - start;
    return k >= 0 && k < PULSE ? g_pulse[k] : 0.f;
}

/* 校准期间：不放麦克风的声音，只在计划时刻放扫频；输入整段录下来 */
static void calibrate_step(float *out, int32_t n) {
    int64_t pos = g.calPos;
    int64_t keep = g.calLen - pos;
    if (keep > n) keep = n;
    if (keep > 0) memcpy(g.cal + pos, g.buf, sizeof(float) * (size_t) keep);

    int64_t w = atomic_load_explicit(&g.ringW, memory_order_relaxed);
    for (int32_t i = 0; i < n; i++) {
        float v = 0.f;
        for (int j = 0; j < CAL_N2; j++) v += pulse_at(pos + i, g.calAt2[j]);
        g.ring[(w + i) & RING_MASK] = v;
    }
    atomic_store_explicit(&g.ringW, w + n, memory_order_release);
    for (int32_t i = 0; i < n; i++) {
        out[i] = pulse_at(pos + i, g.calAt1);
        g.dly[(g.dlyPos + i) & RING_MASK] = 0.f;   /* 校准结束后不要放出校准前的旧声音 */
    }
    g.dlyPos += n;
    g.calPos = pos + n;
    if (g.calPos >= g.calLen) atomic_store_explicit(&g.calState, CAL_DONE, memory_order_release);
}

static aaudio_data_callback_result_t on_audio(AAudioStream *stream, void *user, void *data, int32_t n) {
    (void) stream; (void) user;
    float *out = (float *) data;
    if (n <= 0 || n > MAX_FRAMES) return AAUDIO_CALLBACK_RESULT_CONTINUE;

    switch (g.state) {
        case ST_DRAIN:   /* 丢掉启动阶段堆积的输入 */
            while (AAudioStream_read(g.in, g.scratch, MAX_FRAMES, 0) > 0) {}
            if (--g.drainCallbacks <= 0) g.state = ST_CUSHION;
            memset(out, 0, sizeof(float) * n);
            return AAUDIO_CALLBACK_RESULT_CONTINUE;
        case ST_CUSHION: /* 攒够一个输入块再开始，避免输入/输出节拍不同造成断续 */
            if (input_queued() < g.cushion + n) {
                memset(out, 0, sizeof(float) * n);
                return AAUDIO_CALLBACK_RESULT_CONTINUE;
            }
            g.state = ST_RUN;
            break;
        default:
            break;
    }

    aaudio_result_t got = AAudioStream_read(g.in, g.buf, n, 0);
    if (got < 0) {
        atomic_store(&g.error, got);
        memset(out, 0, sizeof(float) * n);
        return AAUDIO_CALLBACK_RESULT_STOP;
    }
    if (got < n) {
        memset(g.buf + got, 0, sizeof(float) * (n - got));
        atomic_fetch_add(&g.starved, 1);
        g.state = ST_CUSHION;
    } else {
        int64_t extra = input_queued() - (g.cushion + 2 * g.inBurst + n);
        if (extra > 0) {   /* 输入时钟比输出快：丢掉多余部分，保持延迟上限 */
            int32_t drop = (int32_t) (extra + g.inBurst);
            if (drop > MAX_FRAMES) drop = MAX_FRAMES;
            AAudioStream_read(g.in, g.scratch, drop, 0);
        }
    }

    if (atomic_load_explicit(&g.calState, memory_order_acquire) == CAL_RUN) {
        calibrate_step(out, n);
        return AAUDIO_CALLBACK_RESULT_CONTINUE;
    }

    float *proc = g.scratch;
    chain_process(&g.chain, g.buf, proc, n);

    /* 给第二路：写环形缓冲（没开第二路时也写，代价很小，开启时立刻有数据） */
    int64_t w = atomic_load_explicit(&g.ringW, memory_order_relaxed);
    for (int32_t i = 0; i < n; i++) g.ring[(w + i) & RING_MASK] = proc[i];
    atomic_store_explicit(&g.ringW, w + n, memory_order_release);

    /* 主路延迟线：对齐时延后输出；延迟量变化时在一个回调内交叉淡化，避免咔哒声 */
    int32_t d = atomic_load_explicit(&g.delayFrames, memory_order_relaxed);
    int64_t p = g.dlyPos;
    for (int32_t i = 0; i < n; i++) g.dly[(p + i) & RING_MASK] = proc[i];
    if (d == g.curDelay) {
        for (int32_t i = 0; i < n; i++) out[i] = g.dly[(p + i - d) & RING_MASK];
    } else {
        float step = 1.f / (float) n;
        for (int32_t i = 0; i < n; i++) {
            float t = (float) (i + 1) * step;
            out[i] = (1.f - t) * g.dly[(p + i - g.curDelay) & RING_MASK] + t * g.dly[(p + i - d) & RING_MASK];
        }
        g.curDelay = d;
    }
    g.dlyPos = p + n;

    peak_hold(&g.inPeakBits, g.chain.inPeak);
    peak_hold(&g.outPeakBits, g.chain.outPeak);
    if (g.chain.inPeak > IDLE_LEVEL) atomic_store_explicit(&g.quietFrames, 0, memory_order_relaxed);
    else atomic_fetch_add_explicit(&g.quietFrames, n, memory_order_relaxed);
    return AAUDIO_CALLBACK_RESULT_CONTINUE;
}

/*
 * 第二路输出回调。水位 = 环里还没取的帧数，目标是 ring2Target：
 *   - 差得多（刚启动、欠载、对齐补偿变大）：输出静音、不取数据，让水位涨上来；
 *   - 多得多（对齐补偿变小、第二路卡顿过）：直接跳到目标水位；
 *   - 小幅偏离（两路时钟漂移）：每次回调多取或少取 1 帧，听不出来。
 */
static aaudio_data_callback_result_t on_audio2(AAudioStream *stream, void *user, void *data, int32_t n) {
    (void) stream; (void) user;
    float *out = (float *) data;
    if (n <= 0 || n > MAX_FRAMES) return AAUDIO_CALLBACK_RESULT_CONTINUE;

    int64_t w = atomic_load_explicit(&g.ringW, memory_order_acquire);
    int64_t r = atomic_load_explicit(&g.ringR, memory_order_relaxed);
    int32_t target = atomic_load_explicit(&g.ring2Target, memory_order_relaxed);
    int64_t level = w - r;
    if (level < 0 || level > RING - MAX_FRAMES) { r = w; level = 0; g.out2State = ST_CUSHION; }

    if (g.out2State != ST_RUN || level < n) {
        if (g.out2State == ST_RUN) atomic_fetch_add(&g.starved2, 1);
        g.out2State = ST_CUSHION;
        if (level < target + n) {
            memset(out, 0, sizeof(float) * n);
            atomic_store_explicit(&g.ringR, r, memory_order_relaxed);
            return AAUDIO_CALLBACK_RESULT_CONTINUE;
        }
        g.out2State = ST_RUN;
    }

    int64_t over = level - n - target;
    if (over > g.ring2Slack * 4) {           /* 多太多：跳到目标水位 */
        r = w - target - n;
    } else if (over > g.ring2Slack) {        /* 略多：少输出 1 帧的量（跳过 1 帧） */
        r += 1;
    } else if (over < -g.ring2Slack * 4) {   /* 少太多：插一段静音让水位涨回来 */
        memset(out, 0, sizeof(float) * n);
        atomic_store_explicit(&g.ringR, r, memory_order_relaxed);
        return AAUDIO_CALLBACK_RESULT_CONTINUE;
    } else if (over < -g.ring2Slack) {       /* 略少：重复 1 帧 */
        out[0] = g.ring[(r - 1) & RING_MASK];
        for (int32_t i = 1; i < n; i++) out[i] = g.ring[(r + i - 1) & RING_MASK];
        atomic_store_explicit(&g.ringR, r + n - 1, memory_order_relaxed);
        return AAUDIO_CALLBACK_RESULT_CONTINUE;
    }
    for (int32_t i = 0; i < n; i++) out[i] = g.ring[(r + i) & RING_MASK];
    atomic_store_explicit(&g.ringR, r + n, memory_order_relaxed);
    return AAUDIO_CALLBACK_RESULT_CONTINUE;
}

/* user 非空表示第二路：它出错只停它自己 */
static void on_error(AAudioStream *stream, void *user, aaudio_result_t err) {
    (void) stream;
    LOGW("stream%s error %d (%s)", user ? "2" : "", err, AAudio_convertResultToText(err));
    atomic_store(user ? &g.error2 : &g.error, err);
}

static void *const SECOND = (void *) 1;

static aaudio_result_t open_stream_ex(aaudio_direction_t dir, int32_t deviceId, int32_t rate,
                                      aaudio_performance_mode_t perf, int exclusive,
                                      int voice, int32_t callbackFrames, void *user, AAudioStream **out);

static aaudio_result_t open_stream(aaudio_direction_t dir, int32_t deviceId, int32_t rate,
                                   aaudio_performance_mode_t perf, int exclusive,
                                   int voice, int32_t callbackFrames, AAudioStream **out) {
    return open_stream_ex(dir, deviceId, rate, perf, exclusive, voice, callbackFrames, NULL, out);
}

static aaudio_result_t open_stream_ex(aaudio_direction_t dir, int32_t deviceId, int32_t rate,
                                      aaudio_performance_mode_t perf, int exclusive,
                                      int voice, int32_t callbackFrames, void *user, AAudioStream **out) {
    AAudioStreamBuilder *b;
    aaudio_result_t r = AAudio_createStreamBuilder(&b);
    if (r != AAUDIO_OK) return r;
    AAudioStreamBuilder_setDirection(b, dir);
    if (deviceId > 0) AAudioStreamBuilder_setDeviceId(b, deviceId);
    if (rate > 0) AAudioStreamBuilder_setSampleRate(b, rate);
    AAudioStreamBuilder_setChannelCount(b, 1);
    AAudioStreamBuilder_setFormat(b, AAUDIO_FORMAT_PCM_FLOAT);
    AAudioStreamBuilder_setSharingMode(b, exclusive ? AAUDIO_SHARING_MODE_EXCLUSIVE : AAUDIO_SHARING_MODE_SHARED);
    AAudioStreamBuilder_setPerformanceMode(b, perf);
    if (dir == AAUDIO_DIRECTION_INPUT) {
        if (__builtin_available(android 28, *)) {
            aaudio_input_preset_t preset = AAUDIO_INPUT_PRESET_VOICE_RECOGNITION;
            if (voice) preset = AAUDIO_INPUT_PRESET_VOICE_COMMUNICATION;
            else if (__builtin_available(android 29, *)) preset = AAUDIO_INPUT_PRESET_VOICE_PERFORMANCE;
            AAudioStreamBuilder_setInputPreset(b, preset);
            if (voice) AAudioStreamBuilder_setSessionId(b, AAUDIO_SESSION_ID_ALLOCATE);
        }
    } else {
        if (__builtin_available(android 28, *)) {
            AAudioStreamBuilder_setUsage(b, AAUDIO_USAGE_MEDIA);
            AAudioStreamBuilder_setContentType(b, AAUDIO_CONTENT_TYPE_SPEECH);
        }
        AAudioStreamBuilder_setDataCallback(b, user ? on_audio2 : on_audio, user);
        if (callbackFrames > 0) AAudioStreamBuilder_setFramesPerDataCallback(b, callbackFrames);
    }
    AAudioStreamBuilder_setErrorCallback(b, on_error, user);
    r = AAudioStreamBuilder_openStream(b, out);
    AAudioStreamBuilder_delete(b);
    return r;
}

static void close_stream(AAudioStream **s) {
    if (!*s) return;
    AAudioStream_requestStop(*s);
    aaudio_stream_state_t next = AAUDIO_STREAM_STATE_UNINITIALIZED;
    AAudioStream_waitForStateChange(*s, AAUDIO_STREAM_STATE_STOPPING, &next, 200 * 1000000LL);
    AAudioStream_close(*s);
    *s = NULL;
}

static void reset_align_locked(void) {
    atomic_store(&g.delayFrames, 0);
    atomic_store(&g.ring2Target, g.ring2Base);
    g.haveDiff = 0;
    g.diffEma = 0;
    g.lastAlignNs = 0;
}

static int64_t now_ns(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (int64_t) ts.tv_sec * 1000000000LL + ts.tv_nsec;
}

/* 收某一台的回报 / 拒绝包（非阻塞，收到多少处理多少） */
static void net_poll_target(NetTarget *t) {
    uint8_t rep[64];
    ssize_t got;
    while ((got = recv(t->sock, rep, sizeof rep, MSG_DONTWAIT)) >= 8) {
        uint32_t magic;
        memcpy(&magic, rep, 4);
        int64_t now = now_ns();
        if (magic == NET_REJECT_MAGIC) { atomic_store(&t->rejectNs, now); continue; }
        if (magic != NET_REPORT_MAGIC || got < 24) continue;
        uint32_t playUs;
        int64_t echoNs, holdNs;
        memcpy(&playUs, rep + 4, 4);
        memcpy(&echoNs, rep + 8, 8);
        memcpy(&holdNs, rep + 16, 8);
        int64_t rtt = now - echoNs - holdNs;
        if (rtt > 0 && rtt < 2000000000LL) {
            int old = atomic_load(&t->rttUs);
            int us = (int) (rtt / 1000);
            atomic_store(&t->rttUs, old > 0 ? old + (us - old) / 4 : us);
        }
        atomic_store(&t->playUs, (int) playUs);
        atomic_store(&t->reportNs, now);
    }
}

/*
 * 局域网发送线程：每 2 ms 看一次环形缓冲，攒够 5 ms 就打包（int16，单声道），同一份发给每一台，
 * 只是包头里的配对码各填各的。校准期间发静音，免得外放手机也跟着响、干扰测量。
 */
static void *net_main(void *arg) {
    (void) arg;
    const int32_t frames = g.rate / 200 > NET_MAX_FRAMES ? NET_MAX_FRAMES : g.rate / 200;
    uint8_t pkt[NET_HDR + NET_MAX_FRAMES * 2];
    uint32_t seq = 0;
    int64_t r = atomic_load(&g.ringW);
    memset(pkt, 0, NET_HDR);
    while (atomic_load(&g.netRun)) {
        int64_t w = atomic_load_explicit(&g.ringW, memory_order_acquire);
        if (w - r > RING - MAX_FRAMES) r = w - frames;   /* 落后太多（线程被卡住过）就跳到最新 */
        while (w - r >= frames) {
            uint32_t magic = NET_AUDIO_MAGIC, rate = (uint32_t) g.rate;
            uint16_t nf = (uint16_t) frames;
            int64_t sendNs = now_ns();
            memcpy(pkt, &magic, 4);
            memcpy(pkt + 4, &seq, 4);
            memcpy(pkt + 8, &rate, 4);
            memcpy(pkt + 12, &nf, 2);
            memcpy(pkt + 16, &r, 8);
            memcpy(pkt + 24, &sendNs, 8);
            int16_t *pcm = (int16_t *) (pkt + NET_HDR);
            if (atomic_load(&g.calState) == CAL_RUN) {
                memset(pcm, 0, (size_t) frames * 2);
            } else {
                for (int32_t i = 0; i < frames; i++) {
                    float v = g.ring[(r + i) & RING_MASK] * 32767.f;
                    pcm[i] = (int16_t) (v > 32767.f ? 32767 : v < -32768.f ? -32768 : v);
                }
            }
            for (int k = 0; k < NET_MAX; k++) {
                NetTarget *t = &g.net[k];
                if (t->sock < 0) continue;
                memcpy(pkt + 14, &t->code, 2);
                send(t->sock, pkt, NET_HDR + frames * 2, MSG_DONTWAIT);
            }
            r += frames;
            seq++;
        }
        atomic_store(&g.netR, r);
        for (int k = 0; k < NET_MAX; k++) if (g.net[k].sock >= 0) net_poll_target(&g.net[k]);
        struct timespec ts = {0, 2 * 1000000L};
        nanosleep(&ts, NULL);
    }
    return NULL;
}

static void close_net_locked(void) {
    if (g.netCount > 0) {
        atomic_store(&g.netRun, 0);
        pthread_join(g.netThread, NULL);
    }
    for (int k = 0; k < NET_MAX; k++) {
        if (g.net[k].sock >= 0) close(g.net[k].sock);
        g.net[k].sock = -1;
    }
    g.netCount = 0;
}

static int net_state(const NetTarget *t) {
    if (t->sock < 0) return NET_UNUSED;
    int64_t now = now_ns();
    if (now - atomic_load(&t->reportNs) < NET_TIMEOUT_NS) return NET_OK;
    if (now - atomic_load(&t->rejectNs) < NET_TIMEOUT_NS) return NET_REJECTED;
    return NET_SILENT;
}

static void close_second_locked(void) {
    close_stream(&g.out2);
    atomic_store(&g.error2, 0);
    reset_align_locked();
}

static void stop_locked(void) {
    atomic_store(&g.running, 0);
    close_net_locked();
    close_second_locked();
    close_stream(&g.out);   /* 先关输出：回调线程会读输入流 */
    close_stream(&g.in);
}

/* 输出流里最近写入的一帧何时放出（CLOCK_MONOTONIC 纳秒），取不到返回 -1 */
static double present_ns(AAudioStream *s) {
    int64_t f, t;
    if (AAudioStream_getTimestamp(s, CLOCK_MONOTONIC, &f, &t) != AAUDIO_OK) return -1;
    return (double) t + (double) (AAudioStream_getFramesWritten(s) - f) * 1e9 / g.rate;
}

/* 输入流里最近读走的一帧何时被采集 */
static double captured_ns(void) {
    int64_t f, t;
    if (AAudioStream_getTimestamp(g.in, CLOCK_MONOTONIC, &f, &t) != AAUDIO_OK) return -1;
    return (double) t + (double) (AAudioStream_getFramesRead(g.in) - f) * 1e9 / g.rate;
}

/* 主路延迟，不含对齐用的延迟线 */
static double latency_ms(void) {
    double present = present_ns(g.out), captured = captured_ns();
    if (present < 0 || captured < 0) return -1;
    double ms = (present - captured) / 1e6;
    return ms > 0 && ms < 2000 ? ms : -1;
}

/* 第二路端到端延迟：环里排队的部分 + 第二路输出流自身（含蓝牙编码/传输，系统会算进时间戳） */
static double latency2_ms(void) {
    if (!g.out2) return -1;
    double present = present_ns(g.out2), captured = captured_ns();
    if (present < 0 || captured < 0) return -1;
    int64_t queued = atomic_load(&g.ringW) - atomic_load(&g.ringR);
    double ms = (present - captured) / 1e6 + (double) queued * 1000.0 / g.rate;
    return ms > 0 && ms < 2000 ? ms : -1;
}

/* 某台外放手机的端到端延迟：采集到现在 + 还没发出的 + 单程网络（往返的一半）+ 对方的抖动缓冲和播放延迟 */
static double net_latency_ms(const NetTarget *t) {
    double captured = captured_ns();
    if (captured < 0 || net_state(t) != NET_OK) return -1;
    int64_t queued = atomic_load(&g.ringW) - atomic_load(&g.netR);
    double ms = ((double) now_ns() - captured) / 1e6 + (double) queued * 1000.0 / g.rate
                + atomic_load(&t->rttUs) / 2000.0 + atomic_load(&t->playUs) / 1000.0;
    return ms > 0 && ms < 2000 ? ms : -1;
}

/*
 * 两路同步只在「正好一个第二路」时做（一个蓝牙音箱，或一台外放手机）。
 * 一对多时各台收到就放、主路不延后：返回 0，调用方把补偿清零。
 */
static int single_second(double lat2, double *lat, int *isNet) {
    int count = (g.out2 ? 1 : 0) + g.netCount;
    if (count != 1) return 0;
    if (g.out2) { *lat = lat2; *isNet = 0; return 1; }
    for (int k = 0; k < NET_MAX; k++)
        if (g.net[k].sock >= 0) { *lat = net_latency_ms(&g.net[k]); *isNet = 1; return 1; }
    return 0;
}

/*
 * 两路同步：每 250 ms 测一次两路延迟差，平滑后给快的一路补上。
 * 差值变化超过 8 ms 才调整，避免来回抖动（每次调整主路会交叉淡化，第二路会丢/补一段）。
 * 蓝牙这一路还要加上声学校准的修正量；外放手机的延迟来自对方回报的 AudioTrack 时间戳，不用修正。
 */
static void update_align_locked(double lat1, double lat2in) {
    double lat2;
    int isNet;
    if (!g.align || !single_second(lat2in, &lat2, &isNet)) {
        if (atomic_load(&g.delayFrames) || atomic_load(&g.ring2Target) != g.ring2Base) reset_align_locked();
        return;
    }
    if (lat1 <= 0 || lat2 <= 0) return;
    if (atomic_load(&g.calState) != CAL_IDLE) return;
    int64_t now = now_ns();
    if (now - g.lastAlignNs < 250000000LL) return;
    g.lastAlignNs = now;

    /* 去掉当前已加的补偿，得到两路原始延迟差 */
    double extra2 = (double) (atomic_load(&g.ring2Target) - g.ring2Base) * 1000.0 / g.rate;
    double diff = (lat2 - extra2) - lat1;
    if (!g.haveDiff) { g.diffEma = diff; g.haveDiff = 1; }
    else g.diffEma += 0.25 * (diff - g.diffEma);

    double want = g.diffEma + (isNet ? 0 : g.offsetMs);
    if (want > MAX_ALIGN_MS) want = MAX_ALIGN_MS;
    if (want < -MAX_ALIGN_MS) want = -MAX_ALIGN_MS;
    int32_t wantDelay = want > 0 ? (int32_t) (want * g.rate / 1000.0) : 0;
    int32_t wantExtra = want < 0 ? (int32_t) (-want * g.rate / 1000.0) : 0;
    if (wantDelay > RING - MAX_FRAMES) wantDelay = RING - MAX_FRAMES;
    if (wantExtra > RING - 2 * MAX_FRAMES - g.ring2Base) wantExtra = RING - 2 * MAX_FRAMES - g.ring2Base;
    if (wantExtra < 0 || isNet) wantExtra = 0;   /* 外放手机不会比扬声器快，也没有水位可调 */
    int32_t tol = g.rate * 8 / 1000;
    int32_t curDelay = atomic_load(&g.delayFrames);
    int32_t curExtra = atomic_load(&g.ring2Target) - g.ring2Base;
    if (abs(wantDelay - curDelay) > tol || abs(wantExtra - curExtra) > tol) {
        atomic_store(&g.delayFrames, wantDelay);
        atomic_store(&g.ring2Target, g.ring2Base + wantExtra);
        LOGI("align: lat1=%.0f lat2=%.0f diff=%.0f -> delay=%d extra=%d", lat1, lat2, g.diffEma, wantDelay, wantExtra);
    }
}

JNIEXPORT jint JNICALL
Java_com_galin_livemic_NativeEngine_nativeStart(JNIEnv *env, jclass cls, jint inId, jint outId,
                                                jint mode, jboolean voice) {
    (void) env; (void) cls;
    pthread_mutex_lock(&g_lock);
    stop_locked();
    g.mode = mode;
    /*
     * 三档都请求独占的低延迟通道，只用回调大小区分：低延迟 = 一个 burst（约 2 ms），均衡 5 ms，省电 10 ms。
     * 回调越大，处理器唤醒越少，延迟约多出两倍回调时长。
     * Pixel 10 实测：
     *   - PERFORMANCE_MODE_NONE 会落到深缓冲通道，延迟 229 ms，没法扩音；
     *   - 共享 MMAP 要系统音频服务每 2 ms 替我们混一次音，audioserver 多占约 25% CPU，
     *     独占时只有约 2%。所以独占不只延迟低，总耗电也更低。
     * 独占不可用（别的应用占着、或机型不支持）时 AAudio 会自动退回共享。
     * 系统人声处理（VOICE_COMMUNICATION）不支持独占，只能共享。
     */
    const aaudio_performance_mode_t perf = AAUDIO_PERFORMANCE_MODE_LOW_LATENCY;
    int exclusive = !voice;
    int32_t cbMs = mode == MODE_SAVER ? 10 : mode == MODE_BALANCED ? 5 : 0;

    /* 输出用设备原生采样率；独占不可用时 AAudio 会自动退回共享 */
    aaudio_result_t r = open_stream(AAUDIO_DIRECTION_OUTPUT, outId, 0, perf, exclusive, 0, 0, &g.out);
    if (r != AAUDIO_OK && exclusive)
        r = open_stream(AAUDIO_DIRECTION_OUTPUT, outId, 0, perf, 0, 0, 0, &g.out);
    if (r != AAUDIO_OK) { LOGW("open output failed %d", r); goto fail; }
    g.rate = AAudioStream_getSampleRate(g.out);
    g.outBurst = AAudioStream_getFramesPerBurst(g.out);
    if (g.outBurst <= 0) g.outBurst = 192;
    int32_t cbFrames = 0;
    if (cbMs > 0) {   /* 取不小于目标时长的 burst 整数倍，并重新打开输出流 */
        int32_t want = g.rate * cbMs / 1000;
        cbFrames = ((want + g.outBurst - 1) / g.outBurst) * g.outBurst;
        if (cbFrames > g.outBurst) {
            close_stream(&g.out);
            r = open_stream(AAUDIO_DIRECTION_OUTPUT, outId, g.rate, perf, exclusive, 0, cbFrames, &g.out);
            if (r != AAUDIO_OK) { LOGW("reopen output failed %d", r); goto fail; }
        } else {
            cbFrames = 0;
        }
    }

    /* 输入：独占低延迟 → 共享低延迟 → 普通，逐级退让（部分 USB 麦克风/机型只支持后者） */
    r = open_stream(AAUDIO_DIRECTION_INPUT, inId, g.rate, perf, exclusive, voice, 0, &g.in);
    if (r != AAUDIO_OK && exclusive)
        r = open_stream(AAUDIO_DIRECTION_INPUT, inId, g.rate, perf, 0, voice, 0, &g.in);
    if (r != AAUDIO_OK)
        r = open_stream(AAUDIO_DIRECTION_INPUT, inId, g.rate, AAUDIO_PERFORMANCE_MODE_NONE, 0, voice, 0, &g.in);
    if (r != AAUDIO_OK) { LOGW("open input failed %d", r); goto fail; }
    if (AAudioStream_getSampleRate(g.in) != g.rate) { r = AAUDIO_ERROR_INVALID_RATE; goto fail; }

    g.inBurst = AAudioStream_getFramesPerBurst(g.in);
    if (g.inBurst <= 0) g.inBurst = g.outBurst;
    g.cbFrames = cbFrames > 0 ? cbFrames : g.outBurst;
    AAudioStream_setBufferSizeInFrames(g.out, cbFrames > 0 ? cbFrames + 2 * g.outBurst : 2 * g.outBurst);
    g.cushion = g.inBurst;
    g.lastXrun = 0;

    chain_init(&g.chain, g.rate);
    g.state = ST_DRAIN;
    g.drainCallbacks = 4;
    atomic_store(&g.error, 0);
    atomic_store(&g.inPeakBits, 0);
    atomic_store(&g.outPeakBits, 0);
    atomic_store(&g.quietFrames, 0);
    atomic_store(&g.starved, 0);
    memset(g.dly, 0, sizeof g.dly);
    memset(g.ring, 0, sizeof g.ring);
    g.dlyPos = 0;
    g.curDelay = 0;
    atomic_store(&g.ringW, 0);
    atomic_store(&g.ringR, 0);
    g.ring2Base = 0;
    atomic_store(&g.calState, CAL_IDLE);
    reset_align_locked();

    r = AAudioStream_requestStart(g.in);
    if (r != AAUDIO_OK) goto fail;
    r = AAudioStream_requestStart(g.out);
    if (r != AAUDIO_OK) goto fail;
    atomic_store(&g.running, 1);
    LOGI("started rate=%d outBurst=%d inBurst=%d cb=%d outShare=%d inShare=%d outPerf=%d inPerf=%d",
         g.rate, g.outBurst, g.inBurst, g.cbFrames, AAudioStream_getSharingMode(g.out), AAudioStream_getSharingMode(g.in),
         AAudioStream_getPerformanceMode(g.out), AAudioStream_getPerformanceMode(g.in));
    pthread_mutex_unlock(&g_lock);
    return 0;

fail:
    stop_locked();
    pthread_mutex_unlock(&g_lock);
    return r < 0 ? r : AAUDIO_ERROR_INTERNAL;
}

JNIEXPORT void JNICALL
Java_com_galin_livemic_NativeEngine_nativeStop(JNIEnv *env, jclass cls) {
    (void) env; (void) cls;
    pthread_mutex_lock(&g_lock);
    stop_locked();
    pthread_mutex_unlock(&g_lock);
}

/*
 * 打开/更换/关闭第二路输出（outId <= 0 表示关闭）。主路必须已在运行。
 * 第二路一律用共享通道：蓝牙等设备没有 MMAP，而且独占会和主路抢同一个硬件通道。
 */
JNIEXPORT jint JNICALL
Java_com_galin_livemic_NativeEngine_nativeSetSecondary(JNIEnv *env, jclass cls, jint outId, jboolean align,
                                                       jfloat offsetMs) {
    (void) env; (void) cls;
    pthread_mutex_lock(&g_lock);
    close_second_locked();
    g.align = align ? 1 : 0;
    g.offsetMs = offsetMs;
    if (outId <= 0 || !g.out || !atomic_load(&g.running)) {
        pthread_mutex_unlock(&g_lock);
        return 0;
    }
    aaudio_result_t r = open_stream_ex(AAUDIO_DIRECTION_OUTPUT, outId, g.rate,
                                       AAUDIO_PERFORMANCE_MODE_LOW_LATENCY, 0, 0, 0, SECOND, &g.out2);
    if (r == AAUDIO_OK && AAudioStream_getSampleRate(g.out2) != g.rate) r = AAUDIO_ERROR_INVALID_RATE;
    if (r != AAUDIO_OK) {
        LOGW("open output2 failed %d", r);
        close_stream(&g.out2);
        pthread_mutex_unlock(&g_lock);
        return r < 0 ? r : AAUDIO_ERROR_INTERNAL;
    }
    g.out2Burst = AAudioStream_getFramesPerBurst(g.out2);
    if (g.out2Burst <= 0) g.out2Burst = g.rate / 100;
    /* 主路一次写 cbFrames、第二路一次取 out2Burst，两者节拍不同，水位留够两边各一块再加一点余量 */
    g.ring2Base = g.cbFrames + 2 * g.out2Burst;
    g.ring2Slack = g.cbFrames + g.out2Burst / 2 + g.rate / 500;
    g.out2State = ST_CUSHION;
    atomic_store(&g.starved2, 0);
    reset_align_locked();
    atomic_store(&g.ringR, atomic_load(&g.ringW));
    r = AAudioStream_requestStart(g.out2);
    if (r != AAUDIO_OK) {
        close_second_locked();
        pthread_mutex_unlock(&g_lock);
        return r;
    }
    LOGI("output2 started dev=%d burst=%d share=%d perf=%d", AAudioStream_getDeviceId(g.out2), g.out2Burst,
         AAudioStream_getSharingMode(g.out2), AAudioStream_getPerformanceMode(g.out2));
    pthread_mutex_unlock(&g_lock);
    return 0;
}

/* corr[k] = 录音 cal[k, k+PULSE) 与提示音的归一化互相关（绝对值），k ∈ [from, to) */
static void correlate(int64_t from, int64_t to) {
    if (to > g.calLen - PULSE) to = g.calLen - PULSE;
    if (from < 0 || to <= from) return;
    double pe = 0, e = 0;
    for (int32_t i = 0; i < PULSE; i++) { pe += (double) g_pulse[i] * g_pulse[i]; e += (double) g.cal[from + i] * g.cal[from + i]; }
    for (int64_t k = from; k < to; k++) {
        const float *x = g.cal + k;
        float c = 0;
        for (int32_t i = 0; i < PULSE; i++) c += x[i] * g_pulse[i];
        g.corr[k] = fabsf(c) / (float) (sqrt(e * pe) + 1e-9);
        e += (double) x[PULSE] * x[PULSE] - (double) x[0] * x[0];
        if (e < 0) e = 0;
    }
}

/*
 * 找延迟 L ∈ [0, maxLag)，使各计划时刻 at[j] + L 处的相关度都高：打分取平均，
 * 而且每一声都不能低于平均的一半（几声对不上同一个延迟就是噪声）。峰值还要明显高于整段平均。
 */
static int64_t find_lag(const int64_t *at, int count, int64_t maxLag, float *score, const char *what) {
    float best = 0;
    int64_t bestL = -1;
    double sum = 0;
    for (int64_t L = 0; L < maxLag; L++) {
        float s = 0, mn = 1.f;
        for (int j = 0; j < count; j++) {
            float r = g.corr[at[j] + L];
            s += r;
            if (r < mn) mn = r;
        }
        s /= (float) count;
        sum += s;
        if (s > best && mn >= 0.5f * s) { best = s; bestL = L; }
    }
    double mean = sum / (double) maxLag;
    *score = best;
    LOGI("find_lag %s: best=%.3f at %.1f ms, mean=%.3f", what, best, (double) bestL * 1000.0 / g.rate, mean);
    return best >= 0.12f && best >= 4.0 * mean ? bestL : -1;
}

/*
 * 声学校准（阻塞约 2 秒，在后台线程调用）。先从第二路、再从主路各放一声扫频，用麦克风录下来，
 * 用互相关找到两声的到达时刻，得到两路真实的端到端延迟，再和时间戳算出的差值比较，
 * 把时间戳算不到的部分记为 offsetMs，之后自动同步都加上它。
 * res：[0] 主路实测 ms，[1] 第二路实测 ms，[2] offsetMs，[3] 主路匹配度，[4] 第二路匹配度。
 * 返回 0 成功；-1 没录到第二路；-2 没录到主路；-3 没在双路运行；-4 超时或中途出错。
 */
JNIEXPORT jint JNICALL
Java_com_galin_livemic_NativeEngine_nativeCalibrate(JNIEnv *env, jclass cls, jfloatArray result) {
    (void) cls;
    float res[5] = {0};
    pthread_mutex_lock(&g_lock);
    if (!g.out || !g.out2 || !atomic_load(&g.running) || atomic_load(&g.calState) != CAL_IDLE) {
        pthread_mutex_unlock(&g_lock);
        return -3;
    }
    for (int32_t i = 0; i < PULSE; i++) {   /* 500 Hz → 4 kHz 线性扫频，汉宁窗，-3 dBFS */
        double t = (double) i / g.rate, T = (double) PULSE / g.rate;
        double ph = 2 * M_PI * (500 * t + (4000 - 500) * t * t / (2 * T));
        double win = 0.5 - 0.5 * cos(2 * M_PI * i / (PULSE - 1));
        g_pulse[i] = (float) (0.7 * win * sin(ph));
    }
    /*
     * 时间表（秒）：第二路在 0.20 / 0.49 / 0.91 各放一声，允许延迟到 0.8 s；
     * 主路在 1.85 放一声，允许延迟到 0.45 s；一共录 2.5 s。前后两段互不重叠。
     */
    const int32_t r = g.rate;
    g.calAt2[0] = r * 20 / 100;
    g.calAt2[1] = r * 49 / 100;
    g.calAt2[2] = r * 91 / 100;
    g.calAt1 = r * 185 / 100;
    g.calLen = r * 5 / 2 > CAL_MAX ? CAL_MAX : r * 5 / 2;
    g.calPos = 0;
    reset_align_locked();               /* 校准时两路都不加补偿 */
    atomic_store_explicit(&g.calState, CAL_RUN, memory_order_release);
    pthread_mutex_unlock(&g_lock);

    int ok = 0;
    for (int i = 0; i < 225; i++) {     /* 最多等 4.5 秒 */
        if (atomic_load(&g.calState) == CAL_DONE) { ok = 1; break; }
        if (!atomic_load(&g.running) || atomic_load(&g.error) || atomic_load(&g.error2)) break;
        struct timespec ts = {0, 20 * 1000000L};
        nanosleep(&ts, NULL);
    }

    pthread_mutex_lock(&g_lock);
    double ts1 = ok ? latency_ms() : -1, ts2 = ok ? latency2_ms() : -1;
    pthread_mutex_unlock(&g_lock);
    jint rc = -4;
    if (ok && ts1 > 0 && ts2 > 0) {
        float s1, s2;
        const int64_t maxLag2 = (int64_t) g.rate * 80 / 100, maxLag1 = (int64_t) g.rate * 45 / 100;
        correlate(g.calAt2[0], g.calAt2[CAL_N2 - 1] + maxLag2);
        correlate(g.calAt1, g.calAt1 + maxLag1);
        int64_t l2 = find_lag(g.calAt2, CAL_N2, maxLag2, &s2, "second");
        int64_t l1 = find_lag(&g.calAt1, 1, maxLag1, &s1, "main");
        res[3] = s1; res[4] = s2;
        if (l2 < 0) rc = -1;
        else if (l1 < 0) rc = -2;
        else {
            double lat1 = (double) l1 * 1000.0 / g.rate;
            double lat2 = (double) l2 * 1000.0 / g.rate;
            res[0] = (float) lat1; res[1] = (float) lat2;
            res[2] = (float) ((lat2 - lat1) - (ts2 - ts1));
            rc = 0;
        }
        LOGI("calibrate rc=%d acoustic lat1=%.1f lat2=%.1f (score %.2f/%.2f) timestamp lat1=%.1f lat2=%.1f offset=%.1f",
             rc, res[0], res[1], s1, s2, ts1, ts2, res[2]);
    }

    pthread_mutex_lock(&g_lock);
    if (rc == 0) g.offsetMs = res[2];
    g.haveDiff = 0;
    atomic_store(&g.calState, CAL_IDLE);
    pthread_mutex_unlock(&g_lock);
    (*env)->SetFloatArrayRegion(env, result, 0, 5, res);
    return rc;
}

/*
 * 设置外放手机列表（最多 NET_MAX 台，hosts 是 IPv4 地址字符串，codes 是各自的配对码），
 * 整体替换：先停发送线程、关掉旧连接，再按新列表连上、重开线程。空列表就是全部关掉。
 * 返回成功连上的台数。主路必须已在运行。
 */
JNIEXPORT jint JNICALL
Java_com_galin_livemic_NativeEngine_nativeSetNetTargets(JNIEnv *env, jclass cls, jobjectArray hosts,
                                                        jintArray ports, jintArray codes, jboolean align) {
    (void) cls;
    pthread_mutex_lock(&g_lock);
    close_net_locked();
    g.align = align ? 1 : 0;
    reset_align_locked();
    jsize n = hosts ? (*env)->GetArrayLength(env, hosts) : 0;
    if (n > NET_MAX) n = NET_MAX;
    if (n == 0 || !g.out || !atomic_load(&g.running)) { pthread_mutex_unlock(&g_lock); return 0; }

    jint port[NET_MAX], code[NET_MAX];
    (*env)->GetIntArrayRegion(env, ports, 0, n, port);
    (*env)->GetIntArrayRegion(env, codes, 0, n, code);
    int tos = 0xB8;   /* DSCP EF：让路由器/AP 优先转发语音包 */
    for (jsize k = 0; k < n; k++) {
        struct sockaddr_in addr;
        memset(&addr, 0, sizeof addr);
        addr.sin_family = AF_INET;
        addr.sin_port = htons((uint16_t) port[k]);
        jstring hs = (jstring) (*env)->GetObjectArrayElement(env, hosts, k);
        const char *h = hs ? (*env)->GetStringUTFChars(env, hs, NULL) : NULL;
        int okAddr = h && inet_pton(AF_INET, h, &addr.sin_addr) == 1;
        if (h) (*env)->ReleaseStringUTFChars(env, hs, h);
        if (hs) (*env)->DeleteLocalRef(env, hs);
        int s = okAddr ? socket(AF_INET, SOCK_DGRAM, 0) : -1;
        if (s >= 0 && connect(s, (struct sockaddr *) &addr, sizeof addr) != 0) { close(s); s = -1; }
        if (s < 0) { LOGW("net target %d connect failed (addr ok=%d)", (int) k, okAddr); continue; }
        setsockopt(s, IPPROTO_IP, IP_TOS, &tos, sizeof tos);
        NetTarget *t = &g.net[k];
        t->sock = s;
        t->code = (uint16_t) code[k];
        atomic_store(&t->rttUs, 0);
        atomic_store(&t->playUs, 0);
        atomic_store(&t->reportNs, 0);
        atomic_store(&t->rejectNs, 0);
        g.netCount++;
    }
    if (g.netCount > 0) {
        atomic_store(&g.netR, atomic_load(&g.ringW));
        atomic_store(&g.netRun, 1);
        if (pthread_create(&g.netThread, NULL, net_main, NULL) != 0) {
            g.netCount = 0;   /* 线程没起来：close_net_locked 不 join，只关 socket */
            close_net_locked();
        }
    }
    LOGI("net targets: %d of %d connected", g.netCount, (int) n);
    jint ok = g.netCount;
    pthread_mutex_unlock(&g_lock);
    return ok;
}

JNIEXPORT jint JNI_OnLoad(JavaVM *vm, void *reserved) {
    (void) vm; (void) reserved;
    for (int k = 0; k < NET_MAX; k++) g.net[k].sock = -1;
    return JNI_VERSION_1_6;
}

JNIEXPORT void JNICALL
Java_com_galin_livemic_NativeEngine_nativeSetParams(JNIEnv *env, jclass cls, jfloat gainDb,
                                                    jboolean howl, jboolean muted) {
    (void) env; (void) cls;
    atomic_store(&g.chain.gainDbMilli, (int) (gainDb * 1000.f));
    atomic_store(&g.chain.howlOn, howl ? 1 : 0);
    atomic_store(&g.chain.muted, muted ? 1 : 0);
}

JNIEXPORT jint JNICALL
Java_com_galin_livemic_NativeEngine_nativeSessionId(JNIEnv *env, jclass cls) {
    (void) env; (void) cls;
    pthread_mutex_lock(&g_lock);
    jint id = 0;
    if (g.in) if (__builtin_available(android 28, *)) id = AAudioStream_getSessionId(g.in);
    pthread_mutex_unlock(&g_lock);
    return id > 0 ? id : 0;
}

JNIEXPORT void JNICALL
Java_com_galin_livemic_NativeEngine_nativePoll(JNIEnv *env, jclass cls, jfloatArray arr, jboolean resetPeaks) {
    (void) cls;
    float s[S_COUNT];
    memset(s, 0, sizeof s);
    pthread_mutex_lock(&g_lock);
    if (g.in && g.out) {
        s[S_RUNNING] = (float) atomic_load(&g.running);
        if (resetPeaks) {
            s[S_IN_PEAK] = u2f(atomic_exchange(&g.inPeakBits, 0));
            s[S_OUT_PEAK] = u2f(atomic_exchange(&g.outPeakBits, 0));
        } else {
            s[S_IN_PEAK] = u2f(atomic_load(&g.inPeakBits));
            s[S_OUT_PEAK] = u2f(atomic_load(&g.outPeakBits));
        }
        double lat1 = latency_ms();
        double lat2 = latency2_ms();
        update_align_locked(lat1, lat2);
        int32_t delay = atomic_load(&g.delayFrames);
        s[S_LATENCY_MS] = lat1 > 0 ? (float) (lat1 + delay * 1000.0 / g.rate) : -1.f;
        /* 正数：手机这一路被延后的毫秒数；负数：蓝牙那一路被延后的毫秒数 */
        int32_t extra = atomic_load(&g.ring2Target) - g.ring2Base;
        s[S_ALIGN_MS] = (float) ((delay - extra) * 1000.0 / g.rate);
        if (g.out2) {
            s[S_OUT2_DEVICE] = (float) AAudioStream_getDeviceId(g.out2);
            s[S_OUT2_LATENCY_MS] = (float) lat2;
            s[S_ERROR2] = (float) atomic_load(&g.error2);
            s[S_STARVED2] = (float) atomic_load(&g.starved2);
        }
        for (int k = 0; k < NET_MAX; k++) {
            s[S_NET0 + 2 * k] = (float) net_state(&g.net[k]);
            s[S_NET0 + 2 * k + 1] = (float) net_latency_ms(&g.net[k]);
        }
        s[S_NOTCHES] = (float) atomic_load(&g.chain.howl.activeNotches);
        s[S_ERROR] = (float) atomic_load(&g.error);
        s[S_IN_DEVICE] = (float) AAudioStream_getDeviceId(g.in);
        s[S_OUT_DEVICE] = (float) AAudioStream_getDeviceId(g.out);
        s[S_IN_EXCLUSIVE] = AAudioStream_getSharingMode(g.in) == AAUDIO_SHARING_MODE_EXCLUSIVE;
        s[S_OUT_EXCLUSIVE] = AAudioStream_getSharingMode(g.out) == AAUDIO_SHARING_MODE_EXCLUSIVE;
        s[S_QUIET_SEC] = (float) atomic_load(&g.quietFrames) / (float) g.rate;

        /* 输出欠载就加大一个 burst 的缓冲（类似 Oboe 的 LatencyTuner），有上限 */
        int32_t xrun = AAudioStream_getXRunCount(g.out);
        if (xrun > g.lastXrun) {
            int32_t size = AAudioStream_getBufferSizeInFrames(g.out) + g.outBurst;
            int32_t limit = g.cbFrames + 6 * g.outBurst;
            int32_t cap = AAudioStream_getBufferCapacityInFrames(g.out);
            if (size > limit) size = limit;
            if (size > cap) size = cap;
            AAudioStream_setBufferSizeInFrames(g.out, size);
        }
        g.lastXrun = xrun;

        s[S_OUT_BUFFER] = (float) AAudioStream_getBufferSizeInFrames(g.out);
        s[S_OUT_BURST] = (float) g.cbFrames;
        s[S_IN_BURST] = (float) g.inBurst;
        s[S_STARVED] = (float) atomic_load(&g.starved);
        s[S_RATE] = (float) g.rate;
    }
    pthread_mutex_unlock(&g_lock);
    (*env)->SetFloatArrayRegion(env, arr, 0, S_COUNT, s);
}
