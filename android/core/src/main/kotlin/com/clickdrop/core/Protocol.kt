package com.clickdrop.core

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream

object ProtocolInfo {
    const val VERSION = 1
    const val DEFAULT_PORT = 47823
    const val MAX_CONTROL_FRAME = 1 shl 20
    const val MAX_DATA_CHUNK = 1 shl 20
    const val SEND_CHUNK = 256 * 1024
    const val KIND_WINDOWS = "windows"
    const val KIND_ANDROID = "android"
    const val PURPOSE_PAIR = "pair"
    const val PURPOSE_SEND = "send"
    const val PURPOSE_PING = "ping"
    const val PURPOSE_CLIP = "clip"
    const val PURPOSE_BROWSE = "browse"
}

/** Message types. There is no message that asks the other side to read, open, run or install anything. */
object MessageType {
    const val HELLO = "hello"
    const val PAIR_CONFIRM = "pair-confirm"
    const val PAIR_OK = "pair-ok"
    const val PAIR_NO = "pair-no"
    const val OFFER = "offer"
    const val ANSWER = "answer"
    const val FILE = "file"
    const val FILE_END = "file-end"
    const val FILE_RESULT = "file-result"
    const val DONE = "done"
    const val BYE = "bye"
    const val ERROR = "error"
    const val CLIP = "clip"
    const val CLIP_OK = "clip-ok"
    const val LIST = "list"
    const val LISTING = "listing"
    const val GET = "get"
    const val GET_OK = "get-ok"
}

object Reasons {
    const val DECLINED = "declined"
    const val TIMEOUT = "timeout"
    const val BLOCKED_TYPE = "blocked-type"
    const val NO_SPACE = "no-space"
    const val TOO_MANY = "too-many"
    const val TOO_LARGE = "too-large"
    const val BUSY = "busy"
    const val HASH_MISMATCH = "hash-mismatch"
    const val SIZE_MISMATCH = "size-mismatch"
    const val WRITE_FAILED = "write-failed"
    const val UNKNOWN_DEVICE = "unknown-device"
    const val BAD_TOKEN = "bad-token"
    const val VERSION = "version"
    const val PROTOCOL = "protocol"
    const val CLIPBOARD_OFF = "clipboard-off"
    const val BROWSE_OFF = "browse-off"
    const val NOT_FOUND = "not-found"

    fun describe(code: String?): String = when (code) {
        DECLINED -> "Declined on the other device."
        BROWSE_OFF -> "Browsing is off on the other device. Turn it on there (it asks for its password), then try again."
        NOT_FOUND -> "That file or folder isn't there anymore, or isn't shared."
        TIMEOUT -> "No answer from the other device. Wake it, check it's on the same Wi-Fi, then try again."
        BLOCKED_TYPE -> "This type of file is blocked on the other device."
        NO_SPACE -> "Not enough free space on the other device. Free up space there, then try again."
        TOO_MANY -> "Too many files in one go."
        TOO_LARGE -> "Larger than the other device accepts."
        BUSY -> "The other device is busy. Try again."
        HASH_MISMATCH -> "The copy didn't match the original, so it was deleted."
        SIZE_MISMATCH -> "The file changed size while it was being sent."
        WRITE_FAILED -> "The other device couldn't save the file. Check its free space and save folder, then try again."
        UNKNOWN_DEVICE -> "The other device doesn't trust this one anymore. Pair again."
        BAD_TOKEN -> "This pairing code has expired or was already used. Show a new one on the PC."
        VERSION -> "The other device runs an incompatible version of ClickDrop."
        CLIPBOARD_OFF -> "The other device doesn't accept copied items from this one. Turn it on in its Devices list."
        "unreachable" -> "Can't reach the other device. Check that both are on the same Wi-Fi or hotspot and ClickDrop is running there. Check connection shows what's wrong."
        "paused" -> "ClickDrop is paused on this device."
        "not-paired" -> "This device isn't paired."
        else -> "Something went wrong with the connection."
    }
}

@Serializable
data class Message(
    @SerialName("t") val t: String,
    @SerialName("v") val v: Int? = null,
    @SerialName("name") val name: String? = null,
    @SerialName("kind") val kind: String? = null,
    @SerialName("purpose") val purpose: String? = null,
    @SerialName("token") val token: String? = null,
    @SerialName("port") val port: Int? = null,
    @SerialName("tid") val tid: String? = null,
    @SerialName("files") val files: List<OfferedFile>? = null,
    @SerialName("answers") val answers: List<FileAnswer>? = null,
    @SerialName("declined") val declined: Boolean? = null,
    @SerialName("reason") val reason: String? = null,
    @SerialName("i") val i: Int? = null,
    @SerialName("size") val size: Long? = null,
    @SerialName("sha256") val sha256: String? = null,
    @SerialName("ok") val ok: Boolean? = null,
    @SerialName("held") val held: Boolean? = null,
    @SerialName("saved") val saved: String? = null,
    @SerialName("code") val code: String? = null,
    @SerialName("mime") val mime: String? = null,
    @SerialName("path") val path: String? = null,
    @SerialName("entries") val entries: List<BrowseEntry>? = null,
    @SerialName("more") val more: Boolean? = null,
) {
    companion object {
        fun of(type: String) = Message(t = type)
        fun fail(code: String) = Message(t = MessageType.ERROR, code = code)
    }
}

