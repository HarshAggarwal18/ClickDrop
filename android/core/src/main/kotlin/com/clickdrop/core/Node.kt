package com.clickdrop.core

import java.io.EOFException
import java.io.File
import java.io.IOException
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.util.ArrayDeque
import java.util.concurrent.Callable
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.ExecutorCompletionService
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.Semaphore
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import javax.net.ssl.SSLException

class NodeOptions(
    var deviceName: String,
    var kind: String = ProtocolInfo.KIND_ANDROID,
    /** TCP port for connections and UDP port for discovery. 0 picks a free TCP port (tests). */
    var port: Int = ProtocolInfo.DEFAULT_PORT,
    var enableDiscovery: Boolean = true,
    var maxFilesPerTransfer: Int = 5000,
    var maxTransferBytes: Long = 1L shl 40,
    var keepFreeBytes: Long = 512L * 1024 * 1024,
    var burstLimitPerMinute: Int = 12,
    /** Names this device never accepts (the phone refuses app installers). */
    var isBlocked: (String) -> Boolean = { false },
    var connectTimeoutMs: Int = 3000,
    var idleTimeoutMs: Int = 60_000,
    var approvalTimeoutMs: Long = 120_000,
)

data class PairingRequest(val peerName: String, val peerKind: String, val code: String, val peerPin: String)
data class PairingDecision(val autoReceive: Boolean)
data class IncomingRequest(val from: TrustedDevice, val files: List<OfferedFile>, val totalBytes: Long, val burst: Boolean)

/** Lets a waiting prompt know it is no longer needed. */
class CancelSignal {
    @Volatile var isCancelled = false
        private set
    private val listeners = CopyOnWriteArrayList<() -> Unit>()
    fun onCancel(l: () -> Unit) { listeners.add(l); if (isCancelled) l() }
    fun cancel() { if (!isCancelled) { isCancelled = true; listeners.forEach { runCatching { it() } } } }
}

/** Everything that needs a person. Both calls block until answered (or [CancelSignal] fires). */
interface NodeHost {
    fun confirmPairing(request: PairingRequest, cancel: CancelSignal): PairingDecision?
    fun approveIncoming(request: IncomingRequest, cancel: CancelSignal): Boolean
}

/**
 * One ClickDrop device: listens for paired devices, pairs, sends and receives files.
 * Blocking I/O on background threads; nothing here touches the UI.
 */
