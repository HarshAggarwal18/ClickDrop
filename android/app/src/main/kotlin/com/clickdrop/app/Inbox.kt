package com.clickdrop.app

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import com.clickdrop.core.FileCategory
import com.clickdrop.core.FileNames
import com.clickdrop.core.FileTypes
import com.clickdrop.core.FolderReceiveStorage
import java.io.File
import java.io.FileInputStream
import java.io.IOException

/**
 * Received files wait here, in the app's private storage, until you save or share them. Nothing is opened,
 * previewed or thumbnailed here, so a booby-trapped file can't run just by arriving.
 */
class Inbox(private val context: Context) {
    val folder: File = File(context.filesDir, "inbox").apply { mkdirs() }

    data class Item(
        val file: File,
        val name: String,
        val size: Long,
        val modified: Long,
        val category: FileCategory,
        val flagged: Boolean,
        val reason: String?,
        /** For a file that arrived inside a folder: that folder, relative to the Inbox ("Trip/Day 1"). */
        val folder: String? = null,
    )

    /** Every received file, including those inside received folders. The hidden staging folder is skipped. */
    fun list(): List<Item> =
        folder.walkTopDown().onEnter { it == folder || !it.name.startsWith(".") }
            .filter { it.isFile && !it.name.startsWith(".") }
            .sortedByDescending { it.lastModified() }.map(::describe).toList()

    fun describe(file: File): Item {
        val header = ByteArray(FileTypes.SNIFF_LENGTH)
        val n = try { FileInputStream(file).use { it.read(header) }.coerceAtLeast(0) } catch (_: IOException) { 0 }
        val verdict = FileTypes.classifyForAndroid(file.name, header.copyOf(n))
        val rel = file.parentFile?.takeIf { it != folder }?.relativeTo(folder)?.invariantSeparatorsPath
        return Item(file, file.name, file.length(), file.lastModified(), verdict.category, verdict.flagged, verdict.reason, rel)
    }

    fun delete(item: Item) {
        item.file.delete()
        pruneEmptyFolders(item.file.parentFile)
    }

    /** Removes folders left empty after their files were saved or deleted, up to the Inbox itself. */
    private fun pruneEmptyFolders(start: File?) {
        var dir = start
        while (dir != null && dir != folder && dir.startsWith(folder) && dir.list()?.isEmpty() == true) {
            dir.delete()
            dir = dir.parentFile
        }
    }

    private fun mimeOf(name: String): String =
        MimeTypeMap.getSingleton().getMimeTypeFromExtension(FileNames.extension(name)) ?: "application/octet-stream"

    /**
     * Copies a file to shared storage (photos and videos to the Gallery, everything else to Downloads/ClickDrop)
     * and removes it from the Inbox. Existing files are never replaced. Returns a short description of where it went.
     */
    fun save(item: Item): String {
        val mime = mimeOf(item.name)
        // Flagged files never go to a media collection, where gallery apps would parse them automatically.
        val (collection, dir, label) = when {
            item.flagged -> Triple(downloads(), Environment.DIRECTORY_DOWNLOADS, "Downloads")
            item.category == FileCategory.IMAGE && mime.startsWith("image/") ->
                Triple(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, Environment.DIRECTORY_PICTURES, "Gallery")
            item.category == FileCategory.VIDEO && mime.startsWith("video/") ->
                Triple(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, Environment.DIRECTORY_MOVIES, "Gallery")
            item.category == FileCategory.AUDIO && mime.startsWith("audio/") ->
                Triple(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, Environment.DIRECTORY_MUSIC, "Music")
            else -> Triple(downloads(), Environment.DIRECTORY_DOWNLOADS, "Downloads")
        }
        val safeMime = if (item.flagged) "application/octet-stream" else mime
        if (Build.VERSION.SDK_INT >= 29) {
            val resolver = context.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.MediaColumns.DISPLAY_NAME, item.name)
                put(MediaStore.MediaColumns.MIME_TYPE, safeMime)
                put(MediaStore.MediaColumns.RELATIVE_PATH, "$dir/ClickDrop" + (item.folder?.let { "/$it" } ?: ""))
                put(MediaStore.MediaColumns.IS_PENDING, 1)
            }
            val uri = resolver.insert(collection!!, values) ?: throw IOException("Couldn't create the file.")
            try {
                resolver.openOutputStream(uri)?.use { out -> FileInputStream(item.file).use { it.copyTo(out, 1 shl 20) } }
                    ?: throw IOException("Couldn't write the file.")
                resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
            } catch (e: Exception) {
                resolver.delete(uri, null, null)
                throw e
            }
        } else {
            @Suppress("DEPRECATION")
            val target = File(Environment.getExternalStoragePublicDirectory(dir), "ClickDrop" + (item.folder?.let { "/$it" } ?: "")).apply { mkdirs() }
            val copy = File(item.file.parentFile, ".save-" + System.nanoTime())
            item.file.copyTo(copy)
            val final = FolderReceiveStorage.moveUnique(copy, target, item.name)
            MediaScannerConnection.scanFile(context, arrayOf(final.absolutePath), arrayOf(safeMime), null)
        }
        delete(item)
        return "$label › ClickDrop" + (item.folder?.let { " › $it" } ?: "")
    }

    private fun downloads(): Uri? = if (Build.VERSION.SDK_INT >= 29) MediaStore.Downloads.EXTERNAL_CONTENT_URI else null

    /** Lets you pick an app to open or share the file with. ClickDrop itself never opens it. */
    fun shareIntent(item: Item): Intent {
        val uri = FileProvider.getUriForFile(context, context.packageName + ".files", item.file)
        val send = Intent(Intent.ACTION_SEND).apply {
            type = if (item.flagged) "application/octet-stream" else mimeOf(item.name)
            putExtra(Intent.EXTRA_STREAM, uri)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        return Intent.createChooser(send, item.name)
    }
}
