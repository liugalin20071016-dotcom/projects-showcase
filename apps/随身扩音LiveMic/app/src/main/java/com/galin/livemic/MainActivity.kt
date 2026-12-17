package com.galin.livemic

import android.Manifest
import android.annotation.SuppressLint
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.view.HapticFeedbackConstants
import android.view.View
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.graphics.ColorUtils
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import com.galin.livemic.databinding.ActivityMainBinding
import com.google.android.material.color.MaterialColors
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.google.android.material.snackbar.Snackbar
import java.util.Locale
import kotlin.math.log10
import kotlin.math.max

class MainActivity : AppCompatActivity() {

    companion object {
        @Volatile var visible = false
            private set
    }

    private lateinit var b: ActivityMainBinding
    private lateinit var prefs: Prefs
    private lateinit var am: AudioManager
    private val handler = Handler(Looper.getMainLooper())
    private val stats = EngineStats()
    private var meterIn = 0f
    private var meterOut = 0f
    private var lastRunning: Boolean? = null
    private var lastMuted: Boolean? = null
    private var routeIds = 0L
    private var engineInfoShown = ""
    private var alignShown: String? = null

    private val serviceListener: () -> Unit = { refreshAll() }
    private val receiverListener: () -> Unit = { updateReceiver() }

    private val recvTicker = object : Runnable {
        override fun run() = updateReceiver()
    }

    private val deviceCallback = object : AudioDeviceCallback() {
        override fun onAudioDevicesAdded(addedDevices: Array<out AudioDeviceInfo>) = refreshAll()
        override fun onAudioDevicesRemoved(removedDevices: Array<out AudioDeviceInfo>) = refreshAll()
    }

    private val permissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { result ->
        if (result[Manifest.permission.RECORD_AUDIO] == true) startLive()
        else showPermissionHint()
    }

    private val ticker = object : Runnable {
        override fun run() {
            updateLive()
            if (MicService.isRunning) handler.postDelayed(this, 50)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        b = ActivityMainBinding.inflate(layoutInflater)
        setContentView(b.root)
        prefs = Prefs(this)
        am = getSystemService(AudioManager::class.java)

        val padTop = b.content.paddingTop
        val padBottom = b.content.paddingBottom
        ViewCompat.setOnApplyWindowInsetsListener(b.content) { v, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout())
            v.setPadding(v.paddingLeft, padTop + bars.top, v.paddingRight, padBottom + bars.bottom)
            insets
        }

        b.tile.setOnClickListener {
            it.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
            if (MicService.isRunning) MicService.instance?.stopLive(null) else requestStart()
        }
        b.muteButton.setOnClickListener { MicService.instance?.toggleMute() }

        b.gainSlider.value = prefs.gainDb.coerceIn(b.gainSlider.valueFrom, b.gainSlider.valueTo)
        showGain(b.gainSlider.value)
        b.gainSlider.addOnChangeListener { _, v, fromUser ->
            showGain(v)
            if (fromUser) {
                prefs.gainDb = v
                MicService.instance?.applyParams()
            }
        }

        bindSwitch(b.howlSwitch, b.rowHowl, prefs.howlGuard) {
            prefs.howlGuard = it
            MicService.instance?.applyParams()
        }
        bindSwitch(b.voiceSwitch, b.rowVoice, prefs.voiceProcessing) {
            prefs.voiceProcessing = it
            MicService.instance?.restart()
        }
        bindSwitch(b.idleSwitch, b.rowIdle, prefs.idleStop) { prefs.idleStop = it }
        bindSwitch(b.compatSwitch, b.rowCompat, prefs.compatMode) {
            prefs.compatMode = it
            MicService.instance?.restart()
        }

        b.modeGroup.check(when (prefs.mode) {
            LatencyMode.LOW -> R.id.modeLow
            LatencyMode.BALANCED -> R.id.modeBalanced
            LatencyMode.SAVER -> R.id.modeSaver
        })
        showModeDesc()
        b.modeGroup.addOnButtonCheckedListener { _, id, checked ->
            if (!checked) return@addOnButtonCheckedListener
            val mode = when (id) {
                R.id.modeLow -> LatencyMode.LOW
                R.id.modeSaver -> LatencyMode.SAVER
                else -> LatencyMode.BALANCED
            }
            if (mode != prefs.mode) {
                prefs.mode = mode
                engineInfoShown = ""
                showModeDesc()
                MicService.instance?.restart()
            }
        }

        bindSwitch(b.alignSwitch, b.rowAlign, prefs.alignOutputs) {
            prefs.alignOutputs = it
            alignShown = null
            MicService.instance?.applySecondary()
        }

        bindSwitch(b.receiverSwitch, b.rowReceiver, ReceiverService.isRunning) {
            if (it != ReceiverService.isRunning) {
                if (it) ReceiverService.start(this) else ReceiverService.stop(this)
            }
        }

        b.rowInput.setOnClickListener { chooseInput() }
        b.rowOutput.setOnClickListener { chooseOutput() }
        b.rowOutput2.setOnClickListener { chooseOutput2() }
        b.rowPhones.setOnClickListener { choosePhones() }
        b.rowCalibrate.setOnClickListener { startCalibrate() }
        b.rowBattery.setOnClickListener { requestIgnoreBatteryOptimizations() }
    }

