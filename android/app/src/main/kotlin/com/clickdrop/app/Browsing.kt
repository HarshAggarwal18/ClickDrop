package com.clickdrop.app

import android.app.KeyguardManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Log
import com.clickdrop.core.BrowseEntry
import com.clickdrop.core.BrowseListing
import com.clickdrop.core.BrowseSource
import com.clickdrop.core.ClickDropException
import com.clickdrop.core.OutgoingFile
import com.clickdrop.core.Reasons
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONObject
import java.io.File
import java.io.FileNotFoundException
import java.security.KeyStore
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Timer
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import kotlin.concurrent.schedule

enum class PasswordCheck { OK, WRONG, LOCKED_OUT, NOT_SET }

/**
 * The password that switches browsing on. Never stored: only a salted, deliberately slow one-way hash
 * (PBKDF2-HMAC-SHA256, 600,000 rounds), and that record is encrypted with an AES key kept inside Android
 * Keystore, so the file is useless off this phone. Five wrong tries lock it for 15 minutes.
 */
class BrowsePassword(private val file: File) {
    private val lock = Any()

    val isSet get() = read() != null

    val lockedUntil: Long?
        get() = read()?.optLong("lockedUntil", 0)?.takeIf { it > System.currentTimeMillis() }

    val triesLeft get() = (MAX_FAILURES - (read()?.optInt("failures", 0) ?: 0)).coerceAtLeast(0)

    /** Slow on purpose: call it off the main thread. */
    fun set(password: String) {
        weakness(password)?.let { throw IllegalArgumentException(it) }
        val salt = ByteArray(16).also { SecureRandom().nextBytes(it) }
        synchronized(lock) {
            write(JSONObject().put("salt", b64(salt)).put("hash", b64(hash(password, salt, ROUNDS))).put("rounds", ROUNDS)
                .put("failures", 0).put("lockedUntil", 0))
        }
    }

    /** Slow on purpose: call it off the main thread. */
    fun check(password: String): PasswordCheck = synchronized(lock) {
        val r = read() ?: return PasswordCheck.NOT_SET
        if (r.optLong("lockedUntil", 0) > System.currentTimeMillis()) return PasswordCheck.LOCKED_OUT
        val expected = unb64(r.getString("hash"))
        val actual = hash(password, unb64(r.getString("salt")), r.optInt("rounds", ROUNDS))
        if (MessageDigest.isEqual(expected, actual)) {
            write(r.put("failures", 0).put("lockedUntil", 0))
            return PasswordCheck.OK
        }
        val failures = r.optInt("failures", 0) + 1
        if (failures >= MAX_FAILURES) {
            write(r.put("failures", 0).put("lockedUntil", System.currentTimeMillis() + LOCKOUT_MS))
            return PasswordCheck.LOCKED_OUT
        }
        write(r.put("failures", failures))
        PasswordCheck.WRONG
    }

    fun forget() { synchronized(lock) { file.delete() } }

    private fun read(): JSONObject? = try {
        if (!file.exists()) null else {
            val bytes = file.readBytes()
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes, 0, 12))
            JSONObject(String(cipher.doFinal(bytes, 12, bytes.size - 12), Charsets.UTF_8)).takeIf { it.has("hash") && it.has("salt") }
        }
    } catch (e: Exception) {
        Log.w("ClickDrop", "Browse password record unreadable", e)
        null
    }

    private fun write(json: JSONObject) {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val data = cipher.iv + cipher.doFinal(json.toString().toByteArray(Charsets.UTF_8))
        val tmp = File(file.path + ".tmp")
        tmp.writeBytes(data)
        if (!tmp.renameTo(file)) { file.delete(); tmp.renameTo(file) }
    }

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder(KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build())
        }.generateKey()
    }

    companion object {
        const val MIN_LENGTH = 8
        private const val ROUNDS = 600_000
        private const val MAX_FAILURES = 5
        private const val LOCKOUT_MS = 15 * 60_000L
        private const val KEY_ALIAS = "clickdrop-browse-lock-v1"

        fun weakness(password: String): String? = when {
            password.length < MIN_LENGTH -> "Use at least $MIN_LENGTH characters."
            password.toSet().size < 4 -> "Use a less repetitive password."
            else -> null
        }

        private fun hash(password: String, salt: ByteArray, rounds: Int): ByteArray {
            val spec = PBEKeySpec(password.toCharArray(), salt, rounds, 256)
            try { return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).encoded } finally { spec.clearPassword() }
        }

        private fun b64(b: ByteArray) = android.util.Base64.encodeToString(b, android.util.Base64.NO_WRAP)
        private fun unb64(s: String) = android.util.Base64.decode(s, android.util.Base64.NO_WRAP)
    }
}

