package com.galin.livemic

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.ln
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/** 二阶 IIR（RBJ 公式，转置直接 II 型）。 */
class Biquad {
    private var b0 = 1f; private var b1 = 0f; private var b2 = 0f
    private var a1 = 0f; private var a2 = 0f
    private var z1 = 0f; private var z2 = 0f

    fun process(x: Float): Float {
        val y = b0 * x + z1
        z1 = b1 * x - a1 * y + z2
        z2 = b2 * x - a2 * y
        return y
    }

    fun reset() { z1 = 0f; z2 = 0f }

    fun setHighPass(fs: Int, f0: Float, q: Float) {
        val w0 = 2.0 * PI * f0 / fs
        val c = cos(w0); val alpha = sin(w0) / (2 * q)
        val a0 = 1 + alpha
        set((1 + c) / 2 / a0, -(1 + c) / a0, (1 + c) / 2 / a0, -2 * c / a0, (1 - alpha) / a0)
    }

    fun setPeaking(fs: Int, f0: Float, q: Float, gainDb: Float) {
        val a = 10.0.pow(gainDb / 40.0)
        val w0 = 2.0 * PI * f0 / fs
        val c = cos(w0); val alpha = sin(w0) / (2 * q)
        val a0 = 1 + alpha / a
        set((1 + alpha * a) / a0, -2 * c / a0, (1 - alpha * a) / a0, -2 * c / a0, (1 - alpha / a) / a0)
    }

    private fun set(nb0: Double, nb1: Double, nb2: Double, na1: Double, na2: Double) {
        b0 = nb0.toFloat(); b1 = nb1.toFloat(); b2 = nb2.toFloat(); a1 = na1.toFloat(); a2 = na2.toFloat()
    }
}

/**
 * 啸叫检测 + 自适应陷波。
 *
 * 每 1024 个采样（48 kHz 下约 21 ms）做一次 FFT，找频谱里最突出的峰。
 * 啸叫的特征是：单一纯音、比平均能量高很多（PAPR）、比左右邻近频点高很多（PNPR）、
 * 没有人声那样的谐波（PHPR），并且在同一频点持续存在。连续命中若干帧后在该频点
 * 放一个窄带陷波，并短暂压低总增益让环路立刻断开。再次命中同一频点则加深陷波。
 */
class HowlGuard(private val fs: Int) {
    private val n = 1024
    private val log2n = 10
    private val frame = FloatArray(n)
    private var pos = 0
    private val window = FloatArray(n) { (0.5 - 0.5 * cos(2 * PI * it / (n - 1))).toFloat() }
    private val re = FloatArray(n)
    private val im = FloatArray(n)
    private val pw = FloatArray(n / 2)
    private val cosT = FloatArray(n / 2) { cos(2 * PI * it / n).toFloat() }
    private val sinT = FloatArray(n / 2) { sin(2 * PI * it / n).toFloat() }
    private val rev = IntArray(n) { Integer.reverse(it) ushr (32 - log2n) }

    private val binHz = fs.toFloat() / n
    private val kLo = max(2, (150f / binHz).toInt())
    private val kHi = min(n / 2 - 6, (10000f / binHz).toInt())

    private class Notch {
        val bq = Biquad()
        var active = false
        var freq = 0f
        var depthDb = 0f
        var lastHit = 0L
    }

    private val notches = Array(MAX_NOTCHES) { Notch() }
    private var frameCount = 0L
    private var candBin = -1
    private var candHits = 0
    private var cooldown = 0

    /** 触发后短暂压低的总增益，约 1 秒内回到 1。 */
    var duck = 1f
        private set

    val activeNotches: Int get() = notches.count { it.active }

    fun reset() {
        notches.forEach { it.active = false; it.bq.reset() }
        candBin = -1; candHits = 0; cooldown = 0; duck = 1f; pos = 0
    }

    fun filter(x: Float): Float {
        var y = x
        for (nt in notches) if (nt.active) y = nt.bq.process(y)
        return y
    }

    fun push(x: Float) {
        frame[pos++] = x
        if (pos == n) { pos = 0; analyze() }
    }

    private fun analyze() {
        frameCount++
        if (duck < 1f) duck = min(1f, duck * 1.035f)
        if (cooldown > 0) { cooldown--; return }

        var energy = 0f
        for (i in 0 until n) energy += frame[i] * frame[i]
        if (energy / n < 1e-6f) { candHits = 0; return } // 低于约 -60 dBFS，不可能是啸叫

        for (i in 0 until n) { val j = rev[i]; re[j] = frame[i] * window[i]; im[j] = 0f }
        fft()
        var kMax = kLo
        var sum = 0f
        for (k in kLo..kHi) {
            val p = re[k] * re[k] + im[k] * im[k]
            pw[k] = p; sum += p
            if (p > pw[kMax]) kMax = k
        }
        for (k in max(0, kLo - 1)..min(n / 2 - 1, kHi * 3)) if (k < kLo || k > kHi) pw[k] = re[k] * re[k] + im[k] * im[k]

        val pMax = pw[kMax]
        val mean = sum / (kHi - kLo + 1)
        // Hann 窗下正弦幅度 A 的峰值 |X| ≈ A·N/4
        val amp = 4f * sqrt(pMax) / n
        val papr = pMax / (mean + 1e-12f)
        val left = max(pw[max(kLo, kMax - 3)], pw[max(kLo, kMax - 4)])
        val right = max(pw[min(kHi, kMax + 3)], pw[min(kHi, kMax + 4)])
        val pnpr = pMax / (max(left, right) + 1e-12f)
        var phpr = Float.MAX_VALUE
        for (h in intArrayOf(2, 3)) {
            val k = kMax * h
            if (k + 1 < n / 2) {
                val ph = max(re[k] * re[k] + im[k] * im[k], max(power(k - 1), power(k + 1)))
                phpr = min(phpr, pMax / (ph + 1e-12f))
            }
        }
        if (kMax / 2 >= kLo) {
            val k = kMax / 2
            phpr = min(phpr, pMax / (max(power(k), max(power(k - 1), power(k + 1))) + 1e-12f))
        }

        val tonal = amp > 0.03f && papr > PAPR_MIN && pnpr > PNPR_MIN && phpr > PHPR_MIN
        if (!tonal) { candHits = 0; candBin = -1; return }

        if (abs(kMax - candBin) <= 1) candHits++ else { candBin = kMax; candHits = 1 }
        val needed = if (amp > 0.3f) 3 else PERSIST_FRAMES
        if (candHits >= needed) {
            place(refineFreq(kMax))
            candHits = 0; candBin = -1
            cooldown = 4
        }
    }

