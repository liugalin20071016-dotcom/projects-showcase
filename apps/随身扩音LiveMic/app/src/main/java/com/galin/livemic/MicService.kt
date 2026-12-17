package com.galin.livemic

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.drawable.Icon
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.SystemClock
import java.util.concurrent.CopyOnWriteArraySet

/**
 * 持有音频引擎的前台服务（类型 microphone），保证熄屏和切后台时继续扩音。
 * 界面通过 [instance] 直接读状态、改参数；状态变化通过 [listeners] 通知。
 */
class MicService : Service() {

    companion object {
        const val ACTION_START = "com.galin.livemic.START"
        const val ACTION_STOP = "com.galin.livemic.STOP"
        const val ACTION_MUTE = "com.galin.livemic.MUTE"

        private const val NOTIF_LIVE = 1
        private const val NOTIF_ALERT = 2
        private const val CH_LIVE = "live"
        private const val CH_ALERT = "alert"
        private const val IDLE_SEC = 15 * 60f

        @Volatile var instance: MicService? = null
            private set

        /** 最近一次自动停止的原因，界面显示后清空。 */
        @Volatile var lastMessage: String? = null

        val listeners = CopyOnWriteArraySet<() -> Unit>()

        val isRunning: Boolean get() = instance?.live == true

        fun start(ctx: Context) {
            ctx.startForegroundService(Intent(ctx, MicService::class.java).setAction(ACTION_START))
        }
    }

    private lateinit var prefs: Prefs
    private lateinit var am: AudioManager
    private val main = Handler(Looper.getMainLooper())

    private var engine: Engine? = null
    private val stats = EngineStats()
    private val restartTimes = ArrayDeque<Long>()

    @Volatile var live = false; private set
    var muted = false; private set
    var engineLabel = ""; private set
    /** 本次扩音中 AAudio 出过错，已自动改用兼容引擎。 */
    var fellBack = false; private set

    private var activeInput: AudioDeviceInfo? = null
    private var activeOutput: AudioDeviceInfo? = null
    /** 正在同时外放的第二个设备；设置了但没连上时为 null，连上后自动接入。 */
    private var activeOutput2: AudioDeviceInfo? = null
    /** 正在外放的手机（顺序与引擎里的一致）。它们不是本机音频设备，断开由对方回报超时体现。 */
    var activePhones: List<NetLink.Phone> = emptyList(); private set
    private var wifiLock: WifiManager.WifiLock? = null
    /** 每台外放手机从什么时候开始没回应（0 = 有回应），用来决定何时按配对码重新找它。 */
    private val phoneSilentSince = LongArray(EngineStats.NET_MAX)
    @Volatile private var refinding = false
    private var lastRefind = 0L
    private val output2Failures = ArrayDeque<Long>()
    var inputLabel = ""; private set
    var outputLabel = ""; private set
    var output2Label = ""; private set

    private val monitor = object : Runnable {
        override fun run() {
            if (!live) return
            check()
            if (live) main.postDelayed(this, 500)
        }
    }

    private val deviceCallback = object : AudioDeviceCallback() {
        override fun onAudioDevicesRemoved(removed: Array<out AudioDeviceInfo>) {
            if (!live) return
            val ids = removed.map { it.id }.toSet()
            val inp = activeInput
            val out = activeOutput
            val out2 = activeOutput2
            when {
                inp != null && inp.id in ids -> stopLive(getString(R.string.err_input_lost))
                out != null && out.id in ids && out.type != AudioDeviceInfo.TYPE_BUILTIN_SPEAKER ->
                    stopLive(getString(R.string.err_output_lost))
                // 第二路断开只撤掉它，主路继续；重新连上后 onAudioDevicesAdded 会自动接回
                out2 != null && out2.id in ids -> detachSecondary(getString(R.string.err_output2_lost, output2Label))
            }
        }

        override fun onAudioDevicesAdded(added: Array<out AudioDeviceInfo>) {
            if (!live) return
            // “自动”模式下正在用手机麦克风时插上外接麦克风，自动切过去
            if (activeInput == null && prefs.inputKey == AudioDevices.INPUT_AUTO &&
                added.any { it.isSource && AudioDevices.isExternalInput(it) }) {
                restart()
                return
            }
            if (activeOutput2 == null && prefs.output2Key.isNotEmpty() &&
                added.any { it.isSink && AudioDevices.key(it) == prefs.output2Key }) {
                attachSecondary()
                updateNotification()
                notifyListeners()
            }
        }
    }