data class SharingState(val pin: String, val deviceName: String, val until: Long)
data class BrowseLogEntry(val time: Long, val device: String, val action: String, val path: String)

/**
 * Lets one paired PC browse folders you picked on this phone. Off by default and after every restart (memory
 * only). Switches itself off when the time is up, when the screen turns off or the phone locks, and when the
 * PC asks for an unusual amount (more than 200 files or 20 GB, or 300 requests a minute).
 * Read-only: it can list folders and send copies; it can never write, rename, delete or open anything.
 */
class PhoneSharing(private val context: Context, private val folders: () -> List<Uri>) : BrowseSource {
    private val lock = Any()
    private val _state = MutableStateFlow<SharingState?>(null)
    val state: StateFlow<SharingState?> = _state
    private val _log = MutableStateFlow<List<BrowseLogEntry>>(emptyList())
    val log: StateFlow<List<BrowseLogEntry>> = _log
    /** Why it last switched itself off (null when you turned it off). */
    var onStopped: ((String?) -> Unit)? = null
    private var timer: Timer? = null
    private var files = 0
    private var bytes = 0L
    private val recent = ArrayDeque<Long>()
    private var screenReceiver: BroadcastReceiver? = null

    private val keyguard get() = context.getSystemService(KeyguardManager::class.java)

    override fun isOpenTo(peerPin: String): Boolean {
        val s = _state.value ?: return false
        if (s.pin != peerPin) return false
        if (System.currentTimeMillis() >= s.until) { turnOff("Time's up: browsing switched itself off."); return false }
        if (keyguard?.isDeviceLocked == true) { turnOff("Your phone locked, so browsing switched off."); return false }
        return true
    }

    fun turnOn(pin: String, deviceName: String, minutes: Int) {
        val ms = minutes.coerceIn(1, 240) * 60_000L
        synchronized(lock) {
            files = 0; bytes = 0; recent.clear()
            timer?.cancel()
            timer = Timer("clickdrop-browse", true).apply { schedule(ms) { turnOff("Time's up: browsing switched itself off.") } }
            _state.value = SharingState(pin, deviceName, System.currentTimeMillis() + ms)
            addLog(deviceName, "on", "for $minutes min")
            if (screenReceiver == null) {
                val r = object : BroadcastReceiver() {
                    override fun onReceive(c: Context, i: Intent) { turnOff("Your phone's screen turned off, so browsing switched off.") }
                }
                androidx.core.content.ContextCompat.registerReceiver(context, r, IntentFilter(Intent.ACTION_SCREEN_OFF), androidx.core.content.ContextCompat.RECEIVER_NOT_EXPORTED)
                screenReceiver = r
            }
        }
        Notifications.sharing(context, deviceName, System.currentTimeMillis() + ms)
    }

    fun turnOff(why: String? = null) {
        val was: SharingState?
        synchronized(lock) {
            was = _state.value
            _state.value = null
            timer?.cancel(); timer = null
            screenReceiver?.let { runCatching { context.unregisterReceiver(it) } }
            screenReceiver = null
            if (was != null) addLog(was.deviceName, "off", "")
        }
        if (was != null) {
            Notifications.cancelSharing(context)
            onStopped?.invoke(why)
        }
    }

    fun clearLog() { _log.value = emptyList() }

    private fun addLog(device: String, action: String, path: String) {
        _log.value = (_log.value + BrowseLogEntry(System.currentTimeMillis(), device, action, path)).takeLast(500)
    }

    private fun guard(peerPin: String) {
        if (!isOpenTo(peerPin)) throw ClickDropException(Reasons.BROWSE_OFF, Reasons.describe(Reasons.BROWSE_OFF))
    }

    private fun record(action: String, path: String, size: Long) {
        var stop: String? = null
        synchronized(lock) {
            val s = _state.value ?: return
            val now = System.currentTimeMillis()
            recent.addLast(now)
            while (recent.isNotEmpty() && now - recent.first() > 60_000) recent.removeFirst()
            if (action == "get") { files++; bytes += size.coerceAtLeast(0) }
            addLog(s.deviceName, action, path.ifEmpty { "/" })
            if (files > MAX_FILES || bytes > MAX_BYTES) stop = "Browsing switched itself off: ${s.deviceName} asked for more than $MAX_FILES files or 20 GB. If that wasn't you, remove the PC in Settings."
            else if (recent.size > MAX_REQUESTS_PER_MINUTE) stop = "Browsing switched itself off: ${s.deviceName} made an unusual number of requests. If that wasn't you, remove the PC in Settings."
        }
        stop?.let {
            turnOff(it)
            throw ClickDropException(Reasons.BROWSE_OFF, it)
        }
    }

    // ───────────── the shared folders ─────────────

