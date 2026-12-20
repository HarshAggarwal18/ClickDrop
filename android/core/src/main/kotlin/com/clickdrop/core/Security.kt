package com.clickdrop.core

import java.net.Socket
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.KeyStore
import java.security.MessageDigest
import java.security.Principal
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.cert.Certificate
import java.security.cert.X509Certificate
import java.util.Base64
import javax.net.ssl.SSLEngine
import javax.net.ssl.X509ExtendedKeyManager

/** This device's key and self-signed certificate, held in a KeyStore (AndroidKeyStore on the phone). */
class DeviceIdentity(private val keyStore: KeyStore, private val alias: String, private val password: CharArray? = null) {
    val certificate: X509Certificate = keyStore.getCertificate(alias) as X509Certificate
    val pin: String = Pins.of(certificate)
    val shortId: String get() = Pins.short(pin)

    fun keyManager(): X509ExtendedKeyManager {
        val key = keyStore.getKey(alias, password) as PrivateKey
        return SingleKeyManager(alias, key, arrayOf(certificate))
    }
}

/** Always presents the one device key, whatever the other side asks for. */
private class SingleKeyManager(
    private val alias: String,
    private val key: PrivateKey,
    private val chain: Array<X509Certificate>,
) : X509ExtendedKeyManager() {
    private fun serverAlias(keyType: String?): String? =
        if (keyType == null || keyType.uppercase().contains("EC")) alias else null

    override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?) = alias
    override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, engine: SSLEngine?) = alias
    override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?) = serverAlias(keyType)
    override fun chooseEngineServerAlias(keyType: String?, issuers: Array<out Principal>?, engine: SSLEngine?) = serverAlias(keyType)
    override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?) = arrayOf(alias)
    override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?) = arrayOf(alias)
    override fun getCertificateChain(a: String?) = if (a == alias) chain else null
    override fun getPrivateKey(a: String?) = if (a == alias) key else null
}

object Pins {
    /** Lower-case hex SHA-256 of the certificate's SubjectPublicKeyInfo. */
    fun of(certificate: Certificate): String = hex(sha256(certificate.publicKey.encoded))

    fun short(pin: String): String = if (pin.length >= 16) pin.substring(0, 16) else pin

    fun isWellFormed(pin: String?): Boolean =
        pin != null && pin.length == 64 && pin.all { it in '0'..'9' || it in 'a'..'f' }

    fun equal(a: String, b: String): Boolean =
        MessageDigest.isEqual(a.toByteArray(Charsets.US_ASCII), b.toByteArray(Charsets.US_ASCII))
}

internal fun sha256(data: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(data)

internal fun hex(bytes: ByteArray): String {
    val chars = "0123456789abcdef"
    val sb = StringBuilder(bytes.size * 2)
    for (b in bytes) {
        sb.append(chars[(b.toInt() shr 4) and 0xf]).append(chars[b.toInt() and 0xf])
    }
    return sb.toString()
}

object PairingCode {
    /** The six digits both screens show; derived from both keys and the one-time token. */
    fun compute(serverPin: String, clientPin: String, token: String): String {
        val hash = sha256("clickdrop-pair-v1|$serverPin|$clientPin|$token".toByteArray(Charsets.UTF_8))
        val value = ((hash[0].toLong() and 0xff) shl 24) or ((hash[1].toLong() and 0xff) shl 16) or
            ((hash[2].toLong() and 0xff) shl 8) or (hash[3].toLong() and 0xff)
        return (value % 1_000_000).toString().padStart(6, '0')
    }

    fun newToken(): String {
        val bytes = ByteArray(16).also { SecureRandom().nextBytes(it) }
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    fun tokenEquals(expected: String, actual: String?): Boolean =
        actual != null && MessageDigest.isEqual(expected.toByteArray(Charsets.US_ASCII), actual.toByteArray(Charsets.US_ASCII))
}

/** What the PC's QR code carries: where to connect, which key to expect, a one-time token and the PC's name. */
data class PairingInvite(val hosts: List<String>, val port: Int, val pin: String, val token: String, val name: String) {
    fun toUri(): String = buildString {
        append(PREFIX)
        append("v=").append(ProtocolInfo.VERSION)
        append("&h=").append(enc(hosts.joinToString(",")))
        append("&p=").append(port)
        append("&k=").append(pin)
        append("&t=").append(enc(token))
        append("&n=").append(enc(name))
    }

    companion object {
        const val PREFIX = "clickdrop://pair?"

        fun parse(text: String?): PairingInvite? {
            if (text == null || !text.startsWith(PREFIX) || text.length > 2048) return null
            val fields = HashMap<String, String>()
            for (part in text.substring(PREFIX.length).split('&')) {
                val eq = part.indexOf('=')
                if (eq <= 0) continue
                fields[part.substring(0, eq)] = try { dec(part.substring(eq + 1)) } catch (e: IllegalArgumentException) { return null }
            }
            if (fields["v"] != ProtocolInfo.VERSION.toString()) return null
            val pin = fields["k"]
            if (!Pins.isWellFormed(pin)) return null
            val token = fields["t"] ?: return null
            if (token.length !in 16..64) return null
            val port = fields["p"]?.toIntOrNull() ?: return null
            if (port !in 1..65535) return null
            val hosts = fields["h"]?.split(',')?.map { it.trim() }?.filter { it.isNotEmpty() }?.take(8) ?: return null
            if (hosts.isEmpty()) return null
            val name = fields["n"]?.takeIf { it.isNotBlank() } ?: "PC"
            return PairingInvite(hosts, port, pin!!, token, name)
        }

        // %20 for spaces, matching .NET's Uri.EscapeDataString.
        private fun enc(s: String) = URLEncoder.encode(s, "UTF-8").replace("+", "%20")
        private fun dec(s: String) = URLDecoder.decode(s.replace("+", "%2B"), "UTF-8")
    }
}