    override fun onCreate() {
        super.onCreate()
        prefs = Prefs(this)
        am = getSystemService(AudioManager::class.java)
        instance = this
        ensureChannels()
        am.registerAudioDeviceCallback(deviceCallback, main)
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_START -> startLive()
            ACTION_MUTE -> toggleMute()
            ACTION_STOP -> stopLive(null)
            else -> stopSelf()
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        main.removeCallbacks(monitor)
        engine?.stop()
        engine = null
        live = false
        am.unregisterAudioDeviceCallback(deviceCallback)
        instance = null
        notifyListeners()
        super.onDestroy()
    }

    // ---------------- 引擎调度 ----------------

    private fun startLive() {
        try {
            if (Build.VERSION.SDK_INT >= 29)
                startForeground(NOTIF_LIVE, buildNotification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE)
            else
                startForeground(NOTIF_LIVE, buildNotification())
        } catch (e: Exception) {
            // 没有麦克风权限，或系统不允许此时启动前台服务
            lastMessage = getString(R.string.need_mic_permission)
            stopSelf()
            notifyListeners()
            return
        }
        fellBack = false
        restartTimes.clear()
        if (!openEngine()) return
        updateNotification()
        notifyListeners()
    }

    /** 按当前设置打开引擎；失败时停止服务并返回 false。 */
    private fun openEngine(): Boolean {
        val inPick = AudioDevices.pickInput(am, prefs.inputKey)
        val outPick = AudioDevices.pickOutput(am, prefs.outputKey)
        if (inPick !is AudioDevices.Pick.Device) { stopLive("所选输入设备“${prefs.inputLabel}”未连接"); return false }
        if (outPick !is AudioDevices.Pick.Device) { stopLive("所选输出设备“${prefs.outputLabel}”未连接"); return false }
        activeInput = inPick.device
        activeOutput = outPick.device
        inputLabel = activeInput?.let { AudioDevices.label(this, it, true) } ?: "手机麦克风"
        outputLabel = activeOutput?.let { AudioDevices.label(this, it, false) } ?: "手机扬声器"
        val cfg = EngineConfig(activeInput, activeOutput, prefs.mode, prefs.voiceProcessing)

        val useNative = !fellBack && !prefs.compatMode && NativeEngine.available
        var e: Engine = if (useNative) AAudioEngine() else JavaEngine(this)
        try {
            e.setParams(prefs.gainDb, prefs.howlGuard, muted)
            e.start(cfg)
        } catch (ex: SecurityException) {
            e.stop(); stopLive(getString(R.string.need_mic_permission)); return false
        } catch (ex: Exception) {
            e.stop()
            if (e !is AAudioEngine) { stopLive(getString(R.string.err_start)); return false }
            // AAudio 打不开（个别机型/USB 设备不兼容）→ 自动改用兼容引擎
            fellBack = true
            e = JavaEngine(this)
            try {
                e.setParams(prefs.gainDb, prefs.howlGuard, muted)
                e.start(cfg)
            } catch (ex2: Exception) {
                e.stop(); stopLive(getString(R.string.err_start)); return false
            }
        }
        engine = e
        engineLabel = e.label
        live = true
        attachSecondary()
        attachPhones()
        main.removeCallbacks(monitor)
        main.postDelayed(monitor, 500)
        return true
    }

    // ---------------- 第二路输出 ----------------

    /** 按设置接上第二路。设备没连上就先不接（连上时自动接）；打不开只提示，主路照常。 */
    private fun attachSecondary() {
        val e = engine ?: return
        val key = prefs.output2Key
        val dev = if (key.isEmpty() || key == prefs.outputKey) null
            else (AudioDevices.pickOutput(am, key) as? AudioDevices.Pick.Device)?.device
        try {
            e.setSecondary(dev, prefs.alignOutputs, if (dev == null) 0f else prefs.alignOffset(key))
            activeOutput2 = dev
            output2Label = dev?.let { AudioDevices.label(this, it, false) } ?: ""
        } catch (ex: Exception) {
            try { e.setSecondary(null, false, 0f) } catch (_: Exception) {}
            activeOutput2 = null
            output2Label = ""
            lastMessage = getString(R.string.err_output2_open, prefs.output2Label)
        }
    }

    /** 按设置接上外放手机（整体替换）。兼容模式不支持，只提示，主路照常。 */
    private fun attachPhones() {
        val e = engine ?: return
        val list = prefs.phones.take(EngineStats.NET_MAX)
        try {
            e.setNetTargets(list.map { it.target }, prefs.alignOutputs)
            activePhones = list
        } catch (_: UnsupportedOperationException) {
            activePhones = emptyList()
            lastMessage = getString(R.string.err_net_compat)
        } catch (_: Exception) {
            activePhones = emptyList()
        }
        phoneSilentSince.fill(0)
        holdWifi(activePhones.isNotEmpty())
    }

    /** 界面增删外放手机后调用，不打断主路。 */
    fun applyPhones() {
        if (!live) return
        attachPhones()
        updateNotification()
        notifyListeners()
    }

