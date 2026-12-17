/*
 * 啸叫检测：每 1024 个采样（48 kHz 下约 21 ms）做一次 FFT，找频谱里最突出的峰。
 * 啸叫的特征是：单一纯音、比平均能量高很多（PAPR）、比左右邻近频点高很多（PNPR）、
 * 没有人声那样的谐波/次谐波（PHPR），并且在同一频点持续存在。连续命中若干帧后在该
 * 频点放一个窄带陷波，并短暂压低总增益让环路立刻断开；再次命中同一频点则加深陷波。
 */
#include "dsp.h"
#include <math.h>
#include <stdlib.h>
#include <string.h>

#define PAPR_MIN 31.6f       /* 15 dB */
#define PNPR_MIN 31.6f
#define PHPR_MIN 31.6f
#define PERSIST_FRAMES 5     /* 约 107 ms */
#define FIRST_DEPTH_DB -12.f
#define MAX_DEPTH_DB -30.f
#define LIMIT 0.89f          /* -1 dBFS */

static inline float maxf(float a, float b) { return a > b ? a : b; }
static inline float minf(float a, float b) { return a < b ? a : b; }
static inline int maxi(int a, int b) { return a > b ? a : b; }
static inline int mini(int a, int b) { return a < b ? a : b; }

static void bq_set(Biquad *q, double b0, double b1, double b2, double a1, double a2) {
    q->b0 = (float) b0; q->b1 = (float) b1; q->b2 = (float) b2; q->a1 = (float) a1; q->a2 = (float) a2;
}

void bq_highpass(Biquad *q, int fs, float f0, float Q) {
    double w0 = 2.0 * M_PI * f0 / fs, c = cos(w0), alpha = sin(w0) / (2.0 * Q), a0 = 1.0 + alpha;
    bq_set(q, (1 + c) / 2 / a0, -(1 + c) / a0, (1 + c) / 2 / a0, -2 * c / a0, (1 - alpha) / a0);
}

void bq_peaking(Biquad *q, int fs, float f0, float Q, float gainDb) {
    double A = pow(10.0, gainDb / 40.0);
    double w0 = 2.0 * M_PI * f0 / fs, c = cos(w0), alpha = sin(w0) / (2.0 * Q), a0 = 1.0 + alpha / A;
    bq_set(q, (1 + alpha * A) / a0, -2 * c / a0, (1 - alpha * A) / a0, -2 * c / a0, (1 - alpha / A) / a0);
}

static void hg_init(HowlGuard *h, int fs) {
    memset(h, 0, sizeof(*h));
    h->fs = fs;
    for (int i = 0; i < HG_N; i++) {
        h->window[i] = (float) (0.5 - 0.5 * cos(2 * M_PI * i / (HG_N - 1)));
        unsigned r = 0;
        for (int b = 0; b < HG_LOG2N; b++) if (i & (1 << b)) r |= 1u << (HG_LOG2N - 1 - b);
        h->rev[i] = (int) r;
    }
    for (int i = 0; i < HG_N / 2; i++) {
        h->cosT[i] = (float) cos(2 * M_PI * i / HG_N);
        h->sinT[i] = (float) sin(2 * M_PI * i / HG_N);
    }
    h->binHz = (float) fs / HG_N;
    h->kLo = maxi(2, (int) (150.f / h->binHz));
    h->kHi = mini(HG_N / 2 - 6, (int) (10000.f / h->binHz));
    h->candBin = -1;
    h->duck = 1.f;
}

static void fft(HowlGuard *h) {
    float *re = h->re, *im = h->im;
    for (int size = 2; size <= HG_N; size <<= 1) {
        int half = size >> 1, step = HG_N / size;
        for (int i = 0; i < HG_N; i += size) {
            for (int j = i, t = 0; j < i + half; j++, t += step) {
                float wr = h->cosT[t], wi = -h->sinT[t];
                int k = j + half;
                float tr = re[k] * wr - im[k] * wi;
                float ti = re[k] * wi + im[k] * wr;
                re[k] = re[j] - tr; im[k] = im[j] - ti;
                re[j] += tr; im[j] += ti;
            }
        }
    }
}

