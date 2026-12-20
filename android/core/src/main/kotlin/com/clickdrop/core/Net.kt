package com.clickdrop.core

import java.io.Closeable
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket
import java.net.SocketException
import java.net.SocketTimeoutException
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.CopyOnWriteArrayList
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509ExtendedTrustManager

object LocalNetwork {
    /** Private IPv4 ranges, link-local and loopback. ClickDrop refuses every other address. */
    fun isLocal(address: InetAddress): Boolean {
        if (address.isLoopbackAddress) return true
        val b = address.address
        return when (address) {
            is Inet4Address -> {
                val b0 = b[0].toInt() and 0xff
                val b1 = b[1].toInt() and 0xff
                b0 == 10 || (b0 == 172 && b1 in 16..31) || (b0 == 192 && b1 == 168) || (b0 == 169 && b1 == 254)
            }
            is Inet6Address -> {
                val b0 = b[0].toInt() and 0xff
                val b1 = b[1].toInt() and 0xff
                (b0 == 0xfe && (b1 and 0xc0) == 0x80) || (b0 and 0xfe) == 0xfc
            }
            else -> false
        }
    }

    /** Parses a numeric address without any DNS lookup; null unless it's a local-network address. */
    fun parseLocal(text: String?): InetAddress? {
        if (text == null) return null
        val numeric = text.matches(Regex("^[0-9.]+$")) || text.contains(':')
        if (!numeric) return null
        val address = try { InetAddress.getByName(text) } catch (e: Exception) { return null }
        return if (isLocal(address)) address else null
    }

    fun localIPv4(): List<InetAddress> = interfaces().flatMap { nic ->
        nic.inetAddresses.toList().filter { it is Inet4Address && !it.isLoopbackAddress && isLocal(it) }
    }.distinct()

    fun broadcastAddresses(): List<InetAddress> {
        val result = interfaces().flatMap { nic ->
            nic.interfaceAddresses.mapNotNull { ia ->
                val a = ia.address
                if (a is Inet4Address && !a.isLoopbackAddress && isLocal(a)) ia.broadcast else null
            }
        }.toMutableList()
        result.add(InetAddress.getByAddress(byteArrayOf(-1, -1, -1, -1)))
        return result.distinct()
    }

    private fun interfaces(): List<NetworkInterface> = try {
        NetworkInterface.getNetworkInterfaces()?.toList()?.filter { it.isUp && !it.isLoopback } ?: emptyList()
    } catch (e: SocketException) {
        emptyList()
    }
}

/** Accepts any certificate during the handshake but remembers it; a pin is checked when one is expected. */
private class PinTrustManager(private val expectedPin: String?) : X509ExtendedTrustManager() {
    private fun check(chain: Array<out X509Certificate>?) {
        if (chain.isNullOrEmpty()) throw CertificateException("No certificate")
        if (expectedPin != null && !Pins.equal(Pins.of(chain[0]), expectedPin)) throw CertificateException("Unexpected device key")
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}

/** A mutually authenticated TLS connection to another device. */
class SecureChannel private constructor(private val socket: SSLSocket, val peerPin: String) : Closeable {
    val frames = FrameStream(socket.inputStream.buffered(64 * 1024), socket.outputStream)
    val remote: InetSocketAddress = socket.remoteSocketAddress as InetSocketAddress

    var readTimeoutMs: Int
        get() = socket.soTimeout
        set(value) { socket.soTimeout = value }

    override fun close() {
        try { socket.close() } catch (_: Exception) { }
    }

