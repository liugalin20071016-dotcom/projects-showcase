package com.galin.livemic

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.AudioTimestamp
import android.media.AudioTrack
import android.media.MediaRecorder
import android.media.audiofx.AcousticEchoCanceler
import android.media.audiofx.AudioEffect
import android.media.audiofx.NoiseSuppressor
import android.os.Build
import android.os.Process
import android.os.SystemClock
import kotlin.math.max
import kotlin.math.min

/**
 * 兼容引擎：AudioRecord → 处理 → AudioTrack，全部用 Java 公开 API。
 *
 * 一个音频线程：阻塞读 AudioRecord（由输入时钟驱动节拍），处理后非阻塞写 AudioTrack。
 * 输出缓冲写满时直接丢弃多余的采样，因此延迟有上限，不会越积越大。
 * 延迟比 AAudio 高（输入走普通采集通道），但几乎所有机型都能稳定工作。
 *
 * 第二路输出是另一个 AudioTrack，同一个循环里非阻塞写入同样的数据；它的缓冲写满就丢，欠载就由系统补静音。
 * 两路同步只做一个方向：给主路加延迟线去等第二路（第二路通常是蓝牙，总是更慢）。
 */
class JavaEngine(private val context: Context) : Engine {

    override val label = "兼容模式（Java 音频）"

    @Volatile private var running = false
    @Volatile private var error = 0
    @Volatile private var inPeakHold = 0f
    @Volatile private var outPeakHold = 0f
    @Volatile private var latencyMs = -1
    @Volatile private var lastSound = 0L
    @Volatile private var chain: VoiceChain? = null
    @Volatile private var gainDb = 0f
    @Volatile private var howlGuard = true
    @Volatile private var muted = false
    private var rate = 48000
    private var chunk = 480
    private var target = 960

    private var thread: Thread? = null
    private var record: AudioRecord? = null
    private var track: AudioTrack? = null
    private val effects = mutableListOf<AudioEffect>()

    // 第二路：换 track2 和在音频线程里写它都要持有 lock2
    private val lock2 = Any()
    private var track2: AudioTrack? = null
    private var written2 = 0L
    @Volatile private var align = false
    @Volatile private var offsetMs = 0f
    @Volatile private var delayFrames = 0
    @Volatile private var latency2Ms = -1
    @Volatile private var error2 = 0
    @Volatile private var output2Id = 0

    override fun start(cfg: EngineConfig) {
        stop()
        val am = context.getSystemService(AudioManager::class.java)
        rate = am.getProperty(AudioManager.PROPERTY_OUTPUT_SAMPLE_RATE)?.toIntOrNull()?.takeIf { it > 0 } ?: 48000
        val burst = am.getProperty(AudioManager.PROPERTY_OUTPUT_FRAMES_PER_BUFFER)?.toIntOrNull()?.takeIf { it > 0 } ?: 240
        chunk = when (cfg.mode) {
            LatencyMode.LOW -> max(burst, rate / 400)
            LatencyMode.BALANCED -> roundUp(rate / 100, burst)
            LatencyMode.SAVER -> roundUp(rate / 50, burst)
        }

        val source = when {
            cfg.voiceProcessing -> MediaRecorder.AudioSource.VOICE_COMMUNICATION
            Build.VERSION.SDK_INT >= 29 -> MediaRecorder.AudioSource.VOICE_PERFORMANCE
            else -> MediaRecorder.AudioSource.MIC
        }
        val minIn = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val rec = AudioRecord.Builder().setAudioSource(source)
            .setAudioFormat(AudioFormat.Builder().setSampleRate(rate)
                .setChannelMask(AudioFormat.CHANNEL_IN_MONO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setBufferSizeInBytes(max(minIn, chunk * 2 * 4)).build()
        if (rec.state != AudioRecord.STATE_INITIALIZED) { rec.release(); throw IllegalStateException("record init") }
        cfg.input?.let { rec.setPreferredDevice(it) }

        if (cfg.voiceProcessing) {
            try {
                if (AcousticEchoCanceler.isAvailable())
                    AcousticEchoCanceler.create(rec.audioSessionId)?.let { it.enabled = true; effects += it }
                if (NoiseSuppressor.isAvailable())
                    NoiseSuppressor.create(rec.audioSessionId)?.let { it.enabled = true; effects += it }
            } catch (_: Exception) {
            }
        }

        val trk = try { buildTrack(6) } catch (e: Exception) { releaseAll(rec, null); throw IllegalStateException("track", e) }
        if (trk.state != AudioTrack.STATE_INITIALIZED) { releaseAll(rec, trk); throw IllegalStateException("track init") }
        cfg.output?.let { trk.setPreferredDevice(it) }

        target = if (cfg.mode == LatencyMode.SAVER) 3 * chunk else 2 * chunk
        trk.setBufferSizeInFrames(target)

        val ch = VoiceChain(rate).also {
            it.gainDb = gainDb; it.howlGuardEnabled = howlGuard; it.muted = muted; it.reset()
        }
        chain = ch
        record = rec
        track = trk
        error = 0
        latencyMs = -1
        lastSound = SystemClock.elapsedRealtime()
        running = true
        try {
            rec.startRecording()
            trk.play()
        } catch (e: Exception) {
            running = false; releaseAll(rec, trk); record = null; track = null
            throw IllegalStateException("start", e)
        }
        thread = Thread({ loop(rec, trk, ch) }, "LiveMicAudio").apply { start() }
    }

    private fun buildTrack(chunks: Int): AudioTrack {
        val minOut = AudioTrack.getMinBufferSize(rate, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT)
        return AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_MEDIA)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(rate)
                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setTransferMode(AudioTrack.MODE_STREAM)
            // 省电档也不用 POWER_SAVING：那会落到深缓冲通道，延迟两百多毫秒，没法扩音
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .setBufferSizeInBytes(max(minOut, chunk * 2 * chunks))
            .build()
    }

    override fun setSecondary(output: AudioDeviceInfo?, align: Boolean, offsetMs: Float) {
        val old = synchronized(lock2) { track2.also { track2 = null } }
        old?.let { try { it.pause(); it.flush(); it.release() } catch (_: Exception) {} }
        this.align = align
        this.offsetMs = offsetMs
        delayFrames = 0
        latency2Ms = -1
        error2 = 0
        output2Id = 0
        if (output == null || !running) return
        val t = buildTrack(8)
        if (t.state != AudioTrack.STATE_INITIALIZED) { t.release(); throw IllegalStateException("track2 init") }
        t.setPreferredDevice(output)
        // 蓝牙一次取的块比较大，缓冲给足，写满了再丢
        t.setBufferSizeInFrames(min(t.bufferCapacityInFrames, max(4 * chunk, rate / 10)))
        try { t.play() } catch (e: Exception) { t.release(); throw IllegalStateException("track2 play", e) }
        output2Id = output.id
        synchronized(lock2) { written2 = 0; track2 = t }
    }

    override fun stop() {
        running = false
        try { record?.stop() } catch (_: Exception) {}   // 让阻塞中的 read() 立刻返回
        thread?.let { if (it !== Thread.currentThread()) it.join(800) }
        thread = null
        setSecondary(null, false, 0f)
        releaseAll(record, track)
        record = null; track = null
        chain = null
    }

    override fun setParams(gainDb: Float, howlGuard: Boolean, muted: Boolean) {
        this.gainDb = gainDb; this.howlGuard = howlGuard; this.muted = muted
        chain?.let { it.gainDb = gainDb; it.howlGuardEnabled = howlGuard; it.muted = muted }
    }

    override fun poll(stats: EngineStats, resetPeaks: Boolean) {
        val rec = record
        val trk = track
        stats.running = running && rec != null
        stats.inPeak = inPeakHold
        stats.outPeak = outPeakHold
        if (resetPeaks) { inPeakHold = 0f; outPeakHold = 0f }
        stats.latencyMs = latencyMs
        stats.notches = chain?.howl?.activeNotches ?: 0
        stats.error = error
        stats.inputDeviceId = try { rec?.routedDevice?.id ?: 0 } catch (_: Exception) { 0 }
        stats.outputDeviceId = try { trk?.routedDevice?.id ?: 0 } catch (_: Exception) { 0 }
        stats.exclusive = false
        stats.quietSec = (SystemClock.elapsedRealtime() - lastSound) / 1000f
        stats.bufferMs = target * 1000f / rate
        stats.periodMs = chunk * 1000f / rate
        stats.output2DeviceId = output2Id
        stats.latency2Ms = latency2Ms
        stats.alignMs = delayFrames * 1000 / rate
        stats.error2 = error2
        if (latencyMs > 0) stats.latencyMs = latencyMs + stats.alignMs
    }

    private fun releaseAll(rec: AudioRecord?, trk: AudioTrack?) {
        effects.forEach { try { it.release() } catch (_: Exception) {} }
        effects.clear()
        try { rec?.release() } catch (_: Exception) {}
        try { trk?.pause(); trk?.flush() } catch (_: Exception) {}
        try { trk?.release() } catch (_: Exception) {}
    }

    private fun loop(rec: AudioRecord, trk: AudioTrack, ch: VoiceChain) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        val inBuf = ShortArray(chunk)
        val fBuf = FloatArray(chunk)
        val outBuf = ShortArray(chunk)
        val silence = ShortArray(chunk)
        val inTs = AudioTimestamp()
        val outTs = AudioTimestamp()
        val outTs2 = AudioTimestamp()
        val dly = ShortArray(DLY)
        var dlyPos = 0
        var curDelay = 0
        var diffEma = Double.NaN
        val maxTarget = min(trk.bufferCapacityInFrames, target * 2)
        var framesRead = 0L
        var framesWritten = 0L
        var lastStats = SystemClock.elapsedRealtime()
        var lastUnderruns = trk.underrunCount

        // 预填一半缓冲的静音，防止刚开始就欠载
        framesWritten += max(0, trk.write(silence, 0, target / 2, AudioTrack.WRITE_NON_BLOCKING))

        while (running) {
            val n = rec.read(inBuf, 0, chunk, AudioRecord.READ_BLOCKING)
            if (!running) break
            if (n < 0) { error = if (n == AudioRecord.ERROR_DEAD_OBJECT) Engine.ERR_DISCONNECTED else Engine.ERR_OTHER; break }
            if (n == 0) continue
            framesRead += n

            for (i in 0 until n) fBuf[i] = inBuf[i] * (1f / 32768f)
            ch.process(fBuf, n)
            for (i in 0 until n) {
                val v = (fBuf[i] * 32767f).toInt()
                outBuf[i] = (if (v > 32767) 32767 else if (v < -32768) -32768 else v).toShort()
            }

            // 第二路拿未延迟的数据
            synchronized(lock2) {
                val t2 = track2
                if (t2 != null && error2 == 0) {
                    val w2 = t2.write(outBuf, 0, n, AudioTrack.WRITE_NON_BLOCKING)
                    if (w2 < 0) error2 = if (w2 == AudioTrack.ERROR_DEAD_OBJECT) Engine.ERR_DISCONNECTED else Engine.ERR_OTHER
                    else written2 += w2
                }
            }

            // 主路延迟线；延迟量变化时在这一块里交叉淡化
            val d = delayFrames
            for (i in 0 until n) dly[(dlyPos + i) and DLY_MASK] = outBuf[i]
            if (d != curDelay || d > 0) {
                for (i in 0 until n) {
                    val now = dly[(dlyPos + i - d) and DLY_MASK]
                    outBuf[i] = if (d == curDelay) now else {
                        val t = (i + 1).toFloat() / n
                        ((1f - t) * dly[(dlyPos + i - curDelay) and DLY_MASK] + t * now).toInt().toShort()
                    }
                }
                curDelay = d
            }
            dlyPos = (dlyPos + n) and DLY_MASK

            val w = trk.write(outBuf, 0, n, AudioTrack.WRITE_NON_BLOCKING)
            if (w < 0) { error = if (w == AudioTrack.ERROR_DEAD_OBJECT) Engine.ERR_DISCONNECTED else Engine.ERR_OTHER; break }
            framesWritten += w

            if (ch.inPeak > inPeakHold) inPeakHold = ch.inPeak
            if (ch.outPeak > outPeakHold) outPeakHold = ch.outPeak

            val now = SystemClock.elapsedRealtime()
            if (ch.inPeak > IDLE_LEVEL) lastSound = now
            if (now - lastStats >= 500) {
                lastStats = now
                // 欠载说明缓冲太浅：加大上限并补半块静音抬高水位
                val ur = trk.underrunCount
                if (ur > lastUnderruns && target < maxTarget) {
                    target = min(maxTarget, target + chunk)
                    trk.setBufferSizeInFrames(target)
                    framesWritten += max(0, trk.write(silence, 0, chunk / 2, AudioTrack.WRITE_NON_BLOCKING))
                }
                lastUnderruns = ur
                latencyMs = measureLatency(rec, trk, inTs, outTs, framesRead, framesWritten)

                val t2 = track2
                val lat2 = if (t2 != null) measureLatency(rec, t2, inTs, outTs2, framesRead, written2) else -1
                latency2Ms = lat2
                // 两路同步：第二路比主路慢多少，主路就延后多少（平滑后变化超过 8 ms 才调）
                if (t2 != null && align && lat2 > 0 && latencyMs > 0) {
                    val diff = (lat2 - latencyMs).toDouble()
                    diffEma = if (diffEma.isNaN()) diff else diffEma + 0.25 * (diff - diffEma)
                    val want = ((diffEma + offsetMs).coerceIn(0.0, MAX_ALIGN_MS) * rate / 1000).toInt()
                    if (kotlin.math.abs(want - delayFrames) > rate * 8 / 1000) delayFrames = want
                } else {
                    diffEma = Double.NaN
                    if (t2 == null || !align) delayFrames = 0
                }
            }
        }
        running = false
    }

