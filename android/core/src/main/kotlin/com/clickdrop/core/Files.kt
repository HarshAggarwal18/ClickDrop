package com.clickdrop.core

import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.OutputStream
import java.text.Normalizer
import java.util.concurrent.atomic.AtomicInteger

object FileNames {
    private const val MAX_LENGTH = 180

    private val reserved = setOf(
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    )

    /** Same rules as the Windows app: no folders, hidden direction marks, forbidden characters or device names. */
    /**
     * Turns a folder path chosen by the other device into safe relative segments ("Trip/Day 1"): each segment
     * cleaned like a file name, "." and ".." dropped, at most 12 levels. Null when nothing is left.
     */
    fun safeFolder(dir: String?): String? {
        if (dir.isNullOrBlank()) return null
        val parts = dir.split('/', '\\').map { it.trim() }.filter { it.isNotEmpty() && it != "." && it != ".." }
            .map { sanitize(it).let { s -> if (s.length > 80) s.take(80).trimEnd('.', ' ') else s } }
            .take(12)
        return if (parts.isEmpty()) null else parts.joinToString("/")
    }

    fun sanitize(input: String?): String {
        var name = input ?: ""
        val cut = maxOf(name.lastIndexOf('/'), name.lastIndexOf('\\'))
        if (cut >= 0) name = name.substring(cut + 1)
        val sb = StringBuilder(name.length)
        for (c in Normalizer.normalize(name, Normalizer.Form.NFC)) {
            if (Character.isISOControl(c) || isInvisibleFormatting(c)) continue
            sb.append(if (c in "<>:\"|?*") '_' else c)
        }
        var cleaned = sb.toString().trim().trimEnd('.', ' ')
        while (cleaned.startsWith('.')) cleaned = "_" + cleaned.substring(1)
        if (cleaned.isEmpty()) cleaned = "file"
        val dot = cleaned.indexOf('.')
        val stem = if (dot > 0) cleaned.substring(0, dot) else cleaned
        if (stem.trimEnd(' ').uppercase() in reserved) cleaned = "_$cleaned"
        if (cleaned.length > MAX_LENGTH) {
            var ext = extensionWithCase(cleaned)
            if (ext.length > 20) ext = ""
            cleaned = cleaned.substring(0, MAX_LENGTH - ext.length).trimEnd('.', ' ') + ext
        }
        return cleaned
    }

    /** Lower-case extension including the dot, or "". */
    fun extension(name: String): String = extensionWithCase(name).lowercase()

    private fun extensionWithCase(name: String): String {
        val dot = name.lastIndexOf('.')
        return if (dot <= 0 || dot == name.length - 1) "" else name.substring(dot)
    }

    fun numbered(name: String, n: Int): String {
        val ext = extensionWithCase(name)
        val stem = if (ext.isNotEmpty()) name.substring(0, name.length - ext.length) else name
        return "$stem ($n)$ext"
    }

    private fun isInvisibleFormatting(c: Char) =
        c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\u200E' || c == '\u200F' || c == '\u2028' ||
            c == '\u2029' || c == '\uFEFF' || c == '\u061C' || c in '\u202A'..'\u202E' || c in '\u2066'..'\u2069'
}

enum class FileCategory { IMAGE, VIDEO, AUDIO, DOCUMENT, ARCHIVE, PROGRAM, OTHER }

/** Result of checking a received file: [flagged] files stay in the Inbox with a warning and can't go to the gallery. */
data class FileVerdict(val category: FileCategory, val flagged: Boolean, val reason: String?)

object FileTypes {
    const val SNIFF_LENGTH = 64