    companion object {
        private val PROTOCOLS = arrayOf("TLSv1.3", "TLSv1.2")

        private fun context(identity: DeviceIdentity, expectedPin: String?): SSLContext =
            SSLContext.getInstance("TLS").apply {
                init(arrayOf(identity.keyManager()), arrayOf(PinTrustManager(expectedPin)), SecureRandom())
            }

        private fun configure(s: SSLSocket) {
            val supported = s.supportedProtocols.toSet()
            s.enabledProtocols = PROTOCOLS.filter { it in supported }.toTypedArray()
        }

        fun connect(endpoint: InetSocketAddress, identity: DeviceIdentity, expectedPin: String, timeoutMs: Int): SecureChannel {
            if (!LocalNetwork.isLocal(endpoint.address)) throw SocketException("ClickDrop only connects to devices on the local network.")
            val plain = Socket()
            try {
                plain.tcpNoDelay = true
                plain.connect(endpoint, timeoutMs)
                plain.soTimeout = 10_000
                val ssl = context(identity, expectedPin).socketFactory
                    .createSocket(plain, endpoint.address.hostAddress, endpoint.port, true) as SSLSocket
                configure(ssl)
                ssl.useClientMode = true
                ssl.startHandshake()
                val pin = Pins.of(ssl.session.peerCertificates[0])
                if (!Pins.equal(pin, expectedPin)) {
                    ssl.close()
                    throw CertificateException("Unexpected device key")
                }
                return SecureChannel(ssl, pin)
            } catch (e: Exception) {
                try { plain.close() } catch (_: Exception) { }
                throw e
            }
        }

        /** Completes the handshake for an incoming connection; the caller decides whether [peerPin] is trusted. */
        fun accept(plain: Socket, identity: DeviceIdentity): SecureChannel {
            try {
                plain.tcpNoDelay = true
                plain.soTimeout = 10_000
                val ssl = context(identity, null).socketFactory
                    .createSocket(plain, plain.inetAddress.hostAddress, plain.port, true) as SSLSocket
                configure(ssl)
                ssl.useClientMode = false
                ssl.needClientAuth = true
                ssl.startHandshake()
                val pin = Pins.of(ssl.session.peerCertificates[0])
                return SecureChannel(ssl, pin)
            } catch (e: Exception) {
                try { plain.close() } catch (_: Exception) { }
                throw e
            }
        }
    }
}

/**
 * Finds paired devices whose address changed, by UDP broadcast. Answers are only hints: the real check is the
 * key pin on connect. Packets: "CDQ1 <fromShortId> <targetShortId|*>" and "CDA1 <fromShortId> <tcpPort>".
 */
class Discovery(
    private val udpPort: Int,
    private val myShortId: String,
    private val tcpPort: () -> Int,
    private val isPairedShortId: (String) -> Boolean,
) : Closeable {
    private var socket: DatagramSocket? = null
    private val listeners = CopyOnWriteArrayList<(String, InetSocketAddress) -> Unit>()

    val isListening get() = socket != null

    fun start() {
        if (socket != null) return
        val s = try {
            DatagramSocket(null).apply { broadcast = true; bind(InetSocketAddress(udpPort)) }
        } catch (e: SocketException) {
            return
        }
        socket = s
        Thread({ receiveLoop(s) }, "clickdrop-discovery").apply { isDaemon = true }.start()
    }

    override fun close() {
        socket?.close()
        socket = null
    }

    fun find(targetShortId: String, waitMs: Long): List<InetSocketAddress> {
        val found = CopyOnWriteArrayList<InetSocketAddress>()
        val listener: (String, InetSocketAddress) -> Unit = { from, ep -> if (from == targetShortId && ep !in found) found.add(ep) }
        listeners.add(listener)
        val sender = try { DatagramSocket().apply { broadcast = true; soTimeout = 200 } } catch (e: SocketException) { listeners.remove(listener); return emptyList() }
        try {
            val query = "CDQ1 $myShortId $targetShortId".toByteArray(Charsets.US_ASCII)
            val deadline = System.currentTimeMillis() + waitMs
            var nextSend = 0L
            val buf = ByteArray(256)
            while (System.currentTimeMillis() < deadline) {
                if (System.currentTimeMillis() >= nextSend) {
                    for (b in LocalNetwork.broadcastAddresses()) {
                        try { sender.send(DatagramPacket(query, query.size, b, udpPort)) } catch (_: Exception) { }
                    }
                    nextSend = System.currentTimeMillis() + waitMs / 2
                }
                try {
                    val p = DatagramPacket(buf, buf.size)
                    sender.receive(p)
                    handleAnswer(p)
                } catch (_: SocketTimeoutException) {
                }
            }
        } finally {
            sender.close()
            listeners.remove(listener)
        }
        return found.toList()
    }

    private fun receiveLoop(s: DatagramSocket) {
        val buf = ByteArray(256)
        while (!s.isClosed) {
            val p = DatagramPacket(buf, buf.size)
            try { s.receive(p) } catch (e: Exception) { if (s.isClosed) return else continue }
            if (p.length > 128 || !LocalNetwork.isLocal(p.address)) continue
            val parts = String(p.data, 0, p.length, Charsets.US_ASCII).split(' ')
            if (parts.size == 3 && parts[0] == "CDQ1") {
                val forMe = parts[2] == myShortId || parts[2] == "*"
                if (!forMe || !isPairedShortId(parts[1])) continue
                val answer = "CDA1 $myShortId ${tcpPort()}".toByteArray(Charsets.US_ASCII)
                try { s.send(DatagramPacket(answer, answer.size, p.address, p.port)) } catch (_: Exception) { }
            } else {
                handleAnswer(p)
            }
        }
    }

    private fun handleAnswer(p: DatagramPacket) {
        if (p.length > 128 || !LocalNetwork.isLocal(p.address)) return
        val parts = String(p.data, 0, p.length, Charsets.US_ASCII).split(' ')
        if (parts.size != 3 || parts[0] != "CDA1") return
        val port = parts[2].toIntOrNull() ?: return
        if (port !in 1..65535) return
        val ep = InetSocketAddress(p.address, port)
        for (l in listeners) l(parts[1], ep)
    }
}
