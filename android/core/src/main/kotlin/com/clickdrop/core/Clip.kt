package com.clickdrop.core

import java.net.URI

enum class ClipKind(val wire: String) {
    TEXT("text"), LINK("link"), IMAGE("image");

    companion object {
        fun fromWire(s: String?): ClipKind? = entries.firstOrNull { it.wire == s }
    }
}

/** Something copied on one device and shared with the other: text, a link or an image (PNG or JPEG). */
class ClipItem(
    val kind: ClipKind,
    val text: String?,
    val image: ByteArray?,
    val mime: String?,
    val fromPin: String,
    val fromName: String,
    val receivedAt: Long,
)

object ClipRules {
    const val MAX_TEXT_BYTES = 1 shl 20
    const val MAX_IMAGE_BYTES = 25 shl 20
    const val MAX_LINK_LENGTH = 2048
    const val MAX_PER_MINUTE = 30

    /** A single web address (http or https) and nothing else. */
    fun isLink(text: String?): Boolean {
        val t = text?.trim() ?: return false
        if (t.isEmpty() || t.length > MAX_LINK_LENGTH || t.any { it == '\n' || it == '\r' || it == ' ' || it == '\t' }) return false
        val u = try { URI(t) } catch (e: Exception) { return false }
        val scheme = u.scheme?.lowercase() ?: return false
        return (scheme == "http" || scheme == "https") && !u.host.isNullOrEmpty() && u.userInfo == null
    }

    fun kindOfText(text: String) = if (isLink(text)) ClipKind.LINK else ClipKind.TEXT

    /** The image's real type from its first bytes; null when it's neither PNG nor JPEG. */
    fun imageMime(d: ByteArray): String? = when {
        d.size >= 8 && d[0] == 0x89.toByte() && d[1] == 0x50.toByte() && d[2] == 0x4E.toByte() && d[3] == 0x47.toByte() -> "image/png"
        d.size >= 3 && d[0] == 0xFF.toByte() && d[1] == 0xD8.toByte() && d[2] == 0xFF.toByte() -> "image/jpeg"
        else -> null
    }
}

internal fun sha256Hex(data: ByteArray): String =
    java.security.MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }
