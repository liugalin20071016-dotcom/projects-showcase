package com.galin.livemic

import android.content.Context

class Prefs(ctx: Context) {
    private val sp = ctx.getSharedPreferences("livemic", Context.MODE_PRIVATE)

    var inputKey: String
        get() = sp.getString("input", AudioDevices.INPUT_AUTO)!!
        set(v) = sp.edit().putString("input", v).apply()

    var outputKey: String
        get() = sp.getString("output", AudioDevices.OUTPUT_SPEAKER)!!
        set(v) = sp.edit().putString("output", v).apply()

    /** 选中设备时记下的名字，设备不在时用来提示。 */
    var inputLabel: String
        get() = sp.getString("inputLabel", "")!!
        set(v) = sp.edit().putString("inputLabel", v).apply()

    var outputLabel: String
        get() = sp.getString("outputLabel", "手机扬声器")!!
        set(v) = sp.edit().putString("outputLabel", v).apply()

    /** 同时外放的第二个设备，空 = 不开。 */
    var output2Key: String
        get() = sp.getString("output2", "")!!
        set(v) = sp.edit().putString("output2", v).apply()

    var output2Label: String
        get() = sp.getString("output2Label", "")!!
        set(v) = sp.edit().putString("output2Label", v).apply()

    /** 已配对的外放手机（最多 [EngineStats.NET_MAX] 台），按添加顺序。 */
    var phones: List<NetLink.Phone>
        get() = sp.getString("phones", "")!!.lines().mapNotNull { NetLink.Phone.decode(it) }
        set(v) = sp.edit().putString("phones", v.joinToString("\n") { it.encode() }).apply()

    /** 本机当外放时的 4 位配对码，第一次用时随机生成，之后固定（换手机才需要重新配对）。 */
    val pairCode: Int
        get() {
            val c = sp.getInt("pairCode", 0)
            if (c in 1000..9999) return c
            val n = (1000..9999).random()
            sp.edit().putInt("pairCode", n).apply()
            return n
        }

    /** 两路同步：补偿蓝牙延迟，让两边同时出声。 */
    var alignOutputs: Boolean
        get() = sp.getBoolean("align", true)
        set(v) = sp.edit().putBoolean("align", v).apply()

    /** 声学校准得出的时间戳修正量（毫秒），按第二路设备分别记。 */
    fun alignOffset(key: String): Float = sp.getFloat("calOffset|$key", 0f)

    /** 上次实测的「第二路比主路慢多少毫秒」，没测过返回 null。 */
    fun measuredGap(key: String): Float? =
        if (sp.contains("calGap|$key")) sp.getFloat("calGap|$key", 0f) else null

    fun saveCalibration(key: String, offsetMs: Float, gapMs: Float) =
        sp.edit().putFloat("calOffset|$key", offsetMs).putFloat("calGap|$key", gapMs).apply()

    var mode: LatencyMode
        get() = LatencyMode.entries.getOrElse(sp.getInt("mode", LatencyMode.BALANCED.ordinal)) { LatencyMode.BALANCED }
        set(v) = sp.edit().putInt("mode", v.ordinal).apply()

    var gainDb: Float
        get() = sp.getFloat("gain", 0f)
        set(v) = sp.edit().putFloat("gain", v).apply()

    var howlGuard: Boolean
        get() = sp.getBoolean("howl", true)
        set(v) = sp.edit().putBoolean("howl", v).apply()

    var voiceProcessing: Boolean
        get() = sp.getBoolean("voice", false)
        set(v) = sp.edit().putBoolean("voice", v).apply()

    /** 强制使用 Java 兼容引擎。 */
    var compatMode: Boolean
        get() = sp.getBoolean("compat", false)
        set(v) = sp.edit().putBoolean("compat", v).apply()

    var idleStop: Boolean
        get() = sp.getBoolean("idle", true)
        set(v) = sp.edit().putBoolean("idle", v).apply()
}