    /**
     * 外放手机连续 6 秒没回应（换了 Wi-Fi、地址变了），就按配对码在后台重新找一次（每 10 秒最多一次），
     * 找到新地址就更新设置并重新接上。
     */
    private fun checkPhones() {
        if (activePhones.isEmpty()) return
        val now = SystemClock.elapsedRealtime()
        var lost: NetLink.Phone? = null
        activePhones.forEachIndexed { k, ph ->
            if (stats.netState[k] == EngineStats.NET_SILENT) {
                if (phoneSilentSince[k] == 0L) phoneSilentSince[k] = now
                else if (now - phoneSilentSince[k] > 6_000) lost = lost ?: ph
            } else phoneSilentSince[k] = 0
        }
        val ph = lost ?: return
        if (refinding || now - lastRefind < 10_000) return
        refinding = true
        lastRefind = now
        Thread({
            val found = NetLink.findByCode(ph.code)
            main.post {
                refinding = false
                if (found == null || !live || found.host == ph.host) return@post
                prefs.phones = prefs.phones.map { if (it.code == ph.code && it.host == ph.host) found.copy(name = it.name) else it }
                applyPhones()
            }
        }, "LiveMicRefind").start()
    }

    /** 往局域网发声音时让 Wi-Fi 保持低延迟（不进省电模式，否则每隔一两百毫秒才收发一次）。 */
    private fun holdWifi(on: Boolean) {
        val lock = wifiLock ?: if (on) {
            val wm = applicationContext.getSystemService(WifiManager::class.java)
            val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                else @Suppress("DEPRECATION") WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wm.createWifiLock(mode, "LiveMic:send").also { it.setReferenceCounted(false); wifiLock = it }
        } else return
        try { if (on) lock.acquire() else lock.release() } catch (_: Exception) {}
    }

    /** 能不能做声学校准：AAudio 引擎、两路都在放。 */
    val canCalibrate: Boolean get() = live && activeOutput2 != null && engine?.canCalibrate == true

    @Volatile var calibrating = false; private set

    /** 声学校准（约 2 秒，后台线程跑），成功后按第二路设备记住结果。[done] 在主线程回调。 */
    fun calibrate(done: (CalResult) -> Unit) {
        val e = engine
        val key = prefs.output2Key
        if (!canCalibrate || e == null || calibrating) { done(CalResult(CalResult.UNSUPPORTED, 0f, 0f, 0f)); return }
        calibrating = true
        Thread({
            val r = try { e.calibrate() } catch (_: Exception) { CalResult(-4, 0f, 0f, 0f) }
            main.post {
                calibrating = false
                if (r.code == 0) prefs.saveCalibration(key, r.offsetMs, r.secondMs - r.mainMs)
                done(r)
            }
        }, "LiveMicCalibrate").start()
    }

    private fun detachSecondary(message: String?) {
        try { engine?.setSecondary(null, false, 0f) } catch (_: Exception) {}
        activeOutput2 = null
        output2Label = ""
        if (message != null) {
            lastMessage = message
            if (!MainActivity.visible) postAlert(message, getString(R.string.notif_output2_title))
        }
        updateNotification()
        notifyListeners()
    }

    /** 界面改了第二路设备或两路同步开关后调用，不打断主路。 */
    fun applySecondary() {
        if (!live) return
        output2Failures.clear()
        attachSecondary()
        updateNotification()
        notifyListeners()
    }

    /** 第二路出错：设备还在就重开（20 秒内最多 3 次），设备没了就撤掉。 */
    private fun onSecondaryError() {
        val out2 = activeOutput2 ?: return
        val stillThere = am.getDevices(AudioManager.GET_DEVICES_OUTPUTS).any { it.id == out2.id }
        val now = SystemClock.elapsedRealtime()
        while (output2Failures.isNotEmpty() && now - output2Failures.first() > 20_000) output2Failures.removeFirst()
        output2Failures.addLast(now)
        when {
            !stillThere -> detachSecondary(getString(R.string.err_output2_lost, output2Label))
            output2Failures.size > 3 -> detachSecondary(getString(R.string.err_output2_open, output2Label))
            else -> { attachSecondary(); notifyListeners() }
        }
    }

    private fun check() {
        val e = engine ?: return
        e.poll(stats, false)
        when {
            stats.error == Engine.ERR_DISCONNECTED -> onDisconnected()
            stats.error != 0 || !stats.running -> onEngineError()
            prefs.idleStop && stats.quietSec > IDLE_SEC -> stopLive(getString(R.string.err_idle))
            stats.error2 != 0 -> onSecondaryError()
            else -> checkPhones()
        }
    }