    private fun bindSwitch(sw: com.google.android.material.materialswitch.MaterialSwitch, row: View,
                           initial: Boolean, onChange: (Boolean) -> Unit) {
        sw.isChecked = initial
        sw.setOnCheckedChangeListener { _, on -> onChange(on) }
        row.setOnClickListener { sw.toggle() }
    }

    override fun onStart() {
        super.onStart()
        visible = true
        MicService.listeners += serviceListener
        ReceiverService.listeners += receiverListener
        am.registerAudioDeviceCallback(deviceCallback, handler)
        refreshAll()
        updateReceiver()
    }

    override fun onStop() {
        visible = false
        MicService.listeners -= serviceListener
        ReceiverService.listeners -= receiverListener
        handler.removeCallbacks(recvTicker)
        am.unregisterAudioDeviceCallback(deviceCallback)
        handler.removeCallbacks(ticker)
        super.onStop()
    }

    // ---------------- 启动 ----------------

    private fun requestStart() {
        val need = mutableListOf<String>()
        if (!granted(Manifest.permission.RECORD_AUDIO)) need += Manifest.permission.RECORD_AUDIO
        if (Build.VERSION.SDK_INT >= 33 && !granted(Manifest.permission.POST_NOTIFICATIONS))
            need += Manifest.permission.POST_NOTIFICATIONS
        if (need.isEmpty()) startLive() else permissionLauncher.launch(need.toTypedArray())
    }

    private fun granted(p: String) =
        ContextCompat.checkSelfPermission(this, p) == PackageManager.PERMISSION_GRANTED

    private fun startLive() {
        MicService.lastMessage = null
        engineInfoShown = ""
        MicService.start(this)
    }

    private fun showPermissionHint() {
        Snackbar.make(b.root, R.string.need_mic_permission, Snackbar.LENGTH_LONG)
            .setAction(R.string.open_settings) {
                startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", packageName, null)))
            }.show()
    }

