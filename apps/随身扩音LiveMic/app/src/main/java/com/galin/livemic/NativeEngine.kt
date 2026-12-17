package com.galin.livemic

import android.media.AudioDeviceInfo
import android.media.audiofx.AcousticEchoCanceler
import android.media.audiofx.AudioEffect
import android.media.audiofx.NoiseSuppressor
import android.os.Build
import kotlin.math.roundToInt

/** livemic.c 的 JNI 入口。 */
object NativeEngine {
    /** AAudio 在 API 26/27 上问题较多，只在 28+ 使用。 */
    val available: Boolean by lazy {
        Build.VERSION.SDK_INT >= 28 && try {
            System.loadLibrary("livemic"); true
        } catch (_: Throwable) {
            false
        }
    }

    @JvmStatic external fun nativeStart(inputId: Int, outputId: Int, mode: Int, voice: Boolean): Int
    @JvmStatic external fun nativeSetSecondary(outputId: Int, align: Boolean, offsetMs: Float): Int
    @JvmStatic external fun nativeSetNetTargets(hosts: Array<String>, ports: IntArray, codes: IntArray, align: Boolean): Int
    @JvmStatic external fun nativeCalibrate(result: FloatArray): Int
    @JvmStatic external fun nativeStop()
    @JvmStatic external fun nativeSetParams(gainDb: Float, howl: Boolean, muted: Boolean)
    @JvmStatic external fun nativeSessionId(): Int
    @JvmStatic external fun nativePoll(out: FloatArray, resetPeaks: Boolean)

    // nativePoll 数组下标，与 livemic.c 一致
    const val S_RUNNING = 0
    const val S_IN_PEAK = 1
    const val S_OUT_PEAK = 2
    const val S_LATENCY_MS = 3
    const val S_NOTCHES = 4
    const val S_ERROR = 5
    const val S_IN_DEVICE = 6
    const val S_OUT_DEVICE = 7
    const val S_IN_EXCLUSIVE = 8
    const val S_OUT_EXCLUSIVE = 9
    const val S_QUIET_SEC = 10
    const val S_OUT_BUFFER = 11
    const val S_OUT_BURST = 12
    const val S_IN_BURST = 13
    const val S_STARVED = 14
    const val S_RATE = 15
    const val S_OUT2_DEVICE = 16
    const val S_OUT2_LATENCY_MS = 17
    const val S_ALIGN_MS = 18
    const val S_ERROR2 = 19
    const val S_STARVED2 = 20
    const val S_NET0 = 21          // 每台外放手机 2 个值：状态、延迟
    const val S_COUNT = S_NET0 + 2 * EngineStats.NET_MAX
}

class AAudioEngine : Engine {
    private val s = FloatArray(NativeEngine.S_COUNT)
    private val effects = mutableListOf<AudioEffect>()

    override var label = "AAudio"
        private set

    override fun start(cfg: EngineConfig) {
        val r = NativeEngine.nativeStart(cfg.input?.id ?: 0, cfg.output?.id ?: 0, cfg.mode.ordinal, cfg.voiceProcessing)
        if (r != 0) throw IllegalStateException("AAudio open failed: $r")
        if (cfg.voiceProcessing) attachEffects(NativeEngine.nativeSessionId())
        NativeEngine.nativePoll(s, false)
        val exclusive = s[NativeEngine.S_OUT_EXCLUSIVE] > 0f
        label = if (exclusive) "AAudio 独占通道" else "AAudio 低延迟通道"
    }

    /** 系统回声消除/降噪挂在输入流的 session 上（大多数机型在 VOICE_COMMUNICATION 预设下本就会启用）。 */
    private fun attachEffects(session: Int) {
        if (session <= 0) return
        try {
            if (AcousticEchoCanceler.isAvailable())
                AcousticEchoCanceler.create(session)?.let { it.enabled = true; effects += it }
            if (NoiseSuppressor.isAvailable())
                NoiseSuppressor.create(session)?.let { it.enabled = true; effects += it }
        } catch (_: Exception) {
        }
    }

    override fun setSecondary(output: AudioDeviceInfo?, align: Boolean, offsetMs: Float) {
        val r = NativeEngine.nativeSetSecondary(output?.id ?: 0, align, offsetMs)
        if (r != 0) throw IllegalStateException("AAudio output2 open failed: $r")
    }

    override fun setNetTargets(targets: List<NetTarget>, align: Boolean): Int =
        NativeEngine.nativeSetNetTargets(targets.map { it.host }.toTypedArray(),
            targets.map { it.port }.toIntArray(), targets.map { it.code }.toIntArray(), align)

    override val canCalibrate get() = true

    override fun calibrate(): CalResult {
        val a = FloatArray(5)
        val rc = NativeEngine.nativeCalibrate(a)
        return CalResult(rc, a[0], a[1], a[2])
    }

    override fun stop() {
        NativeEngine.nativeStop()
        effects.forEach { try { it.release() } catch (_: Exception) {} }
        effects.clear()
    }

    override fun setParams(gainDb: Float, howlGuard: Boolean, muted: Boolean) =
        NativeEngine.nativeSetParams(gainDb, howlGuard, muted)

    override fun poll(stats: EngineStats, resetPeaks: Boolean) {
        NativeEngine.nativePoll(s, resetPeaks)
        val rate = s[NativeEngine.S_RATE].takeIf { it > 0f } ?: 48000f
        stats.running = s[NativeEngine.S_RUNNING] > 0f
        stats.inPeak = s[NativeEngine.S_IN_PEAK]
        stats.outPeak = s[NativeEngine.S_OUT_PEAK]
        stats.latencyMs = s[NativeEngine.S_LATENCY_MS].roundToInt()
        stats.notches = s[NativeEngine.S_NOTCHES].toInt()
        stats.error = s[NativeEngine.S_ERROR].toInt()
        stats.inputDeviceId = s[NativeEngine.S_IN_DEVICE].toInt()
        stats.outputDeviceId = s[NativeEngine.S_OUT_DEVICE].toInt()
        stats.exclusive = s[NativeEngine.S_OUT_EXCLUSIVE] > 0f
        stats.quietSec = s[NativeEngine.S_QUIET_SEC]
        stats.bufferMs = s[NativeEngine.S_OUT_BUFFER] * 1000f / rate
        stats.periodMs = s[NativeEngine.S_OUT_BURST] * 1000f / rate
        stats.output2DeviceId = s[NativeEngine.S_OUT2_DEVICE].toInt()
        stats.latency2Ms = s[NativeEngine.S_OUT2_LATENCY_MS].roundToInt()
        stats.alignMs = s[NativeEngine.S_ALIGN_MS].roundToInt()
        stats.error2 = s[NativeEngine.S_ERROR2].toInt()
        for (k in 0 until EngineStats.NET_MAX) {
            stats.netState[k] = s[NativeEngine.S_NET0 + 2 * k].toInt()
            stats.netLatencyMs[k] = s[NativeEngine.S_NET0 + 2 * k + 1].roundToInt()
        }
    }
}