    private fun power(k: Int) = re[k] * re[k] + im[k] * im[k]

    /** 抛物线插值，把峰值频率精度从 47 Hz 提到几 Hz。 */
    private fun refineFreq(k: Int): Float {
        val a = ln(pw[k - 1] + 1e-20f); val b = ln(pw[k] + 1e-20f); val c = ln(pw[k + 1] + 1e-20f)
        val d = a - 2 * b + c
        val delta = if (d != 0f) (0.5f * (a - c) / d).coerceIn(-0.5f, 0.5f) else 0f
        return (k + delta) * binHz
    }

    private fun place(freq: Float) {
        duck = 0.5f
        val bw = max(40f, freq / 20f)
        val existing = notches.firstOrNull { it.active && abs(it.freq - freq) < bw }
        val nt = existing
            ?: notches.firstOrNull { !it.active }
            ?: notches.minBy { it.lastHit }
        if (existing != null) {
            nt.depthDb = max(MAX_DEPTH_DB, nt.depthDb - 6f)
            nt.freq = (nt.freq + freq) / 2
        } else {
            nt.depthDb = FIRST_DEPTH_DB
            nt.freq = freq
            nt.bq.reset()
        }
        nt.active = true
        nt.lastHit = frameCount
        nt.bq.setPeaking(fs, nt.freq, nt.freq / bw, nt.depthDb)
    }

    private fun fft() {
        var size = 2
        while (size <= n) {
            val half = size / 2
            val step = n / size
            var i = 0
            while (i < n) {
                var t = 0
                for (j in i until i + half) {
                    val wr = cosT[t]; val wi = -sinT[t]
                    val k = j + half
                    val tr = re[k] * wr - im[k] * wi
                    val ti = re[k] * wi + im[k] * wr
                    re[k] = re[j] - tr; im[k] = im[j] - ti
                    re[j] += tr; im[j] += ti
                    t += step
                }
                i += size
            }
            size *= 2
        }
    }

    companion object {
        private const val MAX_NOTCHES = 8
        private const val FIRST_DEPTH_DB = -12f
        private const val MAX_DEPTH_DB = -30f
        private const val PERSIST_FRAMES = 5      // 约 107 ms
        private const val PAPR_MIN = 31.6f        // 15 dB
        private const val PNPR_MIN = 31.6f        // 15 dB
        private const val PHPR_MIN = 31.6f        // 15 dB
    }
}

/**
 * 整条处理链：高通 → 防啸叫陷波 → 平滑增益 → 限幅。
 * 所有参数可在音频线程运行时从界面线程修改。
 */
class VoiceChain(private val fs: Int) {
    @Volatile var gainDb = 0f
    @Volatile var howlGuardEnabled = true
    @Volatile var muted = false

    private val hpf = Biquad().apply { setHighPass(fs, 100f, 0.707f) }
    val howl = HowlGuard(fs)
    private var gain = 1f
    private var limGain = 1f
    private val gainSmooth = 1f - kotlin.math.exp(-1.0 / (0.02 * fs)).toFloat()   // 20 ms
    private val limRelease = 1f - kotlin.math.exp(-1.0 / (0.15 * fs)).toFloat()   // 150 ms

    /** 本块输入/输出的峰值（线性）。 */
    var inPeak = 0f; private set
    var outPeak = 0f; private set

    fun reset() {
        hpf.reset(); howl.reset(); gain = dbToLin(gainDb); limGain = 1f
    }

    fun process(buf: FloatArray, count: Int) {
        val guard = howlGuardEnabled
        val mute = muted
        val target = if (mute) 0f else dbToLin(gainDb) * (if (guard) howl.duck else 1f)
        var inPk = 0f
        var outPk = 0f
        for (i in 0 until count) {
            var x = buf[i]
            val ax = abs(x); if (ax > inPk) inPk = ax
            x = hpf.process(x)
            if (guard) x = howl.filter(x)
            gain += (target - gain) * gainSmooth
            x *= gain
            if (guard && !mute) howl.push(x)
            val a = abs(x)
            val need = if (a > LIMIT) LIMIT / a else 1f
            limGain = if (need < limGain) need else min(need, limGain + (1f - limGain) * limRelease)
            x *= limGain
            val ay = abs(x); if (ay > outPk) outPk = ay
            buf[i] = x
        }
        inPeak = inPk
        outPeak = outPk
    }

    companion object {
        private const val LIMIT = 0.89f   // -1 dBFS
        fun dbToLin(db: Float) = 10f.pow(db / 20f)
    }
}
