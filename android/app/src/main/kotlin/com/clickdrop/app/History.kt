package com.clickdrop.app

import com.clickdrop.core.FileSnapshot
import com.clickdrop.core.FileState
import com.clickdrop.core.TransferDirection
import com.clickdrop.core.TransferSnapshot
import com.clickdrop.core.TransferState
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File

/**
 * Every finished transfer, newest first, in ClickDrop's private storage. Names, sizes and results only:
 * never file contents or anything copied. Up to 1000 entries; cleared from Settings.
 */
class TransferHistory(private val file: File) {
    @Serializable
    private data class F(val name: String, val size: Long, val state: String, val reason: String? = null, val saved: String? = null, val held: Boolean = false)

    @Serializable
    private data class E(val id: String, val out: Boolean, val peerPin: String, val peer: String, val started: Long,
        val state: String, val error: String? = null, val total: Long, val files: List<F>)

    private val json = Json { ignoreUnknownKeys = true }
    private val items = ArrayList<TransferSnapshot>()
    private val lock = Any()

    init {
        runCatching {
            if (file.exists()) json.decodeFromString<List<E>>(file.readText()).take(MAX).forEach { items.add(it.toSnapshot()) }
        }
    }

    fun all(): List<TransferSnapshot> = synchronized(lock) { items.toList() }

    fun add(s: TransferSnapshot) {
        if (!s.isFinished) return
        synchronized(lock) {
            items.removeAll { it.id == s.id }
            items.add(0, s.copy(bytesPerSecond = 0.0))
            while (items.size > MAX) items.removeAt(items.size - 1)
            save()
        }
    }

    fun clear() = synchronized(lock) {
        items.clear()
        save()
    }

    private fun save() {
        runCatching {
            val tmp = File(file.parentFile, file.name + ".tmp")
            tmp.writeText(json.encodeToString(items.map { it.toEntry() }))
            tmp.renameTo(file)
        }
    }

    private fun TransferSnapshot.toEntry() = E(id, direction == TransferDirection.OUTGOING, peerPin, peerName, started, state.name, error, totalBytes,
        files.map { F(it.name, it.size, it.state.name, it.reason, it.savedPath, it.held) })

    private fun E.toSnapshot() = TransferSnapshot(id, if (out) TransferDirection.OUTGOING else TransferDirection.INCOMING, peerPin, peer, started,
        runCatching { TransferState.valueOf(state) }.getOrDefault(TransferState.FAILED), error, total, total, 0.0,
        files.map { FileSnapshot(it.name, it.size, it.size, runCatching { FileState.valueOf(it.state) }.getOrDefault(FileState.FAILED), it.reason, it.saved, it.held) })

    companion object {
        const val MAX = 1000

        fun matches(s: TransferSnapshot, query: String): Boolean {
            val q = query.trim()
            if (q.isEmpty()) return true
            return s.peerName.contains(q, true) || s.files.any { it.name.contains(q, true) || (it.savedPath?.contains(q, true) == true) }
        }
    }
}
