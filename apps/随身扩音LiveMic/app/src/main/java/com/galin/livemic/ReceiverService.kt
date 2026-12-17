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
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTimestamp
import android.media.AudioTrack
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Process
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.CopyOnWriteArraySet
import kotlin.math.max
import kotlin.math.min

/**
 * 接收模式：把这台手机当外放，播放局域网里另一台手机发来的声音。
 *
 * 收包线程：UDP 收音频包，按发送端的帧序号写进抖动缓冲（丢包的地方补静音），每 500 ms 回报一次播放延迟。
 * 配对：别的手机广播「谁的配对码是 xxxx」，码对就应答；音频包里的配对码不对就丢掉，并回「拒绝」让对方提示。
 * 播放线程：每 5 ms 从抖动缓冲取一块阻塞写给 AudioTrack。缓冲水位维持在目标值附近：
 * 欠载就把目标调高 10 ms，持续 20 秒没欠载再慢慢调低；小幅偏离每块丢/补 1 帧，消化两台手机的时钟差。
 */
class ReceiverService : Service() {

    companion object {
        const val ACTION_START = "com.galin.livemic.RECV_START"
        const val ACTION_STOP = "com.galin.livemic.RECV_STOP"
        private const val NOTIF_ID = 3
        private const val CH_RECV = "receiver"

        private const val AUDIO_MAGIC = 0x31414D4C   // "LMA1"
        private const val REPORT_MAGIC = 0x31524D4C  // "LMR1"
        private const val REJECT_MAGIC = 0x31584D4C  // "LMX1"
        private const val HDR = 40
        private const val JB = 65536                 // 抖动缓冲（帧），2 的幂
        private const val JB_MASK = JB - 1

        @Volatile var instance: ReceiverService? = null
            private set
        val listeners = CopyOnWriteArraySet<() -> Unit>()
        val isRunning get() = instance != null

        fun start(ctx: Context) {
            ctx.startForegroundService(Intent(ctx, ReceiverService::class.java).setAction(ACTION_START))
        }

        fun stop(ctx: Context) {
            ctx.startService(Intent(ctx, ReceiverService::class.java).setAction(ACTION_STOP))
        }
    }

    private val main = Handler(Looper.getMainLooper())
    @Volatile private var running = false
    private var socket: DatagramSocket? = null
    private var rxThread: Thread? = null
    private var playThread: Thread? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var multicastLock: WifiManager.MulticastLock? = null
    /** 本机配对码（界面显示用）。 */
    var pairCode = 0; private set

    // 抖动缓冲：收包线程写、播放线程读，都在 lock 里
    private val lock = Object()
    private val jb = ShortArray(JB)
    private var maxEnd = -1L          // 已收到的最大帧序号 + 1（发送端的帧时钟）
    private var resync = true         // 下次播放时把读指针放到 maxEnd - target
    @Volatile private var rate = 0
    @Volatile private var lastArrival = 0L

