package com.clickdrop.core

import java.io.Closeable
import java.io.File
import java.io.FileInputStream
import java.io.InputStream
import java.util.UUID

enum class TransferDirection { OUTGOING, INCOMING }

enum class TransferState { CONNECTING, WAITING_FOR_APPROVAL, TRANSFERRING, DONE, PARTLY_DONE, FAILED, CANCELED, DECLINED }

enum class FileState { PENDING, TRANSFERRING, DONE, FAILED, SKIPPED }

/** A file to send. [open] is called once, when its turn comes. */
class OutgoingFile(
    val name: String,
    /** Size in bytes, or -1 when unknown. */
    val size: Long,
    val mime: String? = null,
    /** For a file inside a sent folder: its folder, relative and split by "/", starting with the folder's name. */
    val folder: String? = null,
    val open: () -> InputStream,
) {
    companion object {
        fun fromFile(f: File, folder: String? = null) = OutgoingFile(f.name, f.length(), folder = folder) { FileInputStream(f) }
    }
}

data class FileSnapshot(
    val name: String,
    val size: Long,
    val bytesDone: Long = 0,
    val state: FileState = FileState.PENDING,
    val reason: String? = null,
    val savedPath: String? = null,
    val held: Boolean = false,
    val holdReason: String? = null,
    val sha256: String? = null,
)

data class TransferSnapshot(
    val id: String,
    val direction: TransferDirection,
    val peerPin: String,
    val peerName: String,
    val started: Long,
    val state: TransferState,
    val error: String?,
    val totalBytes: Long,
    val bytesDone: Long,
    val bytesPerSecond: Double,
    val files: List<FileSnapshot>,
) {
    val isFinished get() = state in setOf(TransferState.DONE, TransferState.PARTLY_DONE, TransferState.FAILED, TransferState.CANCELED, TransferState.DECLINED)
    val secondsLeft: Double? get() = if (bytesPerSecond > 1 && totalBytes > 0 && bytesDone <= totalBytes) (totalBytes - bytesDone) / bytesPerSecond else null
}

/** Mutable state of one transfer; readers take snapshots. */
class TransferJob(
    val id: String,
    val direction: TransferDirection,
    val peerPin: String,
    val peerName: String,
    files: List<Pair<String, Long>>,
    val sources: List<OutgoingFile>? = null,
) {
    private val lock = Any()
    private val files = files.map { FileSnapshot(it.first, it.second) }.toMutableList()
    private var state = TransferState.CONNECTING
    private var error: String? = null
    private var bytesDone = 0L
    private var speed = 0.0
    private var windowBytes = 0L
    private var windowStart = System.nanoTime()
    val started = System.currentTimeMillis()

    @Volatile var isCanceled = false
        private set
    @Volatile private var closeOnCancel: Closeable? = null

    fun cancel() {
        isCanceled = true
        try { closeOnCancel?.close() } catch (_: Exception) { }
    }

    /** The connection to close if the transfer is canceled. */
    fun attach(c: Closeable?) {
        closeOnCancel = c
        if (isCanceled) try { c?.close() } catch (_: Exception) { }
    }

    fun setState(s: TransferState, err: String? = null) = synchronized(lock) {
        state = s
        if (err != null) error = err
    }

    fun setFiles(change: (Int, FileSnapshot) -> FileSnapshot) = synchronized(lock) {
        for (i in files.indices) files[i] = change(i, files[i])
    }

    fun setFile(i: Int, change: (FileSnapshot) -> FileSnapshot) = synchronized(lock) { files[i] = change(files[i]) }

    fun addBytes(i: Int, n: Long) = synchronized(lock) {
        bytesDone += n
        files[i] = files[i].copy(bytesDone = files[i].bytesDone + n)
        windowBytes += n
        val now = System.nanoTime()
        val seconds = (now - windowStart) / 1e9
        if (seconds >= 0.5) {
            val current = windowBytes / seconds
            speed = if (speed <= 0) current else speed * 0.6 + current * 0.4
            windowBytes = 0
            windowStart = now
        }
    }

    fun snapshot(): TransferSnapshot = synchronized(lock) {
        val total = files.filter { it.state != FileState.SKIPPED && it.size > 0 }.sumOf { it.size }
        TransferSnapshot(id, direction, peerPin, peerName, started, state, error, total, bytesDone,
            if (state == TransferState.TRANSFERRING) speed else 0.0, files.toList())
    }

    companion object {
        fun newId() = UUID.randomUUID().toString().replace("-", "")
    }
}