/** One item in a browsed folder. [mtime] is milliseconds since 1970 (UTC). */
@Serializable
data class BrowseEntry(
    @SerialName("name") val name: String = "",
    @SerialName("dir") val dir: Boolean = false,
    @SerialName("size") val size: Long = -1,
    @SerialName("mtime") val mtime: Long = 0,
)

@Serializable
data class OfferedFile(
    @SerialName("name") val name: String = "",
    @SerialName("size") val size: Long = -1,
    @SerialName("mime") val mime: String? = null,
    /** The folder it sits in, relative to the sent folder, split by "/". Null for a loose file. */
    @SerialName("dir") val dir: String? = null,
)

@Serializable
data class FileAnswer(
    @SerialName("ok") val ok: Boolean = false,
    @SerialName("reason") val reason: String? = null,
)

class ProtocolException(message: String) : IOException(message)

/** The other device reported an error code and closed the conversation. */
class RemoteErrorException(val code: String) : IOException(code)

class ClickDropException(val code: String, message: String) : Exception(message)

internal val ProtocolJson = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
    encodeDefaults = true
}

enum class FrameType(val id: Int) { CONTROL(1), DATA(2), END_OF_FILE(3) }

/**
 * Frames on the wire: [type: 1 byte][length: 4 bytes, big-endian][payload].
 * Control frames carry UTF-8 JSON; data frames carry raw file bytes; end-of-file frames are empty.
 */
class FrameStream(input: InputStream, private val output: OutputStream) {
    private val input = DataInputStream(input)
    private val header = ByteArray(HEADER_SIZE)

    companion object {
        const val HEADER_SIZE = 5
    }

    @Synchronized
    fun writeMessage(message: Message) {
        val json = ProtocolJson.encodeToString(Message.serializer(), message).toByteArray(Charsets.UTF_8)
        if (json.size > ProtocolInfo.MAX_CONTROL_FRAME) throw ProtocolException("Control message too large")
        val frame = ByteArray(HEADER_SIZE + json.size)
        frame[0] = FrameType.CONTROL.id.toByte()
        putInt(frame, 1, json.size)
        System.arraycopy(json, 0, frame, HEADER_SIZE, json.size)
        output.write(frame)
        output.flush()
    }

    /** [buffer] holds the payload at offset [HEADER_SIZE]; the header goes into its first bytes. */
    fun writeDataFrame(buffer: ByteArray, payloadLength: Int) {
        require(payloadLength in 1..ProtocolInfo.MAX_DATA_CHUNK)
        buffer[0] = FrameType.DATA.id.toByte()
        putInt(buffer, 1, payloadLength)
        output.write(buffer, 0, HEADER_SIZE + payloadLength)
    }

    fun writeEndOfFile() {
        val frame = ByteArray(HEADER_SIZE)
        frame[0] = FrameType.END_OF_FILE.id.toByte()
        output.write(frame)
        output.flush()
    }

    /** Returns the frame type and payload length. */
    fun readHeader(): Pair<FrameType, Int> {
        try {
            input.readFully(header)
        } catch (e: EOFException) {
            throw EOFException("Connection closed")
        }
        val length = ((header[1].toInt() and 0xff) shl 24) or ((header[2].toInt() and 0xff) shl 16) or
            ((header[3].toInt() and 0xff) shl 8) or (header[4].toInt() and 0xff)
        val type = when (header[0].toInt()) {
            1 -> FrameType.CONTROL
            2 -> FrameType.DATA
            3 -> FrameType.END_OF_FILE
            else -> throw ProtocolException("Unknown frame type")
        }
        when (type) {
            FrameType.CONTROL -> if (length <= 0 || length > ProtocolInfo.MAX_CONTROL_FRAME) throw ProtocolException("Bad control frame length")
            FrameType.DATA -> if (length <= 0 || length > ProtocolInfo.MAX_DATA_CHUNK) throw ProtocolException("Bad data frame length")
            FrameType.END_OF_FILE -> if (length != 0) throw ProtocolException("Bad end-of-file frame")
        }
        return type to length
    }

    fun readMessage(): Message {
        val (type, length) = readHeader()
        if (type != FrameType.CONTROL) throw ProtocolException("Expected a control message")
        return readMessageBody(length)
    }

    fun readMessageBody(length: Int): Message {
        val body = ByteArray(length)
        input.readFully(body)
        val message = try {
            ProtocolJson.decodeFromString(Message.serializer(), String(body, Charsets.UTF_8))
        } catch (e: Exception) {
            throw ProtocolException("Malformed control message")
        }
        if (message.t.isEmpty()) throw ProtocolException("Control message without a type")
        return message
    }

    fun expect(type: String): Message {
        val message = readMessage()
        if (message.t == MessageType.ERROR) throw RemoteErrorException(message.code ?: Reasons.PROTOCOL)
        if (message.t != type) throw ProtocolException("Expected '$type' but got '${message.t}'")
        return message
    }

    fun readPayload(buffer: ByteArray, length: Int) = input.readFully(buffer, 0, length)

    private fun putInt(b: ByteArray, offset: Int, v: Int) {
        b[offset] = (v ushr 24).toByte()
        b[offset + 1] = (v ushr 16).toByte()
        b[offset + 2] = (v ushr 8).toByte()
        b[offset + 3] = v.toByte()
    }
}