    data class Root(val id: String, val tree: Uri, val docId: String)

    fun roots(): List<Root> {
        val used = HashSet<String>()
        return folders().mapNotNull { tree ->
            runCatching {
                val docId = DocumentsContract.getTreeDocumentId(tree)
                val name = displayName(DocumentsContract.buildDocumentUriUsingTree(tree, docId)) ?: return@runCatching null
                var id = name.filter { it != '/' && it != '\\' && !it.isISOControl() }.trim().ifEmpty { "Folder" }
                if (id == "." || id == "..") id = "Folder"
                val base = id
                var n = 2
                while (!used.add(id.lowercase())) id = "$base (${n++})"
                Root(id, tree, docId)
            }.getOrNull()
        }
    }

    fun displayName(uri: Uri): String? = runCatching {
        context.contentResolver.query(uri, arrayOf(Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c ->
            if (c.moveToFirst() && !c.isNull(0)) c.getString(0) else null
        }
    }.getOrNull()

    private data class Doc(val tree: Uri, val id: String, val name: String, val dir: Boolean, val size: Long, val mtime: Long, val mime: String?)

    private fun children(tree: Uri, docId: String): List<Doc> {
        val cols = arrayOf(Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE, Document.COLUMN_SIZE, Document.COLUMN_LAST_MODIFIED)
        val out = ArrayList<Doc>()
        context.contentResolver.query(DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId), cols, null, null, null)?.use { c ->
            while (c.moveToNext()) {
                val id = c.getString(0) ?: continue
                val name = c.getString(1) ?: continue
                val dir = c.getString(2) == Document.MIME_TYPE_DIR
                out.add(Doc(tree, id, name, dir, if (c.isNull(3)) -1 else c.getLong(3), if (c.isNull(4)) 0 else c.getLong(4), c.getString(2)))
            }
        }
        return out.filter { allowed(it.name, it.dir) }
    }

    /** Walks "rootId/a/b" one name at a time, never by path, so nothing outside a picked folder can be reached. */
    private fun resolve(path: String): Doc {
        val parts = path.split('/').filter { it.isNotEmpty() }
        if (parts.isEmpty()) throw notFound()
        val root = roots().firstOrNull { it.id == parts[0] } ?: throw notFound()
        var current = Doc(root.tree, root.docId, root.id, true, -1, 0, Document.MIME_TYPE_DIR)
        for (p in parts.drop(1)) {
            if (p == "." || p == ".." || !current.dir) throw notFound()
            current = children(current.tree, current.id).firstOrNull { it.name == p } ?: throw notFound()
        }
        return current
    }

    override fun list(peerPin: String, path: String): BrowseListing {
        guard(peerPin)
        record("list", path, 0)
        if (path.trim('/').isEmpty()) return BrowseListing(roots().map { BrowseEntry(it.id, true, -1, 0) }, false)
        val dir = resolve(path)
        if (!dir.dir) throw notFound()
        val all = children(dir.tree, dir.id).sortedWith(compareBy<Doc>({ !it.dir }, { it.name.lowercase() }))
        return BrowseListing(all.take(MAX_ENTRIES).map { BrowseEntry(it.name, it.dir, if (it.dir) -1 else it.size, it.mtime) }, all.size > MAX_ENTRIES)
    }

    override fun open(peerPin: String, path: String): OutgoingFile {
        guard(peerPin)
        val doc = resolve(path)
        if (doc.dir) throw notFound()
        record("get", path, doc.size)
        val uri = DocumentsContract.buildDocumentUriUsingTree(doc.tree, doc.id)
        return OutgoingFile(doc.name, doc.size, doc.mime) {
            context.contentResolver.openInputStream(uri) ?: throw FileNotFoundException("The file is no longer available.")
        }
    }

    private fun notFound() = ClickDropException(Reasons.NOT_FOUND, Reasons.describe(Reasons.NOT_FOUND))

    companion object {
        const val MAX_FILES = 200
        const val MAX_BYTES = 20L shl 30
        const val MAX_REQUESTS_PER_MINUTE = 300
        const val MAX_ENTRIES = 2000
        private val DENIED_NAMES = setOf("android", "data", "obb", ".thumbnails", "lost+found", ".trash", ".clickdrop-incoming")
        private val DENIED_EXT = setOf("kdbx", "kdb", "pfx", "p12", "pem", "key", "ppk", "ovpn", "gpg", "asc", "jks", "keystore", "wallet")

        fun allowed(name: String, dir: Boolean): Boolean {
            if (name.isBlank() || name.startsWith(".")) return false
            if (dir && name.lowercase() in DENIED_NAMES) return false
            return dir || name.substringAfterLast('.', "").lowercase() !in DENIED_EXT
        }
    }
}
