package com.clickdrop.core

import java.security.SecureRandom

data class BrowseListing(val entries: List<BrowseEntry>, val more: Boolean)

/**
 * What this device lets a paired device browse. Read-only by design: it can only list folders and send a copy
 * of a file through the normal, verified transfer. There is no way to write, rename, delete or run anything.
 */
interface BrowseSource {
    /** True only while the user has switched browsing on, on this device, for this peer, and the device is unlocked. */
    fun isOpenTo(peerPin: String): Boolean

    /** "" lists the shared roots. Throws [ClickDropException] (not-found, browse-off). */
    fun list(peerPin: String, path: String): BrowseListing

    /** A shared file to send. Throws [ClickDropException] like [list]. */
    fun open(peerPin: String, path: String): OutgoingFile
}

private val random = SecureRandom()

/** Lists a folder on a paired device that has browsing switched on for this one. */
fun ClickDropNode.listRemote(peerPin: String, path: String): BrowseListing {
    val reply = browseRequest(peerPin, Message(t = MessageType.LIST, path = path), MessageType.LISTING)
    return BrowseListing(reply.entries ?: emptyList(), reply.more == true)
}

/**
 * Asks a browsed device for a copy of one file. It arrives as an ordinary transfer (checked, verified, held for
 * review when unusual) without a prompt, because this device asked for it. Returns the transfer's id.
 */
fun ClickDropNode.requestFile(peerPin: String, path: String): String {
    val id = ByteArray(16).also { random.nextBytes(it) }.joinToString("") { "%02x".format(it) }
    val key = "$peerPin/$id"
    val now = System.currentTimeMillis()
    requestedFiles.entries.removeIf { now - it.value > 120_000 }
    requestedFiles[key] = now
    try {
        browseRequest(peerPin, Message(t = MessageType.GET, path = path, tid = id), MessageType.GET_OK)
        return id
    } catch (e: Exception) {
        requestedFiles.remove(key)
        throw e
    }
}

private fun ClickDropNode.browseRequest(peerPin: String, request: Message, expected: String): Message {
    val peer = trust.find(peerPin) ?: throw ClickDropException("not-paired", Reasons.describe("not-paired"))
    if (isPaused) throw ClickDropException("paused", Reasons.describe("paused"))
    val ch = connectToPeer(peer) ?: throw ClickDropException("unreachable", Reasons.describe("unreachable"))
    ch.use {
        try {
            ch.readTimeoutMs = 30_000
            ch.frames.writeMessage(hello(ProtocolInfo.PURPOSE_BROWSE))
            ch.frames.expect(MessageType.HELLO)
            ch.frames.writeMessage(request)
            return ch.frames.expect(expected)
        } catch (e: RemoteErrorException) {
            throw ClickDropException(e.code, Reasons.describe(e.code))
        } catch (e: ClickDropException) {
            throw e
        } catch (e: Exception) {
            throw ClickDropException("unreachable", Reasons.describe("unreachable"))
        }
    }
}

internal fun ClickDropNode.serveBrowse(ch: SecureChannel, peer: TrustedDevice) {
    val f = ch.frames
    ch.readTimeoutMs = 10_000
    val request = f.readMessage()
    val source = browseSource
    if (source == null || !source.isOpenTo(peer.pin)) { trySend(f, Message.fail(Reasons.BROWSE_OFF)); return }
    val path = request.path ?: ""
    if (path.length > 4096) { trySend(f, Message.fail(Reasons.NOT_FOUND)); return }
    try {
        val id = request.tid
        when {
            request.t == MessageType.LIST -> {
                val listing = source.list(peer.pin, path)
                f.writeMessage(Message(t = MessageType.LISTING, entries = listing.entries, more = if (listing.more) true else null))
            }
            request.t == MessageType.GET && id != null && id.length == 32 && id.all { it in '0'..'9' || it in 'a'..'f' } -> {
                val file = source.open(peer.pin, path)
                startSend(peer.pin, listOf(file), id)
                f.writeMessage(Message(t = MessageType.GET_OK, tid = id))
            }
            else -> trySend(f, Message.fail(Reasons.PROTOCOL))
        }
    } catch (e: ClickDropException) {
        trySend(f, Message.fail(e.code))
    } catch (e: Exception) {
        trySend(f, Message.fail(Reasons.NOT_FOUND))
    }
}