    private fun ignoringBatteryOptimizations(): Boolean =
        getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)

    @SuppressLint("BatteryLife")
    private fun requestIgnoreBatteryOptimizations() {
        val direct = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName"))
        val list = Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
        // 个别国产系统屏蔽了直接弹框，退到列表页让用户手动找
        for (i in listOf(direct, list)) {
            try { startActivity(i); return } catch (_: Exception) {}
        }
    }

    // ---------------- 设备选择 ----------------

    private fun chooseInput() {
        val devices = AudioDevices.inputs(am)
        val labels = listOf(getString(R.string.input_auto)) + devices.map { AudioDevices.label(this, it, true) }
        val keys = listOf(AudioDevices.INPUT_AUTO) + devices.map { AudioDevices.key(it) }
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.choose_input)
            .setSingleChoiceItems(labels.toTypedArray(), keys.indexOf(prefs.inputKey)) { d, which ->
                prefs.inputKey = keys[which]
                prefs.inputLabel = labels[which]
                d.dismiss()
                refreshAll()
                MicService.instance?.restart()
            }
            .show()
    }

    private fun chooseOutput() {
        val devices = AudioDevices.outputs(am)
        val labels = devices.map { AudioDevices.label(this, it, false) }
        val keys = devices.map { AudioDevices.key(it) }
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.choose_output)
            .setSingleChoiceItems(labels.toTypedArray(), keys.indexOf(prefs.outputKey)) { d, which ->
                prefs.outputKey = keys[which]
                prefs.outputLabel = labels[which]
                // 主输出和第二路选成同一个设备就没意义了
                if (prefs.output2Key == prefs.outputKey) { prefs.output2Key = ""; prefs.output2Label = "" }
                d.dismiss()
                refreshAll()
                MicService.instance?.restart()
            }
            .show()
    }

    private fun chooseOutput2() {
        val devices = AudioDevices.outputs(am).filter { AudioDevices.key(it) != prefs.outputKey }
        val labels = listOf(getString(R.string.output2_off)) + devices.map { AudioDevices.label(this, it, false) }
        val keys = listOf("") + devices.map { AudioDevices.key(it) }
        val dlg = MaterialAlertDialogBuilder(this).setTitle(R.string.choose_output2)
        if (devices.isEmpty() && prefs.output2Key.isEmpty()) {
            dlg.setMessage(R.string.output2_none).setPositiveButton(android.R.string.ok, null).show()
            return
        }
        dlg.setSingleChoiceItems(labels.toTypedArray(), keys.indexOf(prefs.output2Key)) { d, which ->
            prefs.output2Key = keys[which]
            prefs.output2Label = if (which == 0) "" else labels[which]
            d.dismiss()
            alignShown = null
            refreshAll()
            MicService.instance?.applySecondary()
        }.show()
    }

    // ---------------- 外放手机 ----------------

    /** 已配对的外放手机：点一台可以移除；下面的按钮用配对码再加一台（最多 4 台）。 */
    private fun choosePhones() {
        val phones = prefs.phones
        val dlg = MaterialAlertDialogBuilder(this).setTitle(R.string.phones_title)
        if (phones.isEmpty()) dlg.setMessage(R.string.phones_empty)
        else dlg.setItems(phones.map { phoneLine(it) }.toTypedArray()) { _, which -> confirmRemove(phones[which]) }
        if (phones.size < EngineStats.NET_MAX) dlg.setPositiveButton(R.string.phones_add) { _, _ -> addPhone() }
        dlg.setNegativeButton(R.string.phones_done, null).show()
    }

    /** 列表里一台手机的说明：名字 + 扩音时的实时状态。 */
    private fun phoneLine(ph: NetLink.Phone): String {
        val svc = MicService.instance
        val k = svc?.activePhones?.indexOfFirst { it.code == ph.code && it.host == ph.host } ?: -1
        val state = if (svc == null || !svc.live || k < 0) "" else when (stats.netState[k]) {
            EngineStats.NET_OK -> if (stats.netLatencyMs[k] > 0) getString(R.string.phone_ok, stats.netLatencyMs[k]) else ""
            EngineStats.NET_REJECTED -> getString(R.string.phone_rejected)
            else -> getString(R.string.phone_silent)
        }
        return getString(R.string.phone_line, ph.name, ph.code) + state
    }

    private fun confirmRemove(ph: NetLink.Phone) {
        MaterialAlertDialogBuilder(this)
            .setTitle(getString(R.string.phone_remove_title, ph.name))
            .setNegativeButton(android.R.string.cancel, null)
            .setPositiveButton(R.string.phone_remove) { _, _ ->
                prefs.phones = prefs.phones.filterNot { it.code == ph.code && it.host == ph.host }
                refreshAll()
                MicService.instance?.applyPhones()
            }
            .show()
    }

    /** 输入对方「当外放」卡片上的 4 位配对码，在局域网里广播找它。 */
    private fun addPhone() {
        val input = android.widget.EditText(this).apply {
            hint = "1234"
            inputType = android.text.InputType.TYPE_CLASS_NUMBER
            filters = arrayOf(android.text.InputFilter.LengthFilter(4))
            setSingleLine()
            textSize = 24f
            letterSpacing = 0.3f
        }
        val pad = (24 * resources.displayMetrics.density).toInt()
        val box = android.widget.FrameLayout(this).apply { setPadding(pad, pad / 3, pad, 0); addView(input) }
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.phone_add_title)
            .setMessage(R.string.phone_add_msg)
            .setView(box)
            .setNegativeButton(android.R.string.cancel, null)
            .setPositiveButton(R.string.phone_add_go) { _, _ ->
                val code = input.text.toString().trim().toIntOrNull()
                if (code == null || code !in 1000..9999) {
                    Snackbar.make(b.root, R.string.phone_code_bad, Snackbar.LENGTH_LONG).show()
                    return@setPositiveButton
                }
                val searching = Snackbar.make(b.root, getString(R.string.phone_searching, code), Snackbar.LENGTH_INDEFINITE)
                searching.show()
                Thread({
                    val found = NetLink.findByCode(code)
                    handler.post {
                        searching.dismiss()
                        if (isFinishing) return@post
                        if (found == null) {
                            Snackbar.make(b.root, getString(R.string.phone_not_found, code), Snackbar.LENGTH_LONG).show()
                            return@post
                        }
                        // 同一个配对码只留一台（重新配对时更新地址）
                        prefs.phones = (prefs.phones.filterNot { it.code == code } + found).take(EngineStats.NET_MAX)
                        Snackbar.make(b.root, getString(R.string.phone_added, found.name), Snackbar.LENGTH_LONG).show()
                        refreshAll()
                        MicService.instance?.applyPhones()
                    }
                }, "LiveMicPair").start()
            }
            .show()
        input.requestFocus()
    }

    private fun startCalibrate() {
        val svc = MicService.instance
        if (svc == null || !svc.live || !svc.canCalibrate) {
            val msg = if (svc != null && svc.live && (prefs.compatMode || svc.fellBack))
                R.string.calibrate_need_native else R.string.calibrate_need_live
            Snackbar.make(b.root, msg, Snackbar.LENGTH_LONG).show()
            return
        }
        if (svc.calibrating) return
        val name = svc.output2Label
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.calibrate_confirm_title)
            .setMessage(getString(R.string.calibrate_confirm_msg, name))
            .setNegativeButton(android.R.string.cancel, null)
            .setPositiveButton(R.string.calibrate_start) { _, _ ->
                b.calibrateDesc.setText(R.string.calibrate_running)
                svc.calibrate { r ->
                    val msg = when (r.code) {
                        0 -> getString(R.string.calibrate_ok, name, Math.round(r.secondMs - r.mainMs))
                        CalResult.NO_SECOND -> getString(R.string.calibrate_no_second, name)
                        CalResult.NO_MAIN -> getString(R.string.calibrate_no_main)
                        else -> getString(R.string.calibrate_failed)
                    }
                    if (!isFinishing) {
                        showCalibrateDesc()
                        Snackbar.make(b.root, msg, Snackbar.LENGTH_LONG).show()
                    }
                }
            }
            .show()
    }

    private fun showCalibrateDesc() {
        val gap = prefs.output2Key.takeIf { it.isNotEmpty() }?.let { prefs.measuredGap(it) }
        b.calibrateDesc.text = if (gap == null) getString(R.string.calibrate_desc)
            else getString(R.string.calibrate_done_desc, prefs.output2Label, Math.round(gap))
    }

    /** 第二路的显示名；没设置返回 null。 */
    private fun configuredOutput2(): String? {
        if (prefs.output2Key.isEmpty()) return null
        return when (val pick = AudioDevices.pickOutput(am, prefs.output2Key)) {
            is AudioDevices.Pick.Device -> pick.device?.let { AudioDevices.label(this, it, false) } ?: prefs.output2Label
            AudioDevices.Pick.Missing -> "${prefs.output2Label}（未连接）"
        }
    }

    /** 设置里选的输入，解析成要显示的名字。 */
    private fun configuredInput(): Pair<String, AudioDeviceInfo?> {
        return when (val pick = AudioDevices.pickInput(am, prefs.inputKey)) {
            is AudioDevices.Pick.Device -> {
                val name = pick.device?.let { AudioDevices.label(this, it, true) } ?: "手机麦克风"
                (if (prefs.inputKey == AudioDevices.INPUT_AUTO) "自动 · $name" else name) to pick.device
            }
            AudioDevices.Pick.Missing -> "${prefs.inputLabel}（未连接）" to null
        }
    }

    private fun configuredOutput(): Pair<String, AudioDeviceInfo?> {
        return when (val pick = AudioDevices.pickOutput(am, prefs.outputKey)) {
            is AudioDevices.Pick.Device ->
                (pick.device?.let { AudioDevices.label(this, it, false) } ?: "手机扬声器") to pick.device
            AudioDevices.Pick.Missing -> "${prefs.outputLabel}（未连接）" to null
        }
    }

    // ---------------- 界面刷新 ----------------

    private fun refreshAll() {
        if (!::b.isInitialized) return
        val (inName, inDev) = configuredInput()
        val (outName, outDev) = configuredOutput()
        b.inputValue.text = inName
        b.outputValue.text = outName
        val out2Name = configuredOutput2()
        b.output2Value.text = out2Name ?: getString(R.string.output2_off)
        val phones = prefs.phones
        b.phonesValue.text = when (phones.size) {
            0 -> getString(R.string.phones_none)
            1 -> phones[0].name
            else -> getString(R.string.phones_count, phones.size)
        }
        b.groupAlign.visibility = if (out2Name == null && phones.isEmpty()) View.GONE else View.VISIBLE
        // 声学校准只针对蓝牙等本机设备（外放手机的延迟由它自己回报，是准的）
        val calib = if (out2Name == null) View.GONE else View.VISIBLE
        b.rowCalibrate.visibility = calib
        b.calibrateDivider.visibility = calib
        alignShown = null
        if (MicService.instance?.calibrating != true) showCalibrateDesc()

        val note = if (inDev == null && prefs.inputKey == AudioDevices.INPUT_AUTO &&
            (outDev == null || outDev.type == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER))
            "没有检测到外接麦克风。手机麦克风直接外放很容易啸叫，建议插上大疆接收器或调低音量。"
        else null
        b.deviceNote.text = note
        b.deviceNote.visibility = if (note == null) View.GONE else View.VISIBLE
        b.groupBattery.visibility = if (ignoringBatteryOptimizations()) View.GONE else View.VISIBLE

        MicService.lastMessage?.let {
            MicService.lastMessage = null
            Snackbar.make(b.root, it, Snackbar.LENGTH_LONG).show()
        }

        lastRunning = null
        routeIds = 0L
        updateLive()
        handler.removeCallbacks(ticker)
        if (MicService.isRunning) handler.post(ticker)
    }

    private fun updateLive() {
        val svc = MicService.instance
        val running = svc != null && svc.live
        if (running) svc!!.pollStats(stats) else stats.running = false
        val muted = running && svc!!.muted

        if (running != lastRunning || muted != lastMuted) {
            lastRunning = running
            lastMuted = muted
            applyTileStyle(running, muted)
        }

        if (running) {
            // 实际路由的设备名：id 变了才重新查
            val ids = ((stats.inputDeviceId.toLong() shl 40) or (stats.outputDeviceId.toLong() shl 20)
                or stats.output2DeviceId.toLong())
            if (ids != routeIds) {
                routeIds = ids
                val all = am.getDevices(AudioManager.GET_DEVICES_ALL)
                val inName = all.firstOrNull { it.id == stats.inputDeviceId && it.isSource }
                    ?.let { AudioDevices.label(this, it, true) } ?: svc!!.inputLabel
                val outName = all.firstOrNull { it.id == stats.outputDeviceId && it.isSink }
                    ?.let { AudioDevices.label(this, it, false) } ?: svc!!.outputLabel
                val out2Name = if (stats.output2DeviceId == 0) null
                    else all.firstOrNull { it.id == stats.output2DeviceId && it.isSink }
                        ?.let { AudioDevices.label(this, it, false) } ?: svc!!.output2Label
                b.routeText.text = "$inName → $outName" + (if (out2Name != null) " + $out2Name" else "") +
                    phonesSuffix(svc!!.activePhones.size)
            }

            // 两路同步的说明随实测补偿量更新（按 10 毫秒取整，避免文字频繁跳动）。一对多时不做同步
            val seconds = (if (stats.output2DeviceId != 0) 1 else 0) + svc!!.activePhones.size
            if (seconds > 0) {
                val ms = (Math.abs(stats.alignMs) + 5) / 10 * 10
                val desc = when {
                    !prefs.alignOutputs -> getString(R.string.align_off_desc)
                    seconds > 1 -> getString(R.string.align_multi_desc)
                    ms <= 0 -> getString(R.string.align_desc)
                    else -> getString(R.string.align_desc_live,
                        if (stats.alignMs > 0) "手机这一路" else svc.output2Label, ms)
                }
                if (desc != alignShown) { alignShown = desc; b.alignDesc.text = desc }
            }

            val lat = stats.latencyMs
            setIfChanged(b.latencyValue, if (lat > 0) lat.toString() else "—")
            setVisible(b.latencyValue, true)
            setVisible(b.latencyUnit, lat > 0)

            meterIn = max(levelOf(stats.inPeak), meterIn - 0.025f)
            meterOut = max(levelOf(stats.outPeak), meterOut - 0.025f)
            b.meterIn.level = meterIn
            b.meterOut.level = meterOut

            setIfChanged(b.hintText, if (stats.notches > 0 && prefs.howlGuard)
                getString(R.string.howl_notches, stats.notches) else getString(R.string.tap_to_stop))

            val info = String.format(Locale.ROOT, "当前：%s · 每 %.1f 毫秒处理一次 · 输出缓冲 %.0f 毫秒",
                svc!!.engineLabel, stats.periodMs, stats.bufferMs) +
                (if (stats.output2DeviceId != 0 && stats.latency2Ms > 0)
                    String.format(Locale.ROOT, "\n%s延迟约 %d 毫秒", svc.output2Label, (stats.latency2Ms + 5) / 10 * 10) else "") +
                svc.activePhones.withIndex().joinToString("") { (k, ph) -> "\n" + when (stats.netState[k]) {
                    EngineStats.NET_OK -> getString(R.string.phone_info_ok, ph.name, (stats.netLatencyMs[k] + 5) / 10 * 10)
                    EngineStats.NET_REJECTED -> getString(R.string.phone_info_rejected, ph.name)
                    else -> getString(R.string.phone_info_silent, ph.name)
                } } +
                if (svc.fellBack) "\n" + getString(R.string.fell_back) else ""
            if (info != engineInfoShown) {
                engineInfoShown = info
                showModeDesc()
            }
        } else {
            b.routeText.text = "${configuredInput().first.removePrefix("自动 · ")} → ${configuredOutput().first}" +
                (configuredOutput2()?.let { " + $it" } ?: "") + phonesSuffix(prefs.phones.size)
            if (alignShown == null) {
                alignShown = getString(if (prefs.alignOutputs) R.string.align_desc else R.string.align_off_desc)
                b.alignDesc.text = alignShown
            }
            b.latencyValue.visibility = View.GONE
            b.latencyUnit.visibility = View.GONE
            meterIn = 0f; meterOut = 0f
            b.meterIn.level = 0f
            b.meterOut.level = 0f
            b.hintText.setText(R.string.tap_to_start)
            if (engineInfoShown.isNotEmpty()) {
                engineInfoShown = ""
                showModeDesc()
            }
        }
    }

    private fun phonesSuffix(n: Int) = when (n) {
        0 -> ""
        1 -> " + " + (MicService.instance?.activePhones?.firstOrNull()?.name ?: prefs.phones.firstOrNull()?.name ?: "")
        else -> " + " + getString(R.string.phones_count, n)
    }

    /** 「当外放」一行：开关跟随服务状态，说明文字每秒刷新一次缓冲量。 */
    private fun updateReceiver() {
        if (!::b.isInitialized) return
        val r = ReceiverService.instance
        if (b.receiverSwitch.isChecked != (r != null)) b.receiverSwitch.isChecked = r != null
        val desc = when {
            r == null -> getString(R.string.recv_desc_off)
            r.receiving -> getString(R.string.recv_desc_playing, r.pairCode, r.senderAddress.orEmpty(), r.bufferMs)
            else -> NetLink.localAddresses().let { ips ->
                if (ips.isEmpty()) getString(R.string.recv_desc_no_wifi, r.pairCode)
                else getString(R.string.recv_desc_waiting, r.pairCode, ips.joinToString("、"))
            }
        }
        setIfChanged(b.receiverDesc, desc)
        handler.removeCallbacks(recvTicker)
        if (r != null && visible) handler.postDelayed(recvTicker, 1000)
    }

    /** 文字没变就不碰 TextView：setText 即使内容相同也会触发重新布局和重绘。 */
    private fun setIfChanged(tv: android.widget.TextView, text: CharSequence) {
        if (tv.text.toString() != text.toString()) tv.text = text
    }

    private fun setVisible(v: View, visible: Boolean) {
        val want = if (visible) View.VISIBLE else View.GONE
        if (v.visibility != want) v.visibility = want
    }

    /** -60 dBFS..0 dBFS 映射到 0..1。 */
    private fun levelOf(peak: Float): Float {
        if (peak <= 0.001f) return 0f
        val db = 20f * log10(peak)
        return ((db + 60f) / 60f).coerceIn(0f, 1f)
    }

    private fun applyTileStyle(running: Boolean, muted: Boolean) {
        val bg: Int
        val fg: Int
        if (running && !muted) {
            bg = MaterialColors.getColor(b.tile, androidx.appcompat.R.attr.colorPrimary)
            fg = MaterialColors.getColor(b.tile, com.google.android.material.R.attr.colorOnPrimary)
        } else if (running) {
            bg = MaterialColors.getColor(b.tile, com.google.android.material.R.attr.colorTertiaryContainer)
            fg = MaterialColors.getColor(b.tile, com.google.android.material.R.attr.colorOnTertiaryContainer)
        } else {
            bg = MaterialColors.getColor(b.tile, R.attr.appCardBackground)
            fg = MaterialColors.getColor(b.tile, com.google.android.material.R.attr.colorOnSurface)
        }
        val fg2 = ColorUtils.setAlphaComponent(fg, if (running) 200 else 160)
        b.tile.setCardBackgroundColor(bg)
        b.tileIcon.setImageResource(if (muted) R.drawable.ic_mic_off else R.drawable.ic_mic)
        b.tileIcon.imageTintList = ColorStateList.valueOf(fg)
        b.stateText.setText(when {
            muted -> R.string.state_muted
            running -> R.string.state_on
            else -> R.string.state_off
        })
        b.stateText.setTextColor(fg)
        b.latencyValue.setTextColor(fg)
        b.latencyUnit.setTextColor(fg2)
        b.routeText.setTextColor(fg2)
        b.hintText.setTextColor(fg2)
        b.meterInLabel.setTextColor(fg2)
        b.meterOutLabel.setTextColor(fg2)
        val track = ColorUtils.setAlphaComponent(fg, 40)
        b.meterIn.setColors(track, fg)
        b.meterOut.setColors(track, fg)
        b.muteButton.visibility = if (running) View.VISIBLE else View.GONE
        b.muteButton.setText(if (muted) R.string.unmute else R.string.mute)
        b.muteButton.setIconResource(if (muted) R.drawable.ic_mic else R.drawable.ic_mic_off)
        b.tile.contentDescription = getString(if (running) R.string.tap_to_stop else R.string.tap_to_start)
    }

    private fun showGain(v: Float) {
        val db = Math.round(v)
        b.gainValue.text = when {
            db > 0 -> "+$db dB"
            db < 0 -> "−${-db} dB"
            else -> "0 dB"
        }
    }

    private fun showModeDesc() {
        val base = getString(when (prefs.mode) {
            LatencyMode.LOW -> R.string.mode_low_desc
            LatencyMode.BALANCED -> R.string.mode_balanced_desc
            LatencyMode.SAVER -> R.string.mode_saver_desc
        })
        b.modeDesc.text = if (engineInfoShown.isEmpty()) base else "$base\n$engineInfoShown"
    }
}