class ClickDropNode(
    val options: NodeOptions,
    val identity: DeviceIdentity,
    val trust: TrustStore,
    private val storage: ReceiveStorage,
    private val host: NodeHost,
) {
    private val pool: ExecutorService = Executors.newCachedThreadPool { r -> Thread(r, "clickdrop").apply { isDaemon = true } }
    private val jobs = ConcurrentHashMap<String, TransferJob>()
    private val offerTimes = ConcurrentHashMap<String, ArrayDeque<Long>>()
    private val slots = Semaphore(16)
    internal val requestedFiles = ConcurrentHashMap<String, Long>()
    /** Null (the default) means nothing on this device can be browsed. */
    @Volatile var browseSource: BrowseSource? = null
    private val inviteLock = Any()
    private val transferListeners = CopyOnWriteArrayList<(TransferSnapshot) -> Unit>()
    private var server: ServerSocket? = null
    private var discovery: Discovery? = null
    private var invite: PairingInvite? = null
    private var inviteExpires = 0L
    private var inviteUsed = false

    @Volatile var port: Int = 0
        private set
    @Volatile var isPaused = false
        private set
    val isRunning get() = server != null

    var onPaired: ((TrustedDevice) -> Unit)? = null

    fun addTransferListener(l: (TransferSnapshot) -> Unit) { transferListeners.add(l) }
    fun removeTransferListener(l: (TransferSnapshot) -> Unit) { transferListeners.remove(l) }

    fun transfers(): List<TransferSnapshot> = jobs.values.map { it.snapshot() }.sortedByDescending { it.started }

    // ───────────── lifecycle ─────────────

    @Synchronized
    fun start() {
        if (server != null) return
        val s = ServerSocket()
        s.reuseAddress = true
        s.bind(InetSocketAddress(options.port), 64)
        server = s
        port = s.localPort
        isPaused = false
        if (options.enableDiscovery) {
            discovery = Discovery(if (options.port == 0) ProtocolInfo.DEFAULT_PORT else options.port, identity.shortId, { port }) {
                trust.findByShortId(it) != null
            }.also { it.start() }
        }
        Thread({ acceptLoop(s) }, "clickdrop-accept").apply { isDaemon = true }.start()
    }

    @Synchronized
    fun stop() {
        try { server?.close() } catch (_: Exception) { }
        server = null
        discovery?.close()
        discovery = null
    }

    /** Emergency stop: closes every connection and refuses new ones until [resume]. */
    fun pause() {
        isPaused = true
        cancelInvite()
        stop()
        jobs.values.forEach { it.cancel() }
    }

    fun resume() {
        isPaused = false
        start()
    }

    fun shutdown() {
        pause()
        pool.shutdownNow()
    }

    // ───────────── pairing: this device shows the code ─────────────

    fun createInvite(validForMs: Long, hosts: List<String>? = null): PairingInvite {
        val h = hosts ?: LocalNetwork.localIPv4().map { it.hostAddress!! }
        val inv = PairingInvite(h, port, identity.pin, PairingCode.newToken(), options.deviceName)
        synchronized(inviteLock) {
            invite = inv
            inviteExpires = System.currentTimeMillis() + validForMs
            inviteUsed = false
        }
        return inv
    }

    fun cancelInvite() = synchronized(inviteLock) { invite = null }

    private fun tryConsumeInvite(token: String?): Boolean = synchronized(inviteLock) {
        val inv = invite ?: return false
        if (inviteUsed || System.currentTimeMillis() > inviteExpires || !PairingCode.tokenEquals(inv.token, token)) return false
        inviteUsed = true
        true
    }

    // ───────────── pairing: this device scanned the code ─────────────

    /**
     * Pairs with the device that showed [invite]. [confirm] gets the six digits and the other device's name;
     * it returns null when the user says they don't match. Blocks; call from a background thread.
     */
    fun pair(invite: PairingInvite, confirm: (code: String, peerName: String, cancel: CancelSignal) -> PairingDecision?): TrustedDevice {
        val endpoints = invite.hosts.mapNotNull { h -> LocalNetwork.parseLocal(h)?.let { InetSocketAddress(it, invite.port) } }
        if (endpoints.isEmpty()) throw ClickDropException("unreachable", "The code has no local address.")
        val channel = connectFirst(endpoints, invite.pin) ?: throw ClickDropException("unreachable", Reasons.describe("unreachable"))
        val cancel = CancelSignal()
        channel.use { ch ->
            val f = ch.frames
            f.writeMessage(hello(ProtocolInfo.PURPOSE_PAIR, invite.token))
            val reply = try {
                f.expect(MessageType.HELLO)
            } catch (e: RemoteErrorException) {
                throw ClickDropException(e.code, Reasons.describe(e.code))
            }
            val peerName = cleanName(reply.name, invite.name)
            val code = PairingCode.compute(ch.peerPin, identity.pin, invite.token)
            ch.readTimeoutMs = 0
            // If the PC gives up while we wait for the user, tell the prompt.
            val decision = confirm(code, peerName, cancel)
            if (decision == null) {
                runCatching { f.writeMessage(Message.of(MessageType.PAIR_NO)) }
                throw ClickDropException(Reasons.DECLINED, "Pairing canceled.")
            }
            val final = try {
                f.writeMessage(Message.of(MessageType.PAIR_CONFIRM))
                ch.readTimeoutMs = 180_000
                f.readMessage()
            } catch (e: java.io.IOException) {
                // The other side refused and hung up before we read its answer.
                throw ClickDropException(Reasons.DECLINED, "The PC didn't confirm the code.")
            }
            if (final.t != MessageType.PAIR_OK) throw ClickDropException(Reasons.DECLINED, "The PC didn't confirm the code.")
            val device = TrustedDevice(
                pin = ch.peerPin,
                name = peerName,
                kind = cleanKind(reply.kind),
                port = reply.port?.takeIf { it in 1..65535 } ?: invite.port,
                addresses = listOf(ch.remote.address.hostAddress!!),
                autoReceive = decision.autoReceive,
                lastSeen = System.currentTimeMillis(),
            )
            trust.upsert(device)
            onPaired?.invoke(device)
            return device
        }
    }

    // ───────────── sending ─────────────

    /** Starts sending in the background; returns the transfer id. */
    fun startSend(peerPin: String, files: List<OutgoingFile>): String = startSend(peerPin, files, null)

    internal fun startSend(peerPin: String, files: List<OutgoingFile>, requestId: String?): String {
        val peer = trust.find(peerPin) ?: throw ClickDropException("not-paired", Reasons.describe("not-paired"))
        if (requestId != null && jobs.containsKey(requestId)) throw ClickDropException(Reasons.PROTOCOL, Reasons.describe(Reasons.PROTOCOL))
        val job = TransferJob(requestId ?: TransferJob.newId(), TransferDirection.OUTGOING, peer.pin, peer.name, files.map { it.name to it.size }, files)
        jobs[job.id] = job
        publish(job)
        pool.execute { runSend(job, peer, files) }
        return job.id
    }

    /** Sends and waits for the result (tests and simple callers). */
    fun send(peerPin: String, files: List<OutgoingFile>): TransferSnapshot {
        val id = startSend(peerPin, files)
        while (true) {
            val s = jobs[id]!!.snapshot()
            if (s.isFinished) return s
            Thread.sleep(20)
        }
    }

    fun retry(transferId: String): String? {
        val job = jobs[transferId] ?: return null
        val sources = job.sources ?: return null
        return startSend(job.peerPin, sources)
    }

    fun cancel(transferId: String) { jobs[transferId]?.cancel() }

    fun forget(transferId: String) {
        if (jobs[transferId]?.snapshot()?.isFinished == true) jobs.remove(transferId)
    }

    /** Checks whether a paired device answers right now (also tells it where we are). */
    fun ping(peerPin: String): Boolean {
        val peer = trust.find(peerPin) ?: return false
        if (isPaused) return false
        return try {
            connectToPeer(peer)?.use { ch ->
                ch.readTimeoutMs = 5000
                ch.frames.writeMessage(hello(ProtocolInfo.PURPOSE_PING))
                ch.frames.expect(MessageType.HELLO)
                trust.recordAddress(peer.pin, ch.remote.address.hostAddress!!, ch.remote.port)
                true
            } ?: false
        } catch (e: Exception) {
            false
        }
    }

    private fun runSend(job: TransferJob, peer: TrustedDevice, files: List<OutgoingFile>) {
        var channel: SecureChannel? = null
        try {
            if (isPaused) throw ClickDropException("paused", Reasons.describe("paused"))
            channel = connectToPeer(peer) ?: throw ClickDropException("unreachable", Reasons.describe("unreachable"))
            job.attach(channel)
            if (job.isCanceled) throw IOException("canceled")
            trust.recordAddress(peer.pin, channel.remote.address.hostAddress!!, channel.remote.port)
            val f = channel.frames
            channel.readTimeoutMs = 15_000
            f.writeMessage(hello(ProtocolInfo.PURPOSE_SEND))
            f.expect(MessageType.HELLO)

            f.writeMessage(Message(t = MessageType.OFFER, tid = job.id, files = files.map { OfferedFile(it.name, it.size, it.mime, it.folder) }))
            job.setState(TransferState.WAITING_FOR_APPROVAL)
            publish(job)
            channel.readTimeoutMs = (options.approvalTimeoutMs + 30_000).toInt()
            val answer = f.expect(MessageType.ANSWER)
            if (answer.declined == true) {
                val reason = answer.reason ?: Reasons.DECLINED
                job.setFiles { _, s -> s.copy(state = FileState.SKIPPED, reason = reason) }
                job.setState(TransferState.DECLINED, Reasons.describe(reason))
                return
            }
            val answers = answer.answers ?: emptyList()
            if (answers.size != files.size) throw ProtocolException("Answer doesn't match the offer")

            channel.readTimeoutMs = options.idleTimeoutMs
            job.setState(TransferState.TRANSFERRING)
            publish(job)
            val buffer = ByteArray(FrameStream.HEADER_SIZE + ProtocolInfo.SEND_CHUNK)
            var lastPublish = 0L

            for (i in files.indices) {
                if (!answers[i].ok) {
                    val reason = answers[i].reason ?: Reasons.DECLINED
                    job.setFile(i) { it.copy(state = FileState.SKIPPED, reason = Reasons.describe(reason)) }
                    continue
                }
                job.setFile(i) { it.copy(state = FileState.TRANSFERRING) }
                publish(job)
                f.writeMessage(Message(t = MessageType.FILE, i = i))
                val digest = MessageDigest.getInstance("SHA-256")
                var sent = 0L
                files[i].open().use { source ->
                    while (true) {
                        val read = source.read(buffer, FrameStream.HEADER_SIZE, ProtocolInfo.SEND_CHUNK)
                        if (read < 0) break
                        if (read == 0) continue
                        digest.update(buffer, FrameStream.HEADER_SIZE, read)
                        f.writeDataFrame(buffer, read)
                        sent += read
                        job.addBytes(i, read.toLong())
                        val now = System.currentTimeMillis()
                        if (now - lastPublish > 150) { lastPublish = now; publish(job) }
                    }
                }
                f.writeEndOfFile()
                val sha = hex(digest.digest())
                f.writeMessage(Message(t = MessageType.FILE_END, i = i, size = sent, sha256 = sha))
                val result = f.expect(MessageType.FILE_RESULT)
                if (result.i != i) throw ProtocolException("Result for the wrong file")
                if (result.ok == true) {
                    job.setFile(i) { it.copy(state = FileState.DONE, sha256 = sha, held = result.held == true, savedPath = result.saved, size = sent) }
                } else {
                    job.setFile(i) { it.copy(state = FileState.FAILED, reason = Reasons.describe(result.reason ?: Reasons.WRITE_FAILED), sha256 = sha) }
                }
                publish(job)
            }
            f.writeMessage(Message.of(MessageType.DONE))
            try {
                channel.readTimeoutMs = 10_000
                f.expect(MessageType.BYE)
            } catch (_: Exception) {
                // Every file already has its own result.
            }
            finishFromFiles(job)
        } catch (e: Exception) {
            fail(job, e)
        } finally {
            channel?.close()
            publish(job)
        }
    }

    // ───────────── receiving ─────────────

    private fun acceptLoop(s: ServerSocket) {
        while (!s.isClosed) {
            val client = try { s.accept() } catch (e: Exception) { if (s.isClosed) return else continue }
            val remote = client.inetAddress
            if (remote == null || !LocalNetwork.isLocal(remote) || isPaused || !slots.tryAcquire()) {
                runCatching { client.close() }
                continue
            }
            try {
                pool.execute {
                    try { handleConnection(client) } catch (_: Exception) { } finally {
                        runCatching { client.close() }
                        slots.release()
                    }
                }
            } catch (e: Exception) {
                runCatching { client.close() }
                slots.release()
            }
        }
    }

    private fun handleConnection(client: Socket) {
        SecureChannel.accept(client, identity).use { ch ->
            val f = ch.frames
            ch.readTimeoutMs = 10_000
            val hello = f.readMessage()
            if (hello.t != MessageType.HELLO) { trySend(f, Message.fail(Reasons.PROTOCOL)); return }
            if (hello.v != ProtocolInfo.VERSION) { trySend(f, Message.fail(Reasons.VERSION)); return }
            if (hello.purpose == ProtocolInfo.PURPOSE_PAIR) { handlePairing(ch, hello); return }
            val peer = trust.find(ch.peerPin)
            if (peer == null) { trySend(f, Message.fail(Reasons.UNKNOWN_DEVICE)); return }
            trust.recordAddress(peer.pin, ch.remote.address.hostAddress!!, hello.port ?: 0)
            // A copied item is refused before the sender writes anything, so the refusal isn't lost to a reset.
            if (hello.purpose == ProtocolInfo.PURPOSE_CLIP) {
                val refusal = when {
                    !peer.clipboard -> Reasons.CLIPBOARD_OFF
                    isClipBurst(peer.pin) -> Reasons.TOO_MANY
                    else -> null
                }
                if (refusal != null) { trySend(f, Message.fail(refusal)); return }
            }
            if (hello.purpose == ProtocolInfo.PURPOSE_BROWSE && browseSource?.isOpenTo(peer.pin) != true) {
                trySend(f, Message.fail(Reasons.BROWSE_OFF)); return
            }
            f.writeMessage(hello(null))
            if (hello.purpose == ProtocolInfo.PURPOSE_SEND) receiveTransfer(ch, trust.find(peer.pin) ?: peer)
            else if (hello.purpose == ProtocolInfo.PURPOSE_CLIP) receiveClip(ch, trust.find(peer.pin) ?: peer)
            else if (hello.purpose == ProtocolInfo.PURPOSE_BROWSE) serveBrowse(ch, peer)
        }
    }

    private fun handlePairing(ch: SecureChannel, hello: Message) {
        val f = ch.frames
        if (!tryConsumeInvite(hello.token)) { trySend(f, Message.fail(Reasons.BAD_TOKEN)); return }
        f.writeMessage(hello(null))
        val peerName = cleanName(hello.name, "Device")
        val code = PairingCode.compute(identity.pin, ch.peerPin, hello.token!!)
        val cancel = CancelSignal()
        ch.readTimeoutMs = 180_000
        val local = CompletableFuture.supplyAsync({ host.confirmPairing(PairingRequest(peerName, cleanKind(hello.kind), code, ch.peerPin), cancel) }, pool)
        val remote = CompletableFuture.supplyAsync({ f.readMessage() }, pool)
        try {
            CompletableFuture.anyOf(local, remote).get(180, TimeUnit.SECONDS)
            if (remote.isDone && (remote.isCompletedExceptionally || remote.get().t != MessageType.PAIR_CONFIRM)) {
                cancel.cancel()
                return
            }
            val decision = local.get(180, TimeUnit.SECONDS)
            if (decision == null) { trySend(f, Message.of(MessageType.PAIR_NO)); return }
            val confirm = remote.get(180, TimeUnit.SECONDS)
            if (confirm.t != MessageType.PAIR_CONFIRM) return
            val device = TrustedDevice(
                pin = ch.peerPin, name = peerName, kind = cleanKind(hello.kind),
                port = hello.port?.takeIf { it in 1..65535 } ?: ProtocolInfo.DEFAULT_PORT,
                addresses = listOf(ch.remote.address.hostAddress!!), autoReceive = decision.autoReceive,
                lastSeen = System.currentTimeMillis(),
            )
            trust.upsert(device)
            f.writeMessage(Message.of(MessageType.PAIR_OK))
            cancelInvite()
            onPaired?.invoke(device)
        } catch (e: Exception) {
            cancel.cancel()
        }
    }

    private fun receiveTransfer(ch: SecureChannel, peer: TrustedDevice) {
        val f = ch.frames
        ch.readTimeoutMs = 30_000
        val offer = f.readMessage()
        val offered = offer.files
        if (offer.t != MessageType.OFFER || offered.isNullOrEmpty()) { trySend(f, Message.fail(Reasons.PROTOCOL)); return }
        if (offered.size > options.maxFilesPerTransfer) {
            f.writeMessage(Message(t = MessageType.ANSWER, declined = true, reason = Reasons.TOO_MANY))
            return
        }
        val tid = offer.tid?.takeIf { it.isNotEmpty() && it.length <= 64 } ?: TransferJob.newId()
        val safeNames = offered.map { FileNames.sanitize(it.name) }
        // Each sent folder lands under a name of its own: a second "Trip" becomes "Trip (1)", never merged.
        val roots = HashMap<String, String>()
        val safeDirs = offered.map { o ->
            FileNames.safeFolder(o.dir)?.let { dir ->
                val top = dir.substringBefore('/')
                val unique = roots.getOrPut(top.lowercase()) { storage.uniqueFolderName(top) }
                if ('/' in dir) unique + "/" + dir.substringAfter('/') else unique
            }
        }
        val job = TransferJob("in-" + TransferJob.newId(), TransferDirection.INCOMING, peer.pin, peer.name,
            safeNames.mapIndexed { i, n -> n to maxOf(offered[i].size, -1L) })
        jobs[job.id] = job
        job.attach(ch)
        try {
            val answers = ArrayList<FileAnswer>()
            var knownTotal = 0L
            offered.forEachIndexed { i, o ->
                val blocked = options.isBlocked(safeNames[i]) || o.size < -1
                answers.add(if (blocked) FileAnswer(false, Reasons.BLOCKED_TYPE) else FileAnswer(true))
                if (!blocked && o.size > 0) knownTotal += o.size
                if (blocked) job.setFile(i) { it.copy(state = FileState.SKIPPED, reason = "Blocked: app installers never arrive through ClickDrop.") }
            }
            val decline = when {
                knownTotal > options.maxTransferBytes -> Reasons.TOO_LARGE
                knownTotal + options.keepFreeBytes > storage.availableBytes() -> Reasons.NO_SPACE
                else -> null
            }
            if (decline != null) {
                job.setState(TransferState.DECLINED, if (decline == Reasons.NO_SPACE) "Not enough free space for these files. Free up space on this phone (or save the Inbox to the Gallery), then ask for them again." else "Larger than the limit set on this device.")
                f.writeMessage(Message(t = MessageType.ANSWER, declined = true, reason = decline))
                return
            }
            // A file this device asked for while browsing arrives without a prompt; every other check still applies.
            val requested = offer.tid != null && requestedFiles.remove(peer.pin + "/" + offer.tid) != null
            val burst = !requested && isBurst(peer.pin)
            if (!requested && (!peer.autoReceive || burst)) {
                job.setState(TransferState.WAITING_FOR_APPROVAL)
                publish(job)
                val cancel = CancelSignal()
                val future = CompletableFuture.supplyAsync({ host.approveIncoming(IncomingRequest(peer, offered, knownTotal, burst), cancel) }, pool)
                val approved = try {
                    future.get(options.approvalTimeoutMs, TimeUnit.MILLISECONDS)
                } catch (e: TimeoutException) {
                    cancel.cancel()
                    false
                }
                if (!approved || job.isCanceled) {
                    job.setState(TransferState.DECLINED, "Declined.")
                    trySend(f, Message(t = MessageType.ANSWER, declined = true, reason = Reasons.DECLINED))
                    return
                }
            }
            f.writeMessage(Message(t = MessageType.ANSWER, answers = answers))
            job.setState(TransferState.TRANSFERRING)
            publish(job)
            ch.readTimeoutMs = options.idleTimeoutMs
            val buffer = ByteArray(ProtocolInfo.MAX_DATA_CHUNK)
            val done = BooleanArray(offered.size)
            while (true) {
                val m = f.readMessage()
                if (m.t == MessageType.DONE) { trySend(f, Message.of(MessageType.BYE)); break }
                val i = m.i
                if (m.t != MessageType.FILE || i == null || i !in offered.indices || !answers[i].ok || done[i]) {
                    throw ProtocolException("Unexpected message during transfer")
                }
                done[i] = true
                val result = receiveFile(f, job, tid, i, safeNames[i], safeDirs[i], offered[i].size, buffer)
                f.writeMessage(result)
                publish(job)
            }
            offered.indices.forEach { i -> if (answers[i].ok && !done[i]) job.setFile(i) { it.copy(state = FileState.SKIPPED, reason = "Not sent.") } }
            finishFromFiles(job)
        } catch (e: Exception) {
            fail(job, e)
        } finally {
            publish(job)
        }
    }

    private fun receiveFile(f: FrameStream, job: TransferJob, tid: String, i: Int, safeName: String, safeDir: String?, declaredSize: Long, buffer: ByteArray): Message {
        job.setFile(i) { it.copy(state = FileState.TRANSFERRING) }
        val target = storage.create(tid, i, safeName, declaredSize, safeDir)
        var committed = false
        try {
            val digest = MessageDigest.getInstance("SHA-256")
            val header = ByteArray(FileTypes.SNIFF_LENGTH)
            var headerLength = 0
            var received = 0L
            var nextSpaceCheck = 256L * 1024 * 1024
            var lastPublish = 0L
            while (true) {
                val (type, length) = f.readHeader()
                if (type == FrameType.END_OF_FILE) break
                if (type != FrameType.DATA) throw ProtocolException("Expected file data")
                if (declaredSize >= 0 && received + length > declaredSize) throw ProtocolException("More data than announced")
                if (received + length > options.maxTransferBytes) throw ProtocolException("File too large")
                f.readPayload(buffer, length)
                digest.update(buffer, 0, length)
                if (headerLength < header.size) {
                    val take = minOf(header.size - headerLength, length)
                    System.arraycopy(buffer, 0, header, headerLength, take)
                    headerLength += take
                }
                try {
                    target.stream.write(buffer, 0, length)
                } catch (e: IOException) {
                    job.setFile(i) { it.copy(state = FileState.FAILED, reason = "Couldn't write the file. Is the storage full?") }
                    throw e
                }
                received += length
                job.addBytes(i, length.toLong())
                if (received >= nextSpaceCheck) {
                    nextSpaceCheck += 256L * 1024 * 1024
                    if (storage.availableBytes() < options.keepFreeBytes / 2) throw ClickDropException(Reasons.NO_SPACE, "This device ran out of space.")
                }
                val now = System.currentTimeMillis()
                if (now - lastPublish > 150) { lastPublish = now; publish(job) }
            }
            val end = f.expect(MessageType.FILE_END)
            val sha = hex(digest.digest())
            if (end.i != i) throw ProtocolException("End of the wrong file")
            val reason = when {
                end.size != received || (declaredSize >= 0 && declaredSize != received) -> Reasons.SIZE_MISMATCH
                end.sha256 != sha -> Reasons.HASH_MISMATCH
                else -> null
            }
            if (reason != null) {
                job.setFile(i) { it.copy(state = FileState.FAILED, reason = Reasons.describe(reason)) }
                return Message(t = MessageType.FILE_RESULT, i = i, ok = false, reason = reason)
            }
            val saved = try {
                target.commit(header.copyOf(headerLength)).also { committed = true }
            } catch (e: Exception) {
                job.setFile(i) { it.copy(state = FileState.FAILED, reason = "Couldn't save the file.") }
                return Message(t = MessageType.FILE_RESULT, i = i, ok = false, reason = Reasons.WRITE_FAILED)
            }
            job.setFile(i) { it.copy(state = FileState.DONE, savedPath = saved.path, held = saved.held, holdReason = saved.holdReason, sha256 = sha, size = received) }
            return Message(t = MessageType.FILE_RESULT, i = i, ok = true, held = if (saved.held) true else null, saved = File(saved.path).name)
        } finally {
            if (!committed) target.abort()
        }
    }

    // ───────────── connecting ─────────────

    internal fun connectToPeer(peer: TrustedDevice): SecureChannel? {
        val port = if (peer.port in 1..65535) peer.port else ProtocolInfo.DEFAULT_PORT
        val known = peer.addresses.mapNotNull { a -> LocalNetwork.parseLocal(a)?.let { InetSocketAddress(it, port) } }
        if (known.isNotEmpty()) connectFirst(known, peer.pin)?.let { return it }
        if (!options.enableDiscovery) return null
        val d = discovery ?: Discovery(if (options.port == 0) ProtocolInfo.DEFAULT_PORT else options.port, identity.shortId, { port }) { false }
        val fresh = d.find(peer.shortId, 1500).filter { it !in known }
        return if (fresh.isNotEmpty()) connectFirst(fresh, peer.pin) else null
    }

    /** Tries every address at once and keeps the first that proves it holds the expected key. */
    private fun connectFirst(endpoints: List<InetSocketAddress>, expectedPin: String): SecureChannel? {
        val completion = ExecutorCompletionService<SecureChannel>(pool)
        endpoints.forEach { ep -> completion.submit(Callable { SecureChannel.connect(ep, identity, expectedPin, options.connectTimeoutMs) }) }
        var winner: SecureChannel? = null
        repeat(endpoints.size) {
            val future = completion.poll(options.connectTimeoutMs + 12_000L, TimeUnit.MILLISECONDS) ?: return@repeat
            val channel = try { future.get() } catch (e: Exception) { null }
            if (channel != null) {
                if (winner == null) winner = channel else channel.close()
            }
        }
        return winner
    }

    // ───────────── clipboard ─────────────

    private val clipTimes = ConcurrentHashMap<String, ArrayDeque<Long>>()
    private val clipListeners = CopyOnWriteArrayList<(ClipItem) -> Unit>()

    /** Called on a background thread when a paired device shares text, a link or an image. */
    fun addClipListener(l: (ClipItem) -> Unit) { clipListeners.add(l) }
    fun removeClipListener(l: (ClipItem) -> Unit) { clipListeners.remove(l) }

    /**
     * Sends one copied item on its own connection, so it isn't stuck behind a large file transfer.
     * Throws [ClickDropException] with a code from [Reasons] when it can't be delivered.
     */
    fun sendClip(peerPin: String, kind: ClipKind, text: String?, image: ByteArray?) {
        val peer = trust.find(peerPin) ?: throw ClickDropException("not-paired", Reasons.describe("not-paired"))
        if (isPaused) throw ClickDropException("paused", Reasons.describe("paused"))
        var k = kind
        val payload: ByteArray
        var mime: String? = null
        if (k == ClipKind.IMAGE) {
            payload = requireNotNull(image)
            mime = ClipRules.imageMime(payload) ?: throw IllegalArgumentException("Only PNG and JPEG images can be shared.")
            if (payload.size > ClipRules.MAX_IMAGE_BYTES) throw ClickDropException(Reasons.TOO_LARGE, "This image is too large to share as a copy. Send it as a file.")
        } else {
            require(!text.isNullOrEmpty()) { "Nothing to share." }
            if (k == ClipKind.LINK && !ClipRules.isLink(text)) k = ClipKind.TEXT
            payload = (if (k == ClipKind.LINK) text.trim() else text).toByteArray(Charsets.UTF_8)
            if (payload.size > ClipRules.MAX_TEXT_BYTES) throw ClickDropException(Reasons.TOO_LARGE, "This text is too long to share as a copy. Send it as a file.")
        }
        val ch = connectToPeer(peer) ?: throw ClickDropException("unreachable", Reasons.describe("unreachable"))
        ch.use {
            try {
                ch.readTimeoutMs = 15_000
                val f = ch.frames
                f.writeMessage(hello(ProtocolInfo.PURPOSE_CLIP))
                f.expect(MessageType.HELLO)
                f.writeMessage(Message(t = MessageType.CLIP, kind = k.wire, size = payload.size.toLong(), mime = mime, sha256 = sha256Hex(payload)))
                val buffer = ByteArray(FrameStream.HEADER_SIZE + ProtocolInfo.SEND_CHUNK)
                var offset = 0
                while (offset < payload.size) {
                    val n = minOf(ProtocolInfo.SEND_CHUNK, payload.size - offset)
                    System.arraycopy(payload, offset, buffer, FrameStream.HEADER_SIZE, n)
                    f.writeDataFrame(buffer, n)
                    offset += n
                }
                f.writeEndOfFile()
                f.expect(MessageType.CLIP_OK)
                trust.recordAddress(peer.pin, ch.remote.address.hostAddress!!, ch.remote.port)
            } catch (e: RemoteErrorException) {
                throw ClickDropException(e.code, Reasons.describe(e.code))
            } catch (e: ClickDropException) {
                throw e
            } catch (e: Exception) {
                throw ClickDropException("unreachable", Reasons.describe("unreachable"))
            }
        }
    }

    private fun receiveClip(ch: SecureChannel, peer: TrustedDevice) {
        val f = ch.frames
        val clip = f.expect(MessageType.CLIP)
        var kind = ClipKind.fromWire(clip.kind) ?: throw ProtocolException("Unknown clip kind")
        val limit = if (kind == ClipKind.IMAGE) ClipRules.MAX_IMAGE_BYTES else ClipRules.MAX_TEXT_BYTES
        val size = clip.size
        if (size == null || size <= 0 || size > limit) { trySend(f, Message.fail(Reasons.TOO_LARGE)); return }
        val data = ByteArray(size.toInt())
        var received = 0
        ch.readTimeoutMs = options.idleTimeoutMs
        while (true) {
            val (type, length) = f.readHeader()
            if (type == FrameType.END_OF_FILE) break
            if (type != FrameType.DATA || received + length > size) throw ProtocolException("Bad clip data")
            val chunk = ByteArray(length)
            f.readPayload(chunk, length)
            System.arraycopy(chunk, 0, data, received, length)
            received += length
        }
        if (received.toLong() != size || clip.sha256 != sha256Hex(data)) { trySend(f, Message.fail(Reasons.HASH_MISMATCH)); return }
        val item = if (kind == ClipKind.IMAGE) {
            val mime = ClipRules.imageMime(data)
            if (mime == null) { trySend(f, Message.fail(Reasons.BLOCKED_TYPE)); return }
            ClipItem(kind, null, data, mime, peer.pin, peer.name, System.currentTimeMillis())
        } else {
            val text = try {
                Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(data)).toString()
            } catch (e: java.nio.charset.CharacterCodingException) {
                throw ProtocolException("Clip text isn't UTF-8")
            }
            if (kind == ClipKind.LINK && !ClipRules.isLink(text)) kind = ClipKind.TEXT
            ClipItem(kind, if (kind == ClipKind.LINK) text.trim() else text, null, null, peer.pin, peer.name, System.currentTimeMillis())
        }
        f.writeMessage(Message.of(MessageType.CLIP_OK))
        clipListeners.forEach { runCatching { it(item) } }
    }

    private fun isClipBurst(pin: String): Boolean {
        val q = clipTimes.getOrPut(pin) { ArrayDeque() }
        synchronized(q) {
            val now = System.currentTimeMillis()
            while (q.isNotEmpty() && now - q.peekFirst() > 60_000) q.pollFirst()
            q.addLast(now)
            return q.size > ClipRules.MAX_PER_MINUTE
        }
    }

    // ───────────── helpers ─────────────

    internal fun hello(purpose: String?, token: String? = null) = Message(
        t = MessageType.HELLO, v = ProtocolInfo.VERSION, name = options.deviceName, kind = options.kind,
        purpose = purpose, token = token, port = if (port > 0) port else null,
    )

    private fun isBurst(pin: String): Boolean {
        val q = offerTimes.getOrPut(pin) { ArrayDeque() }
        synchronized(q) {
            val now = System.currentTimeMillis()
            while (q.isNotEmpty() && now - q.peekFirst() > 60_000) q.pollFirst()
            q.addLast(now)
            return q.size > options.burstLimitPerMinute
        }
    }

    private fun finishFromFiles(job: TransferJob) {
        val s = job.snapshot()
        val ok = s.files.count { it.state == FileState.DONE }
        val bad = s.files.count { it.state == FileState.FAILED || it.state == FileState.SKIPPED }
        when {
            ok > 0 && bad == 0 -> job.setState(TransferState.DONE)
            ok > 0 -> job.setState(TransferState.PARTLY_DONE)
            else -> job.setState(TransferState.FAILED, s.files.firstOrNull { it.reason != null }?.reason ?: "Nothing was transferred.")
        }
    }

    private fun fail(job: TransferJob, e: Exception) {
        if (job.isCanceled) {
            job.setFiles { _, s -> if (s.state == FileState.PENDING || s.state == FileState.TRANSFERRING) s.copy(state = FileState.FAILED, reason = "Canceled.") else s }
            job.setState(TransferState.CANCELED, "Canceled.")
            return
        }
        val message = when (e) {
            is ClickDropException -> e.message ?: Reasons.describe(e.code)
            is RemoteErrorException -> Reasons.describe(e.code)
            is ProtocolException -> "The other device sent something unexpected, so the transfer stopped."
            is SocketTimeoutException -> "The other device stopped responding."
            is SSLException -> "The other device couldn't prove it's the paired device."
            is java.io.FileNotFoundException -> "A file was moved, deleted or is no longer shared with ClickDrop. Pick it again and send it."
            is SecurityException -> "ClickDrop lost permission to read a file. Pick it again and send it."
            is EOFException, is SocketException, is IOException -> "The connection dropped. When both devices are back on the same Wi-Fi, tap Try again."
            else -> "Something went wrong: ${e.message}"
        }
        job.setFiles { _, s -> if (s.state == FileState.PENDING || s.state == FileState.TRANSFERRING) s.copy(state = FileState.FAILED, reason = message) else s }
        val anyDone = job.snapshot().files.any { it.state == FileState.DONE }
        job.setState(if (anyDone) TransferState.PARTLY_DONE else TransferState.FAILED, message)
    }

    private fun publish(job: TransferJob) {
        val s = job.snapshot()
        transferListeners.forEach { runCatching { it(s) } }
    }

    internal fun trySend(f: FrameStream, m: Message) {
        runCatching { f.writeMessage(m) }
    }

    private fun cleanName(name: String?, fallback: String): String {
        if (name.isNullOrBlank()) return fallback
        val clean = FileNames.sanitize(name.filter { !it.isISOControl() }.trim())
        return if (clean.length > 40) clean.substring(0, 40) else clean
    }

    private fun cleanKind(kind: String?) = if (kind == ProtocolInfo.KIND_ANDROID || kind == ProtocolInfo.KIND_WINDOWS) kind else "device"
}
