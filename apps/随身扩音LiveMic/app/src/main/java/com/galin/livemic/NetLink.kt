package com.galin.livemic

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * 外放手机（局域网）：另一台手机打开「让这台手机当外放」后显示 4 位配对码，
 * 这边输入配对码，在局域网里广播「谁的配对码是 xxxx」，对方应答后记下它的地址。
 * 之后每个音频包都带着配对码，码不对的包对方直接丢掉并回「拒绝」。只在同一个 Wi-Fi / 热点里工作，不访问外网。
 *
 * 包格式（小端，与 livemic.c、ReceiverService 一致）：
 *   查找 LMQ1：magic, u16 配对码, u16 0
 *   应答 LMO1：magic, u16 配对码, u16 名字字节数, UTF-8 名字
 */
object NetLink {
    const val PORT = 47100
    const val QUERY_MAGIC = 0x31514D4C   // "LMQ1"
    const val OFFER_MAGIC = 0x314F4D4C   // "LMO1"

    data class Phone(val name: String, val host: String, val port: Int, val code: Int) {
        fun encode() = "$code\t$host\t$port\t${name.replace('\t', ' ').replace('\n', ' ')}"
        val target get() = NetTarget(host, port, code)

        companion object {
            fun decode(line: String): Phone? {
                val f = line.split('\t')
                if (f.size < 4) return null
                val code = f[0].toIntOrNull() ?: return null
                val port = f[2].toIntOrNull() ?: return null
                return Phone(f[3], f[1], port, code)
            }
        }
    }

    /**
     * 按配对码找外放手机：向所有局域网广播地址（以及本机回环，方便单机测试）发查找包，
     * 最多重试 3 次、共约 1.5 秒。阻塞，须在后台线程调用。找不到返回 null。
     */
    fun findByCode(code: Int): Phone? {
        val query = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN)
            .putInt(QUERY_MAGIC).putShort(code.toShort()).putShort(0).array()
        val targets = broadcastAddresses() + InetAddress.getByName("127.0.0.1")
        return try {
            DatagramSocket().use { s ->
                s.broadcast = true
                s.soTimeout = 500
                val buf = ByteArray(256)
                repeat(3) {
                    for (a in targets) {
                        try { s.send(DatagramPacket(query, query.size, InetSocketAddress(a, PORT))) } catch (_: Exception) {}
                    }
                    val deadline = System.nanoTime() + 500_000_000L
                    while (System.nanoTime() < deadline) {
                        val p = DatagramPacket(buf, buf.size)
                        try { s.receive(p) } catch (_: SocketTimeoutException) { break }
                        parseOffer(p, code)?.let { return it }
                    }
                }
                null
            }
        } catch (_: Exception) {
            null
        }
    }

    private fun parseOffer(p: DatagramPacket, code: Int): Phone? {
        if (p.length < 8) return null
        val bb = ByteBuffer.wrap(p.data, 0, p.length).order(ByteOrder.LITTLE_ENDIAN)
        if (bb.getInt(0) != OFFER_MAGIC || (bb.getShort(4).toInt() and 0xffff) != code) return null
        val len = (bb.getShort(6).toInt() and 0xffff).coerceAtMost(p.length - 8)
        val name = String(p.data, 8, len, Charsets.UTF_8).ifBlank { "外放手机" }
        val host = p.address?.hostAddress ?: return null
        return Phone(name, host, p.port, code)
    }

    /** 应答包（接收端用）。 */
    fun offer(code: Int, name: String): ByteArray {
        val nb = name.toByteArray(Charsets.UTF_8).let { if (it.size > 120) it.copyOf(120) else it }
        return ByteBuffer.allocate(8 + nb.size).order(ByteOrder.LITTLE_ENDIAN)
            .putInt(OFFER_MAGIC).putShort(code.toShort()).putShort(nb.size.toShort()).put(nb).array()
    }

    private fun lanInterfaces() = try {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { it.isUp && !it.isLoopback && LAN_IF.any { p -> it.name.startsWith(p) } }
    } catch (_: Exception) {
        emptyList()
    }

    private fun broadcastAddresses(): List<InetAddress> =
        (lanInterfaces().flatMap { i -> i.interfaceAddresses.mapNotNull { it.broadcast } } +
            InetAddress.getByName("255.255.255.255")).distinct()

    /**
     * 本机在 Wi-Fi / 热点上的 IPv4 地址（显示给用户看，排查用）。
     * 只看 Wi-Fi、热点、有线网卡，排除蜂窝和 VPN（tun）——它们的地址对方连不上。
     */
    fun localAddresses(): List<String> =
        lanInterfaces().flatMap { it.inetAddresses.toList() }.filterIsInstance<Inet4Address>().mapNotNull { it.hostAddress }

    private val LAN_IF = listOf("wlan", "swlan", "ap", "softap", "eth", "rndis", "bt-pan")
}