static inline float power(HowlGuard *h, int k) { return h->re[k] * h->re[k] + h->im[k] * h->im[k]; }

/* 抛物线插值，把峰值频率精度从 47 Hz 提到几 Hz。 */
static float refine_freq(HowlGuard *h, int k) {
    float a = logf(h->pw[k - 1] + 1e-20f), b = logf(h->pw[k] + 1e-20f), c = logf(h->pw[k + 1] + 1e-20f);
    float d = a - 2 * b + c;
    float delta = d != 0.f ? 0.5f * (a - c) / d : 0.f;
    if (delta > 0.5f) delta = 0.5f;
    if (delta < -0.5f) delta = -0.5f;
    return (k + delta) * h->binHz;
}

static void place_notch(HowlGuard *h, float freq) {
    h->duck = 0.5f;
    float bw = maxf(40.f, freq / 20.f);
    Notch *nt = NULL, *existing = NULL;
    for (int i = 0; i < HG_MAX_NOTCH; i++)
        if (h->notches[i].active && fabsf(h->notches[i].freq - freq) < bw) { existing = &h->notches[i]; break; }
    if (existing) {
        nt = existing;
        nt->depthDb = maxf(MAX_DEPTH_DB, nt->depthDb - 6.f);
        nt->freq = (nt->freq + freq) / 2;
    } else {
        for (int i = 0; i < HG_MAX_NOTCH && !nt; i++) if (!h->notches[i].active) nt = &h->notches[i];
        if (!nt) {   /* 满了就替换最久没命中的 */
            nt = &h->notches[0];
            for (int i = 1; i < HG_MAX_NOTCH; i++) if (h->notches[i].lastHit < nt->lastHit) nt = &h->notches[i];
        }
        nt->depthDb = FIRST_DEPTH_DB;
        nt->freq = freq;
        nt->bq.z1 = nt->bq.z2 = 0.f;
    }
    nt->active = 1;
    nt->lastHit = h->frameCount;
    bq_peaking(&nt->bq, h->fs, nt->freq, nt->freq / bw, nt->depthDb);
    int count = 0;
    for (int i = 0; i < HG_MAX_NOTCH; i++) count += h->notches[i].active;
    atomic_store(&h->activeNotches, count);
}

static void analyze(HowlGuard *h) {
    h->frameCount++;
    if (h->duck < 1.f) h->duck = minf(1.f, h->duck * 1.035f);
    if (h->cooldown > 0) { h->cooldown--; return; }

    float energy = 0.f;
    for (int i = 0; i < HG_N; i++) energy += h->frame[i] * h->frame[i];
    if (energy / HG_N < 1e-6f) { h->candHits = 0; return; }   /* 低于约 -60 dBFS */

    for (int i = 0; i < HG_N; i++) { int j = h->rev[i]; h->re[j] = h->frame[i] * h->window[i]; h->im[j] = 0.f; }
    fft(h);

    int kLo = h->kLo, kHi = h->kHi, kMax = kLo;
    float sum = 0.f;
    for (int k = kLo - 1; k <= kHi + 1; k++) h->pw[k] = power(h, k);
    for (int k = kLo; k <= kHi; k++) { sum += h->pw[k]; if (h->pw[k] > h->pw[kMax]) kMax = k; }

    float pMax = h->pw[kMax];
    float mean = sum / (float) (kHi - kLo + 1);
    float amp = 4.f * sqrtf(pMax) / HG_N;   /* Hann 窗下正弦幅度 A 的峰值 |X| ≈ A·N/4 */
    float papr = pMax / (mean + 1e-12f);
    float left = maxf(h->pw[maxi(kLo, kMax - 3)], h->pw[maxi(kLo, kMax - 4)]);
    float right = maxf(h->pw[mini(kHi, kMax + 3)], h->pw[mini(kHi, kMax + 4)]);
    float pnpr = pMax / (maxf(left, right) + 1e-12f);
    float phpr = 1e30f;
    for (int m = 2; m <= 3; m++) {
        int k = kMax * m;
        if (k + 1 < HG_N / 2) {
            float ph = maxf(power(h, k), maxf(power(h, k - 1), power(h, k + 1)));
            phpr = minf(phpr, pMax / (ph + 1e-12f));
        }
    }
    if (kMax / 2 >= kLo) {
        int k = kMax / 2;
        phpr = minf(phpr, pMax / (maxf(power(h, k), maxf(power(h, k - 1), power(h, k + 1))) + 1e-12f));
    }

    int tonal = amp > 0.03f && papr > PAPR_MIN && pnpr > PNPR_MIN && phpr > PHPR_MIN;
    if (!tonal) { h->candHits = 0; h->candBin = -1; return; }

    if (abs(kMax - h->candBin) <= 1) h->candHits++;
    else { h->candBin = kMax; h->candHits = 1; }
    int needed = amp > 0.3f ? 3 : PERSIST_FRAMES;
    if (h->candHits >= needed) {
        place_notch(h, refine_freq(h, kMax));
        h->candHits = 0; h->candBin = -1;
        h->cooldown = 4;
    }
}

