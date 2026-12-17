#pragma once
#include <stdatomic.h>
#include <stdint.h>

typedef struct {
    float b0, b1, b2, a1, a2, z1, z2;
} Biquad;

static inline float bq_process(Biquad *q, float x) {
    float y = q->b0 * x + q->z1;
    q->z1 = q->b1 * x - q->a1 * y + q->z2;
    q->z2 = q->b2 * x - q->a2 * y;
    return y;
}

void bq_highpass(Biquad *q, int fs, float f0, float Q);
void bq_peaking(Biquad *q, int fs, float f0, float Q, float gainDb);

#define HG_N 1024
#define HG_LOG2N 10
#define HG_MAX_NOTCH 8

typedef struct {
    Biquad bq;
    int active;
    float freq;
    float depthDb;
    int64_t lastHit;
} Notch;

/* 啸叫检测 + 自适应陷波，见 dsp.c 顶部说明。 */
typedef struct {
    int fs;
    float frame[HG_N];
    int pos;
    float window[HG_N];
    float re[HG_N], im[HG_N];
    float pw[HG_N / 2];
    float cosT[HG_N / 2], sinT[HG_N / 2];
    int rev[HG_N];
    float binHz;
    int kLo, kHi;
    Notch notches[HG_MAX_NOTCH];
    int64_t frameCount;
    int candBin, candHits, cooldown;
    float duck;
    atomic_int activeNotches;
} HowlGuard;

/* 整条处理链：高通 → 防啸叫陷波 → 平滑增益 → 限幅。参数可跨线程修改。 */
typedef struct {
    int fs;
    Biquad hpf;
    HowlGuard howl;
    float gain, limGain, gainSmooth, limRelease;
    atomic_int gainDbMilli;   /* 增益 dB × 1000 */
    atomic_int howlOn;
    atomic_int muted;
    float inPeak, outPeak;
} Chain;

void chain_init(Chain *c, int fs);
void chain_process(Chain *c, const float *in, float *out, int n);
