package com.clickdrop.app

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.net.Uri
import androidx.core.content.FileProvider
import com.clickdrop.core.ClipItem
import com.clickdrop.core.ClipKind
import com.clickdrop.core.ClipRules
import java.io.File

/** What the phone's clipboard holds right now, ready to share with the PC. */
sealed interface PhoneClip {
    data class Text(val text: String) : PhoneClip
    data class Image(val bytes: ByteArray) : PhoneClip
    /** Marked sensitive by the app that copied it (a password manager, a banking app). */
    data object Sensitive : PhoneClip
    data object Empty : PhoneClip
    data object TooLarge : PhoneClip
    data object Unsupported : PhoneClip
}

object PhoneClipboard {
    /** Android 13's flag; the string is used so older SDK constants don't matter. */
    private const val EXTRA_IS_SENSITIVE = "android.content.extra.IS_SENSITIVE"

    /**
     * Reads the clipboard. Android 10+ only allows this while a ClickDrop window has focus,
     * which is why the tile and the shortcut open an invisible window first.
     */
    fun read(context: Context): PhoneClip {
        val cm = context.getSystemService(ClipboardManager::class.java) ?: return PhoneClip.Empty
        val clip = runCatching { cm.primaryClip }.getOrNull() ?: return PhoneClip.Empty
        if (clip.itemCount == 0) return PhoneClip.Empty
        if (isSensitive(clip.description)) return PhoneClip.Sensitive
        val item = clip.getItemAt(0)
        val uri = item.uri
        if (uri != null && uri.scheme == "content" && uri.authority != context.packageName + ".files") {
            val type = runCatching { context.contentResolver.getType(uri) }.getOrNull() ?: clip.description.getMimeType(0)
            if (type != null && type.startsWith("image/")) return readImage(context, uri)
        }
        val text = item.text?.toString() ?: runCatching { item.coerceToText(context)?.toString() }.getOrNull()
        if (text.isNullOrEmpty()) return if (uri != null) PhoneClip.Unsupported else PhoneClip.Empty
        if (text.toByteArray(Charsets.UTF_8).size > ClipRules.MAX_TEXT_BYTES) return PhoneClip.TooLarge
        return PhoneClip.Text(text)
    }

    private fun readImage(context: Context, uri: Uri): PhoneClip {
        val bytes = runCatching {
            context.contentResolver.openInputStream(uri)?.use { input ->
                val out = java.io.ByteArrayOutputStream()
                val buf = ByteArray(64 * 1024)
                while (true) {
                    val n = input.read(buf)
                    if (n < 0) break
                    out.write(buf, 0, n)
                    if (out.size() > ClipRules.MAX_IMAGE_BYTES) return PhoneClip.TooLarge
                }
                out.toByteArray()
            }
        }.getOrNull() ?: return PhoneClip.Unsupported
        return if (ClipRules.imageMime(bytes) != null) PhoneClip.Image(bytes) else PhoneClip.Unsupported
    }

    private fun isSensitive(d: ClipDescription): Boolean =
        d.extras?.getBoolean(EXTRA_IS_SENSITIVE, false) == true

    /** Puts something shared by the PC on the phone's clipboard. Images go through a private, read-only link. */
    fun write(context: Context, item: ClipItem) {
        val cm = context.getSystemService(ClipboardManager::class.java) ?: return
        val data = when (item.kind) {
            ClipKind.IMAGE -> {
                val bytes = item.image ?: return
                val dir = File(context.cacheDir, "clip").apply { mkdirs() }
                dir.listFiles()?.forEach { it.delete() }
                val ext = if (item.mime == "image/png") "png" else "jpg"
                val file = File(dir, "from-pc-${item.receivedAt}.$ext").apply { writeBytes(bytes) }
                val uri = FileProvider.getUriForFile(context, context.packageName + ".files", file)
                ClipData.newUri(context.contentResolver, "Image from ${item.fromName}", uri)
            }
            else -> ClipData.newPlainText("From ${item.fromName}", item.text ?: return)
        }
        cm.setPrimaryClip(data)
    }
}