    private val images = setOf(".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".avif", ".bmp", ".tif", ".tiff", ".dng")
    private val videos = setOf(".mp4", ".m4v", ".mov", ".3gp", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg", ".ts")
    private val audio = setOf(".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus", ".amr")
    private val documents = setOf(".pdf", ".txt", ".md", ".csv", ".rtf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".epub", ".json", ".xml")
    private val archives = setOf(".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab", ".iso", ".img")
    private val programs = setOf(".exe", ".com", ".scr", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse", ".wsf", ".hta", ".jar", ".lnk", ".dll", ".sh", ".py", ".html", ".htm", ".svg")
    private val androidInstallers = setOf(".apk", ".apks", ".apkm", ".xapk", ".aab", ".dex")

    fun categoryOf(name: String): FileCategory = when (FileNames.extension(name)) {
        in images -> FileCategory.IMAGE
        in videos -> FileCategory.VIDEO
        in audio -> FileCategory.AUDIO
        in documents -> FileCategory.DOCUMENT
        in archives -> FileCategory.ARCHIVE
        in programs, in androidInstallers -> FileCategory.PROGRAM
        else -> FileCategory.OTHER
    }

    /** App installers are refused before a single byte arrives. */
    fun isAndroidInstaller(name: String) = FileNames.extension(name) in androidInstallers

    fun classifyForAndroid(name: String, header: ByteArray): FileVerdict {
        val ext = FileNames.extension(name)
        val category = categoryOf(name)
        val sniffed = sniff(header)
        return when {
            sniffed == "dex" -> FileVerdict(FileCategory.PROGRAM, true, "This is Android app code.")
            sniffed == "pe" || sniffed == "elf" -> FileVerdict(FileCategory.PROGRAM, true, "This is a program for a computer.")
            ext in programs -> FileVerdict(FileCategory.PROGRAM, true, "Programs and scripts can't do anything here, but be careful where you open them.")
            sniffed == "zip-encrypted" -> FileVerdict(FileCategory.ARCHIVE, true, "Encrypted archive. Its contents can't be checked.")
            ext in archives || sniffed == "rar" || sniffed == "7z" -> FileVerdict(FileCategory.ARCHIVE, true, "Archive. Check what's inside before you open it.")
            isMismatch(ext, sniffed, header.size) -> FileVerdict(category, true, "Its contents don't match the $ext name.")
            else -> FileVerdict(category, false, null)
        }
    }

    fun isMismatch(ext: String, sniffed: String, headerLength: Int): Boolean {
        if (headerLength < 12) return false
        val expected = when (ext) {
            ".jpg", ".jpeg" -> "jpeg"
            ".png" -> "png"
            ".gif" -> "gif"
            ".webp" -> "webp"
            ".bmp" -> "bmp"
            ".tif", ".tiff" -> "tiff"
            ".heic", ".heif", ".avif", ".mp4", ".m4v", ".mov", ".3gp", ".m4a" -> "ftyp"
            ".mkv", ".webm" -> "ebml"
            ".pdf" -> "pdf"
            ".zip", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".epub" -> "zip"
            else -> return false
        }
        return when (expected) {
            "zip" -> sniffed != "zip" && sniffed != "zip-encrypted"
            "pdf" -> sniffed != "pdf" && sniffed != "pdf-late"
            else -> sniffed != expected
        }
    }

    fun sniff(h: ByteArray): String {
        fun at(i: Int) = if (i < h.size) h[i].toInt() and 0xff else -1
        fun ascii(i: Int, s: String) = s.indices.all { at(i + it) == s[it].code }
        return when {
            ascii(0, "MZ") -> "pe"
            at(0) == 0x7F && ascii(1, "ELF") -> "elf"
            ascii(0, "dex\n") -> "dex"
            ascii(0, "PK") && (at(2) == 3 || at(2) == 5 || at(2) == 7) ->
                if (at(2) == 3 && h.size >= 8 && (at(6) and 1) == 1) "zip-encrypted" else "zip"
            at(0) == 0xFF && at(1) == 0xD8 && at(2) == 0xFF -> "jpeg"
            at(0) == 0x89 && ascii(1, "PNG") -> "png"
            ascii(0, "GIF8") -> "gif"
            h.size >= 12 && ascii(0, "RIFF") -> when {
                ascii(8, "WEBP") -> "webp"
                ascii(8, "AVI") -> "avi"
                ascii(8, "WAVE") -> "wav"
                else -> "riff"
            }
            h.size >= 12 && ascii(4, "ftyp") -> "ftyp"
            at(0) == 0x1A && at(1) == 0x45 && at(2) == 0xDF && at(3) == 0xA3 -> "ebml"
            ascii(0, "%PDF") -> "pdf"
            ascii(0, "BM") -> "bmp"
            (ascii(0, "II") && at(2) == 42 && at(3) == 0) || (ascii(0, "MM") && at(2) == 0 && at(3) == 42) -> "tiff"
            ascii(0, "Rar!") -> "rar"
            at(0) == '7'.code && at(1) == 'z'.code && at(2) == 0xBC && at(3) == 0xAF && at(4) == 0x27 && at(5) == 0x1C -> "7z"
            at(0) == 0x1F && at(1) == 0x8B -> "gzip"
            ascii(0, "#!") -> "script"
            ascii(0, "ID3") -> "mp3"
            ascii(0, "OggS") -> "ogg"
            ascii(0, "fLaC") -> "flac"
            String(h, Charsets.ISO_8859_1).indexOf("%PDF") > 0 -> "pdf-late"
            else -> ""
        }
    }
}

data class ReceivedFile(val path: String, val held: Boolean, val holdReason: String?)

interface ReceiveStorage {
    fun availableBytes(): Long
    /** [folder] is a safe relative folder from [FileNames.safeFolder], or null. */
    fun create(transferId: String, index: Int, safeName: String, expectedSize: Long, folder: String? = null): IncomingFile
    /** A name for a received folder that doesn't clash with one already there: "Trip", else "Trip (1)", … */
    fun uniqueFolderName(safeName: String): String
}

interface IncomingFile {
    val stream: OutputStream
    /** Called only after size and SHA-256 matched. */
    fun commit(header: ByteArray): ReceivedFile
    fun abort()
}

/**
 * Saves into a private folder (the phone's Inbox). Files are written to a staging folder first and moved
 * into place only after they're verified. Nothing is ever overwritten.
 */
class FolderReceiveStorage(
    val folder: File,
    private val classify: (String, ByteArray) -> FileVerdict = FileTypes::classifyForAndroid,
) : ReceiveStorage {
    val staging = File(folder, ".incoming")
    private val counter = AtomicInteger()

    override fun availableBytes(): Long {
        folder.mkdirs()
        return folder.usableSpace
    }

    fun cleanUpAbandoned() {
        staging.listFiles()?.filter { it.name.endsWith(".part") }?.forEach { it.delete() }
    }

    override fun uniqueFolderName(safeName: String): String {
        for (n in 0 until 10_000) {
            val candidate = if (n == 0) safeName else "$safeName ($n)"
            if (!File(folder, candidate).exists()) return candidate
        }
        return safeName + " " + java.util.UUID.randomUUID().toString().take(6)
    }

    /** The folder inside the Inbox; refuses anything that would end up outside it. */
    private fun inside(relative: String?): File {
        if (relative.isNullOrEmpty()) return folder
        val target = File(folder, relative).canonicalFile
        val root = folder.canonicalFile
        if (!target.path.startsWith(root.path + File.separator)) throw IOException("A folder name tried to leave the Inbox.")
        return target
    }

    override fun create(transferId: String, index: Int, safeName: String, expectedSize: Long, folder: String?): IncomingFile {
        val into = folder
        staging.mkdirs()
        val tid = transferId.filter { it.isLetterOrDigit() }.take(32)
        val part = File(staging, "$tid-$index-${counter.incrementAndGet()}.part")
        if (!part.createNewFile()) throw IOException("Staging file exists")
        val stream = FileOutputStream(part).buffered(1 shl 20)
        return object : IncomingFile {
            private var finished = false
            override val stream: OutputStream = stream

            override fun commit(header: ByteArray): ReceivedFile {
                stream.flush()
                stream.close()
                val verdict = classify(safeName, header)
                val final = moveUnique(part, inside(into), safeName)
                finished = true
                return ReceivedFile(final.absolutePath, verdict.flagged, verdict.reason)
            }

            override fun abort() {
                if (finished) return
                finished = true
                try { stream.close() } catch (_: Exception) { }
                part.delete()
            }
        }
    }

    companion object {
        fun moveUnique(source: File, folder: File, name: String): File {
            folder.mkdirs()
            for (n in 0 until 10_000) {
                val candidate = File(folder, if (n == 0) name else FileNames.numbered(name, n))
                if (candidate.exists()) continue
                try {
                    // Without REPLACE_EXISTING this fails instead of overwriting if the name was taken meanwhile.
                    java.nio.file.Files.move(source.toPath(), candidate.toPath())
                    return candidate
                } catch (_: java.nio.file.FileAlreadyExistsException) {
                }
            }
            throw IOException("Could not find a free file name.")
        }
    }
}
