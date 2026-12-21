package com.clickdrop.app

import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import android.provider.Settings
import android.util.Log
import com.clickdrop.core.CancelSignal
import com.clickdrop.core.ClipItem
import com.clickdrop.core.ClipKind
import com.clickdrop.core.ClipRules
import com.clickdrop.core.ClickDropException
import com.clickdrop.core.ClickDropNode
import com.clickdrop.core.FileCategory
import com.clickdrop.core.FileTypes
import com.clickdrop.core.FolderReceiveStorage
import com.clickdrop.core.IncomingRequest
import com.clickdrop.core.NodeHost
import com.clickdrop.core.NodeOptions
import com.clickdrop.core.OutgoingFile
import com.clickdrop.core.PairingDecision
import com.clickdrop.core.PairingInvite
import com.clickdrop.core.PairingRequest
import com.clickdrop.core.Reasons
import com.clickdrop.core.TransferDirection
import com.clickdrop.core.TransferSnapshot
import com.clickdrop.core.TransferState
import com.clickdrop.core.TrustStore
import com.clickdrop.core.TrustedDevice
import com.clickdrop.core.listRemote
import com.clickdrop.core.requestFile
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.File
import java.io.FileNotFoundException
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

sealed interface PairState {
    data object Idle : PairState
    data object Connecting : PairState
    data class Confirm(val code: String, val pcName: String) : PairState
    data object Waiting : PairState
    data class Done(val device: TrustedDevice) : PairState
    data class Failed(val message: String) : PairState
}

data class PendingApproval(val id: Int, val request: IncomingRequest)

enum class Reach { UNKNOWN, CHECKING, REACHABLE, UNREACHABLE }

/** The phone's side of ClickDrop: one engine for the whole app, shared by the UI, the service and the share sheet. */
class Engine(private val context: Context) : NodeHost {
    private val prefs = context.getSharedPreferences("clickdrop", Context.MODE_PRIVATE)
    private val background = Executors.newCachedThreadPool { r -> Thread(r, "clickdrop-app").apply { isDaemon = true } }
    private val answers = ConcurrentHashMap<Int, CompletableFuture<Boolean>>()
    private val nextId = AtomicInteger(1)
    @Volatile private var pairDecision: CompletableFuture<PairingDecision?>? = null

    val inbox = Inbox(context)
    val trust = TrustStore(File(context.filesDir, "devices.json"))
    private val storage = FolderReceiveStorage(inbox.folder)
    val node = ClickDropNode(
        NodeOptions(deviceName = deviceName(), isBlocked = FileTypes::isAndroidInstaller),
        AndroidIdentity.loadOrCreate(), trust, storage, this,
    )

    // ───────────── file browsing ─────────────

    /** The password that switches browsing of this phone on (only an encrypted slow hash is stored). */
    val browsePassword = BrowsePassword(File(context.filesDir, "browse-lock.bin"))

    /** Whether the PC may browse this phone right now (memory only: always off after a restart). */
    val sharing = PhoneSharing(context) { browseFolders() }.also { node.browseSource = it }

    private val _browseFolders = MutableStateFlow(browseFolders())
    val browseFolderList: StateFlow<List<Uri>> = _browseFolders

    private fun browseFolders(): List<Uri> =
        prefs.getStringSet("browseFolders", emptySet())!!.sorted().map(Uri::parse)

