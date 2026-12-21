package com.clickdrop.core

import java.io.File
import java.security.KeyStore
import java.security.MessageDigest
import java.util.UUID
import kotlin.random.Random

object TestSupport {
    /** A P-256 identity in a PKCS#12 file, made with the JDK's keytool (on the phone, AndroidKeyStore does this). */
    fun identity(dir: File): DeviceIdentity {
        dir.mkdirs()
        val file = File(dir, "identity-${UUID.randomUUID()}.p12")
        val keytool = File(System.getProperty("java.home"), "bin/keytool").path
        val p = ProcessBuilder(
            keytool, "-genkeypair", "-alias", "device", "-keyalg", "EC", "-groupname", "secp256r1",
            "-sigalg", "SHA256withECDSA", "-dname", "CN=ClickDrop device", "-validity", "10950",
            "-storetype", "PKCS12", "-keystore", file.path, "-storepass", "changeit", "-keypass", "changeit",
        ).redirectErrorStream(true).start()
        val output = p.inputStream.bufferedReader().readText()
        check(p.waitFor() == 0) { "keytool failed: $output" }
        val ks = KeyStore.getInstance("PKCS12")
        file.inputStream().use { ks.load(it, "changeit".toCharArray()) }
        return DeviceIdentity(ks, "device", "changeit".toCharArray())
    }

    fun randomFile(dir: File, name: String, size: Int, header: ByteArray? = null): File {
        dir.mkdirs()
        val bytes = Random.nextBytes(size)
        header?.copyInto(bytes, 0, 0, minOf(header.size, size))
        return File(dir, name).also { it.writeBytes(bytes) }
    }

    fun sha(f: File): String {
        val md = MessageDigest.getInstance("SHA-256")
        f.inputStream().use { s ->
            val buf = ByteArray(1 shl 16)
            while (true) {
                val n = s.read(buf)
                if (n < 0) break
                md.update(buf, 0, n)
            }
        }
        return hex(md.digest())
    }

    val JPEG = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte(), 0, 0x10, 'J'.code.toByte(), 'F'.code.toByte(), 'I'.code.toByte(), 'F'.code.toByte(), 0, 1, 1)
    val MP4 = byteArrayOf(0, 0, 0, 0x18, 'f'.code.toByte(), 't'.code.toByte(), 'y'.code.toByte(), 'p'.code.toByte(), 'm'.code.toByte(), 'p'.code.toByte(), '4'.code.toByte(), '2'.code.toByte())

    class Host(var decision: PairingDecision? = PairingDecision(true), var approve: Boolean = true) : NodeHost {
        @Volatile var lastCode: String? = null
        @Volatile var approvals = 0
        override fun confirmPairing(request: PairingRequest, cancel: CancelSignal): PairingDecision? {
            lastCode = request.code
            return decision
        }
        override fun approveIncoming(request: IncomingRequest, cancel: CancelSignal): Boolean {
            approvals++
            return approve
        }
    }

    class Device(root: File, name: String, kind: String = ProtocolInfo.KIND_ANDROID) {
        val folder = File(root, name).apply { mkdirs() }
        val inbox = File(folder, "inbox")
        val host = Host()
        val identity = identity(File(folder, "keys"))
        val node = ClickDropNode(
            NodeOptions(deviceName = name, kind = kind, port = 0, enableDiscovery = false, keepFreeBytes = 0,
                isBlocked = FileTypes::isAndroidInstaller),
            identity, TrustStore(File(folder, "devices.json")), FolderReceiveStorage(inbox), host,
        ).apply { start() }
    }

    /** A test source: one shared folder, open while [open] is true. */
    class SharedFolder(val dir: File) : BrowseSource {
        @Volatile var open = false
        override fun isOpenTo(peerPin: String) = open
        private fun resolve(path: String): File {
            val parts = path.split('/').filter { it.isNotEmpty() }
            if (parts.any { it == "." || it == ".." || '\\' in it }) throw ClickDropException(Reasons.NOT_FOUND, "")
            val f = parts.fold(dir) { acc, p -> File(acc, p) }
            if (!f.exists()) throw ClickDropException(Reasons.NOT_FOUND, "")
            return f
        }
        override fun list(peerPin: String, path: String) =
            BrowseListing(resolve(path).listFiles()!!.sortedBy { it.name }.map { BrowseEntry(it.name, it.isDirectory, if (it.isFile) it.length() else -1, it.lastModified()) }, false)
        override fun open(peerPin: String, path: String) = OutgoingFile.fromFile(resolve(path).also { if (!it.isFile) throw ClickDropException(Reasons.NOT_FOUND, "") })
    }

}
