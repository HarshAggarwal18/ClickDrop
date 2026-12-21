package com.clickdrop.app

import java.text.DateFormat
import java.util.Date
import kotlin.math.ceil

object Format {
    fun bytes(n: Long): String {
        if (n < 0) return ""
        if (n < 1000) return "$n B"
        val units = arrayOf("KB", "MB", "GB", "TB")
        var v = n.toDouble() / 1000
        var u = 0
        while (v >= 1000 && u < units.size - 1) { v /= 1000; u++ }
        return (if (v < 10) String.format("%.1f", v) else String.format("%.0f", v)) + " " + units[u]
    }

    fun speed(bps: Double) = bytes(bps.toLong()) + "/s"

    fun duration(seconds: Double): String = when {
        seconds < 1 -> "under a second"
        seconds < 60 -> "${ceil(seconds).toInt()} s"
        seconds < 3600 -> "${(seconds / 60).toInt()} min ${(seconds % 60).toInt()} s"
        else -> "${(seconds / 3600).toInt()} h ${((seconds % 3600) / 60).toInt()} min"
    }

    fun files(n: Int) = if (n == 1) "1 file" else "$n files"

    fun ago(millis: Long?): String {
        if (millis == null) return "never"
        val d = (System.currentTimeMillis() - millis) / 1000
        return when {
            d < 60 -> "just now"
            d < 3600 -> "${d / 60} min ago"
            d < 86400 -> "${d / 3600} h ago"
            else -> DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(millis))
        }
    }

    fun time(millis: Long): String = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(millis))

    /** "1a2b 3c4d 5e6f 7a8b" */
    fun shortId(pin: String): String = pin.take(16).chunked(4).joinToString(" ")

    /** One line, quoted, shortened: "Meet at 6 by the…" */
    fun preview(text: String, max: Int = 90): String {
        val flat = text.trim().replace(Regex("\\s+"), " ")
        return "\u201C" + (if (flat.length > max) flat.take(max - 1).trimEnd() + "\u2026" else flat) + "\u201D"
    }

    /**
     * Where a link goes, the way to judge it: the real host (look-alike letters stay as xn-- so they can't pose
     * as a familiar name), without "www.", and "Not secure" for plain http.
     */
    fun describeLink(url: String): String {
        val u = runCatching { java.net.URI(url.trim()) }.getOrNull() ?: return url.take(60)
        val host = (u.host ?: return url.take(60)).lowercase().removePrefix("www.")
        val path = u.rawPath?.takeIf { it.length > 1 }?.let { if (it.length > 28) it.take(27) + "\u2026" else it } ?: ""
        return (if (u.scheme.equals("http", true)) "Not secure \u00B7 " else "") + host + path
    }
}
