package com.galin.livemic

import android.media.AudioDeviceInfo

enum class LatencyMode { LOW, BALANCED, SAVER }

data class EngineConfig(
    val input: AudioDeviceInfo?,
    val output: AudioDeviceInfo?,
    val mode: LatencyMode,
    val voiceProcessing: Boolean,
)

/** 引擎状态快照，由 [Engine.poll] 填充。 */
class EngineStats {
    var running = false
    var inPeak = 0f
    var outPeak = 0f
    var latencyMs = -1
    var notches = 0
    var error = 0
    var inputDeviceId = 0
    var outputDeviceId = 0
    var exclusive = false
    var quietSec = 0f
    var bufferMs = 0f
    var periodMs = 0f

    // 第二路输出（本机的蓝牙/有线设备，没开时 output2DeviceId = 0）
    var output2DeviceId = 0
    var latency2Ms = -1
    /** 两路同步补偿：正数 = 主路被延后的毫秒数，负数 = 第二路被延后的毫秒数。 */
    var alignMs = 0
    var error2 = 0

    // 外放手机，顺序与 [Engine.setNetTargets] 传入的一致
    /** 每台的状态：[NET_OK] 在收、[NET_SILENT] 没回应、[NET_REJECTED] 配对码不对。 */
    val netState = IntArray(NET_MAX)
    val netLatencyMs = IntArray(NET_MAX)

    companion object {
        const val NET_MAX = 4
        const val NET_REJECTED = -1
        const val NET_SILENT = 0
        const val NET_OK = 1
    }
}

/** 一台外放手机（开着「让这台手机当外放」）：地址、端口、配对码。 */
data class NetTarget(val host: String, val port: Int, val code: Int)

/**
 * 声学校准结果：两路各自实测的端到端延迟（毫秒）和时间戳修正量。
 * [code]：0 成功，-1 没录到第二路，-2 没录到主路，其余为失败。
 */
data class CalResult(val code: Int, val mainMs: Float, val secondMs: Float, val offsetMs: Float) {
    companion object {
        const val NO_SECOND = -1
        const val NO_MAIN = -2
        const val UNSUPPORTED = -5
    }
}

/** 音频直通引擎：AAudio 原生实现为主，Java 实现兜底。 */
interface Engine {
    /** 给用户看的通道说明，如「AAudio 独占通道」。 */
    val label: String

    /** 打开设备并开始扩音；失败时抛异常。 */
    fun start(cfg: EngineConfig)
    fun stop()
    fun setParams(gainDb: Float, howlGuard: Boolean, muted: Boolean)

    /**
     * 同时外放的第二个本机设备（如蓝牙音箱），null 表示关闭。须在 [start] 之后调用，失败时抛异常（主路不受影响）。
     * [align] 为 true 时自动给快的一路补延迟，让两路同时出声；[offsetMs] 是声学校准得出的、
     * 时间戳算不到的那部分延迟（第二路实际比时间戳显示的多慢多少）。
     * 两路同步只在「正好一个第二路」（一个蓝牙音箱，或一台外放手机）时生效，一对多时各台收到就放。
     */
    fun setSecondary(output: AudioDeviceInfo?, align: Boolean, offsetMs: Float)

    /** 设置外放手机列表（整体替换，空列表 = 全关）。返回连上的台数；不支持时抛 UnsupportedOperationException。 */
    fun setNetTargets(targets: List<NetTarget>, align: Boolean): Int =
        if (targets.isEmpty()) 0 else throw UnsupportedOperationException("兼容模式不支持外放手机")

    /** 是否支持 [calibrate]（只有 AAudio 引擎支持）。 */
    val canCalibrate: Boolean get() = false

    /** 声学校准，阻塞约 2 秒，须在后台线程调用。 */
    fun calibrate(): CalResult = CalResult(CalResult.UNSUPPORTED, 0f, 0f, 0f)

    /** 读取状态；[resetPeaks] 为 true 时清零峰值保持（界面刷新用）。 */
    fun poll(stats: EngineStats, resetPeaks: Boolean)

    companion object {
        /** 设备断开（与 AAUDIO_ERROR_DISCONNECTED 相同）。 */
        const val ERR_DISCONNECTED = -899
        const val ERR_OTHER = -1
    }
}