    // 状态（给界面看）
    @Volatile var senderAddress: String? = null; private set
    @Volatile var receiving = false; private set
    @Volatile var bufferMs = 0; private set
    @Volatile var underruns = 0; private set
    @Volatile private var playDelayUs = 0
    @Volatile private var lastSendNs = 0L

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_START -> if (!running) begin()
            else -> { finish(); return START_NOT_STICKY }
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        finish()
        super.onDestroy()
    }

    private fun begin() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CH_RECV, getString(R.string.recv_channel),
            NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) })
        try {
            if (Build.VERSION.SDK_INT >= 29)
                startForeground(NOTIF_ID, buildNotification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
            else startForeground(NOTIF_ID, buildNotification())
        } catch (_: Exception) {
            stopSelf(); return
        }
        val s = try {
            DatagramSocket(null).apply {
                reuseAddress = true
                soTimeout = 500
                bind(InetSocketAddress(NetLink.PORT))
            }
        } catch (_: Exception) {
            MicService.lastMessage = getString(R.string.recv_port_busy)
            stopForeground(STOP_FOREGROUND_REMOVE); stopSelf(); notifyListeners(); return
        }
        socket = s
        pairCode = Prefs(this).pairCode
        running = true
        instance = this
        synchronized(lock) { maxEnd = -1; resync = true }
        holdWifi(true)
        rxThread = Thread({ rxLoop(s) }, "LiveMicRecv").apply { start() }
        playThread = Thread({ playLoop() }, "LiveMicPlay").apply { start() }
        notifyListeners()
    }

    private fun finish() {
        if (instance == null && !running) return
        running = false
        try { socket?.close() } catch (_: Exception) {}
        rxThread?.join(800); rxThread = null
        playThread?.join(800); playThread = null
        socket = null
        holdWifi(false)
        instance = null
        receiving = false
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
        notifyListeners()
    }

    private fun notifyListeners() = main.post { listeners.forEach { it() } }

    // ---------------- 收包 ----------------

    private fun rxLoop(s: DatagramSocket) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        val buf = ByteArray(HDR + 2 * 2048)
        val pkt = DatagramPacket(buf, buf.size)
        val bb = ByteBuffer.wrap(buf).order(ByteOrder.LITTLE_ENDIAN)
        val rep = ByteArray(24)
        val rb = ByteBuffer.wrap(rep).order(ByteOrder.LITTLE_ENDIAN)
        val reject = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putInt(REJECT_MAGIC).putInt(0).array()
        val offer = NetLink.offer(pairCode, deviceName())
        var lastReport = 0L
        var lastReject = 0L
        while (running) {
            try {
                s.receive(pkt)
            } catch (_: SocketTimeoutException) {
                checkIdle(); continue
            } catch (_: Exception) {
                break
            }
            val now = System.nanoTime()
            if (pkt.length >= 8 && bb.getInt(0) == NetLink.QUERY_MAGIC) {     // 别人按配对码找我
                if ((bb.getShort(4).toInt() and 0xffff) == pairCode)
                    try { s.send(DatagramPacket(offer, offer.size, pkt.socketAddress)) } catch (_: Exception) {}
                continue
            }
            if (pkt.length < HDR || bb.getInt(0) != AUDIO_MAGIC) continue
            if ((bb.getShort(14).toInt() and 0xffff) != pairCode) {            // 配对码不对：不放，告诉对方
                if (now - lastReject > 1_000_000_000L) {
                    lastReject = now
                    try { s.send(DatagramPacket(reject, reject.size, pkt.socketAddress)) } catch (_: Exception) {}
                }
                continue
            }
            val r = bb.getInt(8)
            val frames = bb.getShort(12).toInt() and 0xffff
            val index = bb.getLong(16)
            if (r !in 8000..192000 || frames <= 0 || HDR + frames * 2 > pkt.length) continue
            lastSendNs = bb.getLong(24)
            lastArrival = now
            if (r != rate) rate = r
            synchronized(lock) {
                if (maxEnd < 0 || index > maxEnd + JB / 2 || index + frames < maxEnd - JB / 2) {
                    maxEnd = index; resync = true   // 新的一路或发送端重开过
                }
                if (index > maxEnd) for (f in maxEnd until index) jb[(f and JB_MASK.toLong()).toInt()] = 0
                for (i in 0 until frames) jb[((index + i) and JB_MASK.toLong()).toInt()] = bb.getShort(HDR + 2 * i)
                if (index + frames > maxEnd) maxEnd = index + frames
            }
            if (!receiving) {
                receiving = true
                senderAddress = pkt.address?.hostAddress
                notifyListeners()
                main.post { updateNotification() }
            }
            // 回报：对方据此算往返时间（扣掉我们拿着包的时间）和这边的播放延迟
            if (now - lastReport >= 500_000_000L) {
                lastReport = now
                rb.putInt(0, REPORT_MAGIC)
                rb.putInt(4, playDelayUs)
                rb.putLong(8, lastSendNs)
                rb.putLong(16, System.nanoTime() - now)
                try { s.send(DatagramPacket(rep, rep.size, pkt.socketAddress)) } catch (_: Exception) {}
            }
        }
    }

    private fun checkIdle() {
        if (receiving && System.nanoTime() - lastArrival > 2_000_000_000L) {
            receiving = false
            synchronized(lock) { resync = true }
            notifyListeners()
            main.post { updateNotification() }
        }
    }

    // ---------------- 播放 ----------------

    private fun buildTrack(r: Int, chunk: Int): AudioTrack {
        val min = AudioTrack.getMinBufferSize(r, AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT)
        return AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_MEDIA)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(r)
                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setTransferMode(AudioTrack.MODE_STREAM)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .setBufferSizeInBytes(max(min, chunk * 2 * 4))
            .build()
    }

    private fun playLoop() {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        var trk: AudioTrack? = null
        var r = 0
        var chunk = 240
        var out = ShortArray(chunk)
        var rd = 0L
        var target = 0
        var slack = 0
        var written = 0L
        var trkSize = 0
        var lastUnderruns = 0
        val burst = getSystemService(android.media.AudioManager::class.java)
            .getProperty(android.media.AudioManager.PROPERTY_OUTPUT_FRAMES_PER_BUFFER)?.toIntOrNull()?.takeIf { it > 0 } ?: 240
        var lastStat = 0L
        var stableSince = System.nanoTime()
        val ts = AudioTimestamp()
        try {
            while (running) {
                if (rate == 0) { Thread.sleep(20); continue }
                if (rate != r || trk == null) {
                    trk?.let { try { it.stop(); it.release() } catch (_: Exception) {} }
                    r = rate
                    chunk = r / 200
                    out = ShortArray(chunk)
                    target = r * 40 / 1000
                    slack = r * 4 / 1000
                    // 阻塞写会把 AudioTrack 的缓冲塞满：缓冲有多大，就多出多少延迟。所以先压到两块，欠载了再加
                    trk = buildTrack(r, chunk).also {
                        trkSize = min(it.bufferCapacityInFrames, max(2 * chunk, 2 * burst))
                        it.setBufferSizeInFrames(trkSize)
                        lastUnderruns = it.underrunCount
                        it.play()
                    }
                    written = 0
                    synchronized(lock) { resync = true }
                }
                val minTarget = r * 20 / 1000
                val maxTarget = r * 250 / 1000
                var avail: Long
                synchronized(lock) {
                    if (!receiving || maxEnd < 0) {
                        out.fill(0); avail = 0
                    } else {
                        if (resync) { rd = maxEnd - target; resync = false }
                        avail = maxEnd - rd
                        when {
                            avail < chunk -> {                  // 欠载：放静音，目标调高 10 ms
                                out.fill(0)
                                underruns++
                                target = min(maxTarget, target + r / 100)
                                stableSince = System.nanoTime()
                                resync = true
                            }
                            else -> {
                                if (avail > target + slack * 6) rd = maxEnd - target   // 积压太多：跳到目标
                                else if (avail > target + slack) rd += 1                 // 略多：丢 1 帧
                                else if (avail < target - slack) rd -= 1                 // 略少：补 1 帧
                                for (i in 0 until chunk) out[i] = jb[((rd + i) and JB_MASK.toLong()).toInt()]
                                rd += chunk
                            }
                        }
                    }
                }
                val w = trk!!.write(out, 0, chunk, AudioTrack.WRITE_BLOCKING)
                if (w > 0) written += w

                val now = System.nanoTime()
                if (now - stableSince > 20_000_000_000L && target > minTarget) {   // 20 秒没欠载：目标降 5 ms
                    target = max(minTarget, target - r / 200)
                    stableSince = now
                }
                if (now - lastStat > 500_000_000L) {
                    lastStat = now
                    val ur = trk.underrunCount
                    if (ur > lastUnderruns && trkSize < trk.bufferCapacityInFrames) {
                        trkSize = min(trk.bufferCapacityInFrames, trkSize + chunk)
                        trk.setBufferSizeInFrames(trkSize)
                    }
                    lastUnderruns = ur
                    // 这一帧要在缓冲里待多久 + 写进 AudioTrack 到放出来多久
                    var trackUs = 0L
                    if (trk.getTimestamp(ts)) {
                        val present = ts.nanoTime + (written - ts.framePosition) * 1_000_000_000L / r
                        trackUs = max(0L, (present - now) / 1000)
                    }
                    val jbUs = max(0L, avail) * 1_000_000L / r
                    playDelayUs = (jbUs + trackUs).toInt()
                    bufferMs = (jbUs / 1000).toInt()
                }
            }
        } catch (_: Exception) {
        } finally {
            trk?.let { try { it.stop(); it.release() } catch (_: Exception) {} }
        }
    }

    // ---------------- Wi-Fi ----------------

    private fun deviceName(): String {
        val model = Build.MODEL.orEmpty().trim()
        return if (model.isEmpty()) "随身扩音接收端" else model
    }

    private fun holdWifi(on: Boolean) {
        if (on) {
            val wm = applicationContext.getSystemService(WifiManager::class.java)
            val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                else @Suppress("DEPRECATION") WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wifiLock = wm.createWifiLock(mode, "LiveMic:recv").also {
                it.setReferenceCounted(false)
                try { it.acquire() } catch (_: Exception) {}
            }
            // 有的机型熄屏后 Wi-Fi 会过滤广播包，收不到配对查找
            multicastLock = wm.createMulticastLock("LiveMic:pair").also {
                it.setReferenceCounted(false)
                try { it.acquire() } catch (_: Exception) {}
            }
        } else {
            try { wifiLock?.release() } catch (_: Exception) {}
            try { multicastLock?.release() } catch (_: Exception) {}
            wifiLock = null
            multicastLock = null
        }
    }

    // ---------------- 通知 ----------------

    private fun buildNotification(): Notification {
        val stopPi = PendingIntent.getService(this, 10,
            Intent(this, ReceiverService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val openPi = PendingIntent.getActivity(this, 11,
            Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val b = Notification.Builder(this, CH_RECV)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(R.string.recv_notif_title))
            .setContentText(getString(if (receiving) R.string.recv_playing else R.string.recv_waiting))
            .setOngoing(true)
            .setShowWhen(false)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setContentIntent(openPi)
            .addAction(Notification.Action.Builder(Icon.createWithResource(this, R.drawable.ic_notification),
                getString(R.string.notif_stop), stopPi).build())
        if (Build.VERSION.SDK_INT >= 31) b.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE)
        return b.build()
    }

    private fun updateNotification() {
        if (!running) return
        getSystemService(NotificationManager::class.java).notify(NOTIF_ID, buildNotification())
    }
}