    fun addBrowseFolder(tree: Uri) {
        runCatching { context.contentResolver.takePersistableUriPermission(tree, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        prefs.edit().putStringSet("browseFolders", prefs.getStringSet("browseFolders", emptySet())!! + tree.toString()).apply()
        _browseFolders.value = browseFolders()
    }

    fun removeBrowseFolder(tree: Uri) {
        prefs.edit().putStringSet("browseFolders", prefs.getStringSet("browseFolders", emptySet())!! - tree.toString()).apply()
        runCatching { context.contentResolver.releasePersistableUriPermission(tree, android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        _browseFolders.value = browseFolders()
    }

    var browseMinutes: Int
        get() = prefs.getInt("browseMinutes", 15).coerceIn(1, 240)
        set(value) = prefs.edit().putInt("browseMinutes", value.coerceIn(1, 240)).apply()

    /** Lists a folder on the PC (it must have browsing switched on for this phone). */
    fun listPc(path: String, done: (Result<com.clickdrop.core.BrowseListing>) -> Unit) {
        val pc = target() ?: return done(Result.failure(ClickDropException("not-paired", "Pair with your PC first.")))
        background.execute {
            startNow()
            done(runCatching { node.listRemote(pc.pin, path) })
        }
    }

    /** Asks the PC for a copy of one file; it arrives in the Inbox like any transfer. */
    fun downloadFromPc(path: String, done: (Result<String>) -> Unit) {
        val pc = target() ?: return done(Result.failure(ClickDropException("not-paired", "Pair with your PC first.")))
        background.execute { done(runCatching { node.requestFile(pc.pin, path) }) }
    }

    private val _transfers = MutableStateFlow<List<TransferSnapshot>>(emptyList())
    val transfers: StateFlow<List<TransferSnapshot>> = _transfers
    private val _devices = MutableStateFlow(trust.all())
    val devices: StateFlow<List<TrustedDevice>> = _devices
    /** True while ClickDrop is on screen: its own dialog asks, so the notification stays quiet. */
    @Volatile var uiVisible = false

    private val _approval = MutableStateFlow<PendingApproval?>(null)
    val approval: StateFlow<PendingApproval?> = _approval
    private val _pair = MutableStateFlow<PairState>(PairState.Idle)
    val pairState: StateFlow<PairState> = _pair
    private val _reach = MutableStateFlow(Reach.UNKNOWN)
    val reach: StateFlow<Reach> = _reach
    private val _paused = MutableStateFlow(false)
    val paused: StateFlow<Boolean> = _paused
    private val _inbox = MutableStateFlow(inbox.list())
    val inboxItems: StateFlow<List<Inbox.Item>> = _inbox
    private val _error = MutableStateFlow<String?>(null)
    val startError: StateFlow<String?> = _error

    val history = TransferHistory(File(context.filesDir, "history.json"))
    private val _history = MutableStateFlow(history.all())
    /** Finished transfers kept across restarts, newest first. */
    val historyItems: StateFlow<List<TransferSnapshot>> = _history

    var keepHistory: Boolean
        get() = prefs.getBoolean("keepHistory", true)
        set(value) {
            prefs.edit().putBoolean("keepHistory", value).apply()
            if (!value) clearHistory()
        }

    fun clearHistory() {
        background.execute { history.clear(); _history.value = history.all() }
    }

    /** Runs "Check connection" off the main thread; [done] runs on a background thread. */
    fun checkConnection(pin: String, done: (com.clickdrop.core.ConnectionReport) -> Unit) = background.execute {
        startNow()
        val peer = trust.find(pin) ?: return@execute
        val report = com.clickdrop.core.ConnectionCheck.run(node, peer)
        if (pin == target()?.pin) _reach.value = if (report.reachable) Reach.REACHABLE else Reach.UNREACHABLE
        done(report)
    }

    /** Called on the node's threads for every transfer change. */
    val transferListeners = mutableListOf<(TransferSnapshot) -> Unit>()

    init {
        storage.cleanUpAbandoned()
        node.addTransferListener { s ->
            _transfers.value = node.transfers()
            if (s.state == TransferState.TRANSFERRING || s.state == TransferState.DONE) _reach.value = Reach.REACHABLE
            if (s.direction == TransferDirection.INCOMING && s.isFinished) onReceived(s)
            if (s.isFinished && keepHistory) { history.add(s); _history.value = history.all() }
            synchronized(transferListeners) { transferListeners.toList() }.forEach { runCatching { it(s) } }
        }
        trust.addListener { _devices.value = trust.all() }
        node.addClipListener { onClip(it) }
    }

    // ───────────── settings ─────────────

    fun deviceName(): String = prefs.getString("name", null)
        ?: Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME)?.takeIf { it.isNotBlank() }
        ?: Build.MODEL

    fun rename(name: String) {
        val clean = name.trim().take(40)
        if (clean.isEmpty()) return
        prefs.edit().putString("name", clean).apply()
        node.options.deviceName = clean
    }

    var autoSaveMedia: Boolean
        get() = prefs.getBoolean("autoSaveMedia", false)
        set(value) = prefs.edit().putBoolean("autoSaveMedia", value).apply()

    var askedForNotifications: Boolean
        get() = prefs.getBoolean("askedNotifications", false)
        set(value) = prefs.edit().putBoolean("askedNotifications", value).apply()

    // ───────────── running ─────────────

    /**
     * Starts listening for the paired PC. Safe to call often. Network work never runs on the main thread
     * (Android forbids it, and closing an encrypted connection sends a last message).
     */
    fun ensureRunning() = background.execute { startNow() }

    @Synchronized
    private fun startNow() {
        if (_paused.value || node.isRunning) return
        try {
            node.start()
            _error.value = null
        } catch (e: Exception) {
            Log.w(TAG, "Couldn't listen", e)
            _error.value = "Another app is using ClickDrop's network port. Restart the phone if this stays."
        }
    }

    fun pause() {
        _paused.value = true
        cancelPairing()
        _reach.value = Reach.UNKNOWN
        background.execute { node.pause() }
    }

    fun resume() {
        _paused.value = false
        background.execute {
            startNow()
            announce()
        }
    }

    /** The PC that Share → ClickDrop sends to: the one chosen last, else the one seen most recently. */
    fun target(): TrustedDevice? {
        val all = trust.all()
        val chosen = prefs.getString("target", null)
        return all.firstOrNull { it.pin == chosen } ?: all.maxByOrNull { it.lastSeen ?: it.pairedAt }
    }

    fun setTarget(pin: String) {
        prefs.edit().putString("target", pin).apply()
        checkReachable()
    }

    fun forget(pin: String) {
        val running = node.transfers().filter { it.peerPin == pin && !it.isFinished }
        background.execute { running.forEach { node.cancel(it.id) } }
        trust.remove(pin)
        if (sharing.state.value?.pin == pin) sharing.turnOff()
        if (prefs.getString("target", null) == pin) prefs.edit().remove("target").apply()
        _reach.value = Reach.UNKNOWN
    }

    fun setAutoReceive(pin: String, on: Boolean) = trust.update(pin) { it.copy(autoReceive = on) }

    /** Tells paired PCs where this phone is now (after a restart or a network change). */
    fun announce() {
        if (_paused.value) return
        background.execute {
            for (d in trust.all()) {
                val ok = runCatching { node.ping(d.pin) }.getOrDefault(false)
                if (d.pin == target()?.pin) _reach.value = if (ok) Reach.REACHABLE else Reach.UNREACHABLE
            }
        }
    }

    fun checkReachable() {
        val t = target() ?: return
        if (_paused.value) return
        if (_reach.value != Reach.REACHABLE) _reach.value = Reach.CHECKING
        background.execute {
            _reach.value = if (runCatching { node.ping(t.pin) }.getOrDefault(false)) Reach.REACHABLE else Reach.UNREACHABLE
        }
    }

    // ───────────── sending ─────────────

    /**
     * Sends files picked or shared on the phone. Only content:// links are accepted: a file:// path could point
     * into ClickDrop's own private storage, and another app must not be able to make ClickDrop send that.
     */
    fun send(uris: List<Uri>, pin: String?): String {
        val peer = pin?.let { trust.find(it) } ?: target() ?: throw ClickDropException("not-paired", "Pair with your PC first.")
        val ownAuthority = context.packageName + ".files"
        val files = uris.distinct().filter { it.scheme == "content" && it.authority != ownAuthority }.map { describe(it) }
        if (files.isEmpty()) throw ClickDropException("nothing", "Nothing ClickDrop can send was shared.")
        ensureRunning()
        return node.startSend(peer.pin, files)
    }

    /**
     * Sends a folder picked with the system folder picker, keeping its subfolders. Hidden items are left out.
     * Runs the listing off the main thread; [done] gets a short message for a toast.
     */
    fun sendFolder(tree: Uri, pin: String? = null, done: (String) -> Unit) {
        val peer = pin?.let { trust.find(it) } ?: target() ?: return done("Pair with your PC first.")
        background.execute {
            try {
                val files = listFolder(tree)
                if (files.isEmpty()) return@execute done("That folder is empty.")
                startNow()
                node.startSend(peer.pin, files)
                done("Sending ${Format.files(files.size)} to ${peer.name}")
            } catch (e: Exception) {
                Log.w(TAG, "Folder send failed", e)
                done(e.message ?: "Couldn't read that folder.")
            }
        }
    }

    private fun listFolder(tree: Uri, maxFiles: Int = 5000): List<OutgoingFile> {
        val resolver = context.contentResolver
        val rootId = android.provider.DocumentsContract.getTreeDocumentId(tree)
        val cols = arrayOf(
            android.provider.DocumentsContract.Document.COLUMN_DOCUMENT_ID,
            android.provider.DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            android.provider.DocumentsContract.Document.COLUMN_MIME_TYPE,
            android.provider.DocumentsContract.Document.COLUMN_SIZE,
        )
        var rootName = "Folder"
        resolver.query(android.provider.DocumentsContract.buildDocumentUriUsingTree(tree, rootId), cols, null, null, null)?.use { c ->
            if (c.moveToFirst() && !c.isNull(1)) rootName = c.getString(1)
        }
        val out = ArrayList<OutgoingFile>()
        val pending = ArrayDeque(listOf(rootId to rootName))
        while (pending.isNotEmpty()) {
            val (docId, rel) = pending.removeFirst()
            val children = android.provider.DocumentsContract.buildChildDocumentsUriUsingTree(tree, docId)
            resolver.query(children, cols, null, null, null)?.use { c ->
                while (c.moveToNext()) {
                    val id = c.getString(0) ?: continue
                    val name = c.getString(1)?.takeIf { it.isNotBlank() && !it.startsWith(".") } ?: continue
                    if (c.getString(2) == android.provider.DocumentsContract.Document.MIME_TYPE_DIR) {
                        pending.add(id to "$rel/$name")
                    } else {
                        val uri = android.provider.DocumentsContract.buildDocumentUriUsingTree(tree, id)
                        val size = if (c.isNull(3)) -1L else c.getLong(3)
                        out.add(OutgoingFile(name, size, c.getString(2), rel) {
                            resolver.openInputStream(uri) ?: throw FileNotFoundException("The file is no longer available.")
                        })
                        if (out.size > maxFiles) throw IllegalStateException("This folder has more than $maxFiles files. Send a smaller folder.")
                    }
                }
            }
        }
        return out
    }

    private fun describe(uri: Uri): OutgoingFile {
        val resolver = context.contentResolver
        var name: String? = null
        var size = -1L
        runCatching {
            resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) {
                    val n = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    val s = c.getColumnIndex(OpenableColumns.SIZE)
                    if (n >= 0 && !c.isNull(n)) name = c.getString(n)
                    if (s >= 0 && !c.isNull(s)) size = c.getLong(s)
                }
            }
        }
        val fileName = name?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment?.substringAfterLast('/') ?: "file"
        return OutgoingFile(fileName, size, resolver.getType(uri)) {
            resolver.openInputStream(uri) ?: throw FileNotFoundException("The file is no longer available.")
        }
    }

    fun cancel(id: String) = background.execute { node.cancel(id) }

    fun retry(id: String) = background.execute {
        startNow()
        node.retry(id)?.let { node.forget(id) }
        _transfers.value = node.transfers()
    }

    fun clearFinished() {
        node.transfers().filter { it.isFinished }.forEach { node.forget(it.id) }
        _transfers.value = node.transfers()
    }

    // ───────────── receiving ─────────────

    private fun onReceived(s: TransferSnapshot) {
        if (autoSaveMedia) {
            for (f in s.files) {
                val path = f.savedPath ?: continue
                val item = inbox.describe(File(path))
                if (!item.flagged && (item.category == FileCategory.IMAGE || item.category == FileCategory.VIDEO)) {
                    runCatching { inbox.save(item) }.onFailure { Log.w(TAG, "Auto-save failed", it) }
                }
            }
        }
        refreshInbox()
    }

    fun refreshInbox() {
        _inbox.value = inbox.list()
    }

    override fun approveIncoming(request: IncomingRequest, cancel: CancelSignal): Boolean {
        val id = nextId.getAndIncrement()
        val answer = CompletableFuture<Boolean>()
        answers[id] = answer
        cancel.onCancel { answer.complete(false) }
        _approval.value = PendingApproval(id, request)
        Notifications.showApproval(context, id, request, quiet = uiVisible)
        return try {
            answer.get(node.options.approvalTimeoutMs + 5_000, TimeUnit.MILLISECONDS)
        } catch (_: Exception) {
            false
        } finally {
            answers.remove(id)
            if (_approval.value?.id == id) _approval.value = null
            Notifications.cancelApproval(context, id)
        }
    }

    fun answer(id: Int, accept: Boolean) {
        answers[id]?.complete(accept)
    }

    // ───────────── copy here, paste there ─────────────

    private val _clip = MutableStateFlow<ClipItem?>(null)
    /** The latest item the PC shared. Older ones are never offered once a newer one arrives. */
    val clip: StateFlow<ClipItem?> = _clip
    private val _clipHistory = MutableStateFlow<List<ClipItem>>(emptyList())
    /** Text and links only, kept in memory while ClickDrop runs, and only when history is on. */
    val clipHistory: StateFlow<List<ClipItem>> = _clipHistory

    var clipMinutes: Int
        get() = prefs.getInt("clipMinutes", 2).coerceIn(1, 10)
        set(value) = prefs.edit().putInt("clipMinutes", value.coerceIn(1, 10)).apply()

    var keepClipHistory: Boolean
        get() = prefs.getBoolean("clipHistory", false)
        set(value) {
            prefs.edit().putBoolean("clipHistory", value).apply()
            if (!value) _clipHistory.value = emptyList()
        }

    fun isExpired(item: ClipItem) = System.currentTimeMillis() - item.receivedAt > clipMinutes * 60_000L

    /** Put what the PC shares straight on this phone's clipboard (on by default). */
    var autoCopy: Boolean
        get() = prefs.getBoolean("clipAutoCopy", true)
        set(value) = prefs.edit().putBoolean("clipAutoCopy", value).apply()

    private fun onClip(item: ClipItem) {
        _clip.value = item
        if (keepClipHistory && item.kind != ClipKind.IMAGE) _clipHistory.value = (listOf(item) + _clipHistory.value).take(20)
        if (autoCopy) {
            // Writing the clipboard is allowed in the background; reading it isn't.
            android.os.Handler(android.os.Looper.getMainLooper()).post {
                val copied = runCatching { PhoneClipboard.write(context, item) }.isSuccess
                // Plain text arrives quietly; links still ask whether to open them.
                Notifications.clip(context, item, clipMinutes, quiet = uiVisible || (copied && item.kind != ClipKind.LINK), copied = copied)
            }
        } else {
            Notifications.clip(context, item, clipMinutes, quiet = uiVisible)
        }
    }

    /** Copies the latest item from the PC. False when it has expired or there's nothing. */
    fun copyLatest(): Boolean {
        val item = _clip.value ?: return false
        if (isExpired(item)) return false
        copy(item)
        return true
    }

    fun copy(item: ClipItem) {
        PhoneClipboard.write(context, item)
        Notifications.cancelClip(context)
    }

    fun clearClips() {
        _clip.value = null
        _clipHistory.value = emptyList()
        Notifications.cancelClip(context)
        java.io.File(context.cacheDir, "clip").listFiles()?.forEach { it.delete() }
    }

    fun setClipboardAllowed(pin: String, on: Boolean) = trust.update(pin) { it.copy(clipboard = on) }

    /**
     * Shares what was read from the phone's clipboard (or shared as text) with the PC, on its own connection.
     * [done] gets a short message for a toast; it runs on a background thread.
     */
    fun shareClip(clip: PhoneClip, pin: String? = null, done: (ok: Boolean, message: String) -> Unit) {
        val peer = pin?.let { trust.find(it) } ?: target()
        when {
            peer == null -> return done(false, "Pair ClickDrop with your PC first.")
            clip is PhoneClip.Sensitive -> return done(false, "That was copied from a private field, so ClickDrop didn't send it.")
            clip is PhoneClip.Empty -> return done(false, "Nothing is copied on this phone.")
            clip is PhoneClip.TooLarge -> return done(false, "That's too large to share as a copy. Send it as a file instead.")
            clip is PhoneClip.Unsupported -> return done(false, "ClickDrop can share copied text, links and photos.")
            !peer.clipboard -> return done(false, "Sharing copied items with ${peer.name} is off in Settings.")
        }
        background.execute {
            startNow()
            try {
                val what = when (clip) {
                    is PhoneClip.Text -> {
                        val kind = ClipRules.kindOfText(clip.text)
                        node.sendClip(peer!!.pin, kind, clip.text, null)
                        if (kind == ClipKind.LINK) "Link" else "Text"
                    }
                    is PhoneClip.Image -> { node.sendClip(peer!!.pin, ClipKind.IMAGE, null, clip.bytes); "Image" }
                    else -> return@execute
                }
                _reach.value = Reach.REACHABLE
                done(true, "$what sent to ${peer.name}. Paste on the PC with Ctrl+V.")
            } catch (e: ClickDropException) {
                if (e.code == "unreachable") _reach.value = Reach.UNREACHABLE
                done(false, e.message ?: Reasons.describe(e.code))
            } catch (e: Exception) {
                Log.w(TAG, "Clip failed", e)
                done(false, e.message ?: "Couldn't share that.")
            }
        }
    }

    // ───────────── pairing (the phone scans the PC's code) ─────────────

    /** The phone never shows a code, so nobody can pair by scanning it. */
    override fun confirmPairing(request: PairingRequest, cancel: CancelSignal): PairingDecision? = null

    fun startPairing(scanned: String?) {
        val invite = PairingInvite.parse(scanned)
        if (invite == null) {
            _pair.value = PairState.Failed("That isn't a ClickDrop pairing code. On your PC, open ClickDrop → Pair a phone.")
            return
        }
        _paused.value = false
        _pair.value = PairState.Connecting
        background.execute {
            startNow()
            try {
                val device = node.pair(invite) { code, pcName, cancel ->
                    val decision = CompletableFuture<PairingDecision?>()
                    pairDecision = decision
                    cancel.onCancel { decision.complete(null) }
                    _pair.value = PairState.Confirm(code, pcName)
                    try { decision.get(3, TimeUnit.MINUTES) } catch (_: Exception) { null }
                }
                prefs.edit().putString("target", device.pin).apply()
                _reach.value = Reach.REACHABLE
                _pair.value = PairState.Done(device)
            } catch (e: ClickDropException) {
                _pair.value = PairState.Failed(e.message ?: Reasons.describe(e.code))
            } catch (e: Exception) {
                Log.w(TAG, "Pairing failed", e)
                _pair.value = PairState.Failed(Reasons.describe("unreachable"))
            } finally {
                pairDecision = null
            }
        }
    }

    fun confirmCode(match: Boolean, autoReceive: Boolean) {
        val d = pairDecision ?: return
        if (match) _pair.value = PairState.Waiting
        d.complete(if (match) PairingDecision(autoReceive) else null)
    }

    fun cancelPairing() {
        pairDecision?.complete(null)
        _pair.value = PairState.Idle
    }

    companion object {
        const val TAG = "ClickDrop"
    }
}
