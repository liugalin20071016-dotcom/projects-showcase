package com.galin.livemic

import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build

object AudioDevices {
    const val INPUT_AUTO = "auto"
    const val OUTPUT_SPEAKER = "speaker"

    private val inputTypes = setOf(
        AudioDeviceInfo.TYPE_BUILTIN_MIC,
        AudioDeviceInfo.TYPE_WIRED_HEADSET,
        AudioDeviceInfo.TYPE_USB_DEVICE,
        AudioDeviceInfo.TYPE_USB_HEADSET,
        AudioDeviceInfo.TYPE_USB_ACCESSORY,
    )

    private val externalInputTypes = inputTypes - AudioDeviceInfo.TYPE_BUILTIN_MIC

    private val outputTypes = setOf(
        AudioDeviceInfo.TYPE_BUILTIN_SPEAKER,
        AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
        AudioDeviceInfo.TYPE_WIRED_HEADSET,
        AudioDeviceInfo.TYPE_USB_DEVICE,
        AudioDeviceInfo.TYPE_USB_HEADSET,
        AudioDeviceInfo.TYPE_USB_ACCESSORY,
        AudioDeviceInfo.TYPE_BLUETOOTH_A2DP,
        AudioDeviceInfo.TYPE_BLE_HEADSET,
        AudioDeviceInfo.TYPE_BLE_SPEAKER,
        AudioDeviceInfo.TYPE_HEARING_AID,
        AudioDeviceInfo.TYPE_LINE_ANALOG,
        AudioDeviceInfo.TYPE_LINE_DIGITAL,
        AudioDeviceInfo.TYPE_AUX_LINE,
        AudioDeviceInfo.TYPE_HDMI,
    )

    fun inputs(am: AudioManager): List<AudioDeviceInfo> =
        am.getDevices(AudioManager.GET_DEVICES_INPUTS).filter { it.type in inputTypes }
            .distinctBy { key(it) }
            .sortedBy { if (it.type == AudioDeviceInfo.TYPE_BUILTIN_MIC) 1 else 0 }

    fun outputs(am: AudioManager): List<AudioDeviceInfo> =
        am.getDevices(AudioManager.GET_DEVICES_OUTPUTS).filter { it.type in outputTypes }
            .distinctBy { key(it) }
            .sortedBy { if (it.type == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER) 0 else 1 }

    fun isExternalInput(d: AudioDeviceInfo) = d.type in externalInputTypes

    /** 设备 id 每次插拔都会变，持久化用类型 + 名称。 */
    private fun address(d: AudioDeviceInfo) = if (Build.VERSION.SDK_INT >= 28) d.address.orEmpty() else ""

    fun key(d: AudioDeviceInfo): String = when (d.type) {
        AudioDeviceInfo.TYPE_BUILTIN_MIC -> "mic|${address(d)}"
        AudioDeviceInfo.TYPE_BUILTIN_SPEAKER -> OUTPUT_SPEAKER
        else -> "${d.type}|${d.productName}"
    }

    sealed interface Pick {
        data class Device(val device: AudioDeviceInfo?) : Pick   // null = 交给系统默认
        data object Missing : Pick
    }

    fun pickInput(am: AudioManager, key: String): Pick {
        val list = inputs(am)
        if (key == INPUT_AUTO) return Pick.Device(list.firstOrNull { isExternalInput(it) })
        return list.firstOrNull { key(it) == key }?.let { Pick.Device(it) } ?: Pick.Missing
    }

    fun pickOutput(am: AudioManager, key: String): Pick =
        outputs(am).firstOrNull { key(it) == key }?.let { Pick.Device(it) } ?: Pick.Missing

    fun label(ctx: Context, d: AudioDeviceInfo, isInput: Boolean): String {
        val name = d.productName?.toString()?.trim().orEmpty()
        val product = if (name.isEmpty() || name == Build.MODEL) null else name
        return when (d.type) {
            AudioDeviceInfo.TYPE_BUILTIN_MIC -> when (address(d)) {
                "bottom" -> "手机麦克风（底部）"
                "back" -> "手机麦克风（背面）"
                "top" -> "手机麦克风（顶部）"
                else -> "手机麦克风"
            }
            AudioDeviceInfo.TYPE_BUILTIN_SPEAKER -> "手机扬声器"
            AudioDeviceInfo.TYPE_WIRED_HEADSET -> if (isInput) "有线耳机麦克风" else "有线耳机"
            AudioDeviceInfo.TYPE_WIRED_HEADPHONES -> "有线耳机"
            AudioDeviceInfo.TYPE_USB_DEVICE, AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_USB_ACCESSORY ->
                prettify(product ?: "USB 音频设备") + "（USB）"
            AudioDeviceInfo.TYPE_BLUETOOTH_A2DP -> (product ?: "蓝牙设备") + "（蓝牙）"
            AudioDeviceInfo.TYPE_BLE_HEADSET, AudioDeviceInfo.TYPE_BLE_SPEAKER -> (product ?: "蓝牙设备") + "（蓝牙 LE）"
            AudioDeviceInfo.TYPE_HEARING_AID -> "助听器"
            AudioDeviceInfo.TYPE_HDMI -> "HDMI"
            else -> product ?: "线路输出"
        }
    }

    /** 大疆接收器的 USB 名称通常是全大写英文，换成更好认的写法。 */
    private fun prettify(name: String): String =
        if (name.contains("DJI", ignoreCase = true)) "大疆 " + name.replace(Regex("(?i)DJI\\s*"), "").trim()
        else name
}