    /** 流断开：所选设备没了就停（防啸叫/防外放），否则只是路由变化，重开即可。 */
    private fun onDisconnected() {
        val inIds = am.getDevices(AudioManager.GET_DEVICES_INPUTS).map { it.id }.toSet()
        val outIds = am.getDevices(AudioManager.GET_DEVICES_OUTPUTS).map { it.id }.toSet()
        val inp = activeInput
        val out = activeOutput
        when {
            inp != null && inp.id !in inIds -> stopLive(getString(R.string.err_input_lost))
            out != null && out.type != AudioDeviceInfo.TYPE_BUILTIN_SPEAKER && out.id !in outIds ->
                stopLive(getString(R.string.err_output_lost))
            else -> restartLimited()
        }
    }

    private fun onEngineError() {
        if (engine is AAudioEngine) {
            fellBack = true
            restartLimited()
        } else {
            stopLive(getString(R.string.err_audio))
        }
    }

    /** 20 秒内重开超过 3 次说明设备状态异常，直接停止，避免反复爆音。 */
    private fun restartLimited() {
        val now = SystemClock.elapsedRealtime()
        while (restartTimes.isNotEmpty() && now - restartTimes.first() > 20_000) restartTimes.removeFirst()
        restartTimes.addLast(now)
        if (restartTimes.size > 3) stopLive(getString(R.string.err_audio)) else restart()
    }

    /** 换了设备、模式或人声处理后重开音频流（保持前台服务不断）。 */
    fun restart() {
        if (!live) return
        main.removeCallbacks(monitor)
        engine?.stop()
        engine = null
        if (openEngine()) {
            updateNotification()
            notifyListeners()
        }
    }

    /** 增益、防啸叫、静音变化后调用，不需要重开音频流。 */
    fun applyParams() {
        engine?.setParams(prefs.gainDb, prefs.howlGuard, muted)
    }

    fun toggleMute() {
        if (!live) return
        muted = !muted
        applyParams()
        updateNotification()
        notifyListeners()
    }

    /** 界面刷新用：读取状态并清零峰值保持。 */
    fun pollStats(out: EngineStats) {
        engine?.poll(out, true) ?: run { out.running = false }
    }

    fun stopLive(message: String?) {
        main.removeCallbacks(monitor)
        engine?.stop()
        engine = null
        live = false
        muted = false
        activeInput = null; activeOutput = null; activeOutput2 = null
        activePhones = emptyList()
        holdWifi(false)
        output2Label = ""
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
        if (message != null) {
            lastMessage = message
            if (!MainActivity.visible) postAlert(message, getString(R.string.notif_stopped_title))
        }
        notifyListeners()
    }

    private fun notifyListeners() {
        if (Looper.myLooper() == Looper.getMainLooper()) listeners.forEach { it() }
        else main.post { listeners.forEach { it() } }
    }

    // ---------------- 通知 ----------------

    private fun ensureChannels() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_LIVE, getString(R.string.notif_channel_live),
            NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) })
        nm.createNotificationChannel(NotificationChannel(CH_ALERT, getString(R.string.notif_channel_alert),
            NotificationManager.IMPORTANCE_DEFAULT))
    }

    private fun servicePi(action: String, code: Int) = PendingIntent.getService(
        this, code, Intent(this, MicService::class.java).setAction(action),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun openAppPi() = PendingIntent.getActivity(
        this, 0, Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun buildNotification(): Notification {
        val icon = Icon.createWithResource(this, R.drawable.ic_notification)
        val b = Notification.Builder(this, CH_LIVE)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(if (muted) R.string.state_muted else R.string.state_on))
            .setContentText(if (inputLabel.isEmpty()) null else "$inputLabel → $outputLabel" +
                (if (output2Label.isEmpty()) "" else " + $output2Label") +
                (if (activePhones.isEmpty()) "" else " + " + getString(R.string.phones_count, activePhones.size)))
            .setOngoing(true)
            .setShowWhen(false)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setContentIntent(openAppPi())
            .addAction(Notification.Action.Builder(icon,
                getString(if (muted) R.string.unmute else R.string.mute), servicePi(ACTION_MUTE, 1)).build())
            .addAction(Notification.Action.Builder(icon, getString(R.string.notif_stop), servicePi(ACTION_STOP, 2)).build())
        if (Build.VERSION.SDK_INT >= 31) b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
        return b.build()
    }

    private fun updateNotification() {
        if (!live) return
        getSystemService(NotificationManager::class.java).notify(NOTIF_LIVE, buildNotification())
    }

    private fun postAlert(message: String, title: String) {
        val n = Notification.Builder(this, CH_ALERT)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(message)
            .setStyle(Notification.BigTextStyle().bigText(message))
            .setAutoCancel(true)
            .setContentIntent(openAppPi())
            .build()
        getSystemService(NotificationManager::class.java).notify(NOTIF_ALERT, n)
    }
}