    /** 端到端延迟 = 采样被采集到读出的时间 + 写入到从扬声器放出的时间。 */
    private fun measureLatency(
        rec: AudioRecord, trk: AudioTrack, inTs: AudioTimestamp, outTs: AudioTimestamp,
        framesRead: Long, framesWritten: Long,
    ): Int {
        if (rec.getTimestamp(inTs, AudioTimestamp.TIMEBASE_MONOTONIC) != AudioRecord.SUCCESS) return -1
        if (!trk.getTimestamp(outTs)) return -1
        val captured = inTs.nanoTime + (framesRead - inTs.framePosition) * 1_000_000_000L / rate
        val present = outTs.nanoTime + (framesWritten - outTs.framePosition) * 1_000_000_000L / rate
        val ms = ((present - captured) / 1_000_000L).toInt()
        return if (ms in 1..1999) ms else -1
    }

    companion object {
        private const val IDLE_LEVEL = 0.0056f   // -45 dBFS
        private const val DLY = 65536             // 延迟线长度（2 的幂），96 kHz 下也够 500 ms + 一块
        private const val DLY_MASK = DLY - 1
        private const val MAX_ALIGN_MS = 500.0
        private fun roundUp(v: Int, step: Int) = ((v + step - 1) / step) * step
    }
}