static inline float hg_filter(HowlGuard *h, float x) {
    for (int i = 0; i < HG_MAX_NOTCH; i++) if (h->notches[i].active) x = bq_process(&h->notches[i].bq, x);
    return x;
}

static inline void hg_push(HowlGuard *h, float x) {
    h->frame[h->pos++] = x;
    if (h->pos == HG_N) { h->pos = 0; analyze(h); }
}

void chain_init(Chain *c, int fs) {
    int gain = atomic_load(&c->gainDbMilli), howl = atomic_load(&c->howlOn), muted = atomic_load(&c->muted);
    memset(c, 0, sizeof(*c));
    atomic_store(&c->gainDbMilli, gain);
    atomic_store(&c->howlOn, howl);
    atomic_store(&c->muted, muted);
    c->fs = fs;
    bq_highpass(&c->hpf, fs, 100.f, 0.707f);
    hg_init(&c->howl, fs);
    c->gain = powf(10.f, gain / 1000.f / 20.f);
    c->limGain = 1.f;
    c->gainSmooth = 1.f - expf(-1.f / (0.02f * fs));    /* 20 ms */
    c->limRelease = 1.f - expf(-1.f / (0.15f * fs));    /* 150 ms */
}

void chain_process(Chain *c, const float *in, float *out, int n) {
    int guard = atomic_load_explicit(&c->howlOn, memory_order_relaxed);
    int mute = atomic_load_explicit(&c->muted, memory_order_relaxed);
    float gainDb = atomic_load_explicit(&c->gainDbMilli, memory_order_relaxed) / 1000.f;
    float target = mute ? 0.f : powf(10.f, gainDb / 20.f) * (guard ? c->howl.duck : 1.f);
    float inPk = 0.f, outPk = 0.f;
    float gain = c->gain, limGain = c->limGain;
    const float gs = c->gainSmooth, lr = c->limRelease;
    for (int i = 0; i < n; i++) {
        float x = in[i];
        float ax = fabsf(x); if (ax > inPk) inPk = ax;
        x = bq_process(&c->hpf, x);
        if (guard) x = hg_filter(&c->howl, x);
        gain += (target - gain) * gs;
        x *= gain;
        if (guard && !mute) hg_push(&c->howl, x);
        float a = fabsf(x);
        float need = a > LIMIT ? LIMIT / a : 1.f;
        limGain = need < limGain ? need : minf(need, limGain + (1.f - limGain) * lr);
        x *= limGain;
        float ay = fabsf(x); if (ay > outPk) outPk = ay;
        out[i] = x;
    }
    c->gain = gain;
    c->limGain = limGain;
    c->inPeak = inPk;
    c->outPeak = outPk;
}
