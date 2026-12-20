package com.clickdrop.core

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files

class CoreTest {
    private val root: File = Files.createTempDirectory("clickdrop-kt").toFile()

    @After
    fun cleanUp() {
        root.deleteRecursively()
    }

    @Test
    fun pairingCodeMatchesDotNetVector() {
        // The same vector is checked by the .NET tests, so both apps always show the same digits.
        assertEquals("076916", PairingCode.compute("a".repeat(64), "b".repeat(64), "A".repeat(22)))
    }

    @Test
    fun inviteRoundTrips() {
        val invite = PairingInvite(listOf("192.168.1.20", "10.0.0.5"), 47823, "c".repeat(64), PairingCode.newToken(), "OMEN & Co + more")
        val parsed = PairingInvite.parse(invite.toUri())
        assertEquals(invite, parsed)
        assertNull(PairingInvite.parse("https://example.com"))
    }

    @Test
    fun sanitizesNames() {
        assertEquals("evil.dll", FileNames.sanitize("../../Windows/System32/evil.dll"))
        assertEquals("invoicegpj.exe", FileNames.sanitize("invoice\u202Egpj.exe"))
        assertEquals("_CON", FileNames.sanitize("CON"))
        assertEquals("a_b_c", FileNames.sanitize("a<b>c"))
        assertEquals("_hidden", FileNames.sanitize(".hidden"))
        assertEquals("file", FileNames.sanitize(".."))
        assertEquals("photo (1).jpg", FileNames.numbered("photo.jpg", 1))
    }

    @Test
    fun flagsSuspiciousFilesOnThePhone() {
        assertFalse(FileTypes.classifyForAndroid("IMG.jpg", TestSupport.JPEG).flagged)
        assertTrue(FileTypes.classifyForAndroid("IMG.jpg", "MZ\u0090\u0000\u0003\u0000\u0000\u0000\u0004\u0000\u0000\u0000".toByteArray(Charsets.ISO_8859_1)).flagged)
        assertTrue(FileTypes.classifyForAndroid("photo.png", TestSupport.JPEG).flagged)
        assertTrue(FileTypes.isAndroidInstaller("update.APK"))
    }

    @Test
    fun pairsAndSendsBothWays() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val phone = TestSupport.Device(root, "Galaxy")
        val invite = pc.node.createInvite(120_000, listOf("127.0.0.1"))
        var phoneCode: String? = null
        phone.node.pair(invite) { code, _, _ -> phoneCode = code; PairingDecision(true) }
        waitUntil { pc.node.trust.isTrusted(phone.identity.pin) }
        assertEquals(pc.host.lastCode, phoneCode)

        val photos = (1..3).map { TestSupport.randomFile(File(phone.folder, "out"), "IMG_000$it.jpg", 1_500_000, TestSupport.JPEG) }
        val up = phone.node.send(pc.identity.pin, photos.map { OutgoingFile.fromFile(it) })
        assertEquals(up.error, TransferState.DONE, up.state)
        photos.forEach { assertEquals(TestSupport.sha(it), TestSupport.sha(File(pc.inbox, it.name))) }

        val video = TestSupport.randomFile(File(pc.folder, "out"), "Trip.mp4", 8_000_000, TestSupport.MP4)
        val apk = TestSupport.randomFile(File(pc.folder, "out"), "update.apk", 1000)
        val down = pc.node.send(phone.identity.pin, listOf(OutgoingFile.fromFile(video), OutgoingFile.fromFile(apk)))
        assertEquals(TransferState.PARTLY_DONE, down.state)
        assertEquals(TestSupport.sha(video), TestSupport.sha(File(phone.inbox, "Trip.mp4")))
        assertFalse(File(phone.inbox, "update.apk").exists())

        pc.node.shutdown()
        phone.node.shutdown()
    }

    @Test
    fun strangersAreRejected() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val stranger = TestSupport.Device(root, "Stranger")
        stranger.node.trust.upsert(TrustedDevice(pc.identity.pin, "OMEN", port = pc.node.port, addresses = listOf("127.0.0.1")))
        val f = TestSupport.randomFile(stranger.folder, "x.jpg", 100)
        val result = stranger.node.send(pc.identity.pin, listOf(OutgoingFile.fromFile(f)))
        assertEquals(TransferState.FAILED, result.state)
        assertFalse(File(pc.inbox, "x.jpg").exists())
        pc.node.shutdown()
        stranger.node.shutdown()
    }

    @Test
    fun cancelLeavesNoPartialFiles() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val phone = TestSupport.Device(root, "Galaxy")
        phone.node.pair(pc.node.createInvite(120_000, listOf("127.0.0.1"))) { _, _, _ -> PairingDecision(true) }
        val big = TestSupport.randomFile(phone.folder, "big.bin", 150_000_000)
        val id = phone.node.startSend(pc.identity.pin, listOf(OutgoingFile.fromFile(big)))
        waitUntil { phone.node.transfers().first { it.id == id }.bytesDone > 0 }
        phone.node.cancel(id)
        waitUntil { phone.node.transfers().first { it.id == id }.isFinished }
        assertEquals(TransferState.CANCELED, phone.node.transfers().first { it.id == id }.state)
        waitUntil { pc.node.transfers().any { it.isFinished } }
        assertFalse(File(pc.inbox, "big.bin").exists())
        assertTrue(File(pc.inbox, ".incoming").listFiles().isNullOrEmpty())
        pc.node.shutdown()
        phone.node.shutdown()
    }

    @Test
    fun usedInviteIsRefused() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val a = TestSupport.Device(root, "A")
        val b = TestSupport.Device(root, "B")
        val invite = pc.node.createInvite(120_000, listOf("127.0.0.1"))
        assertNotNull(a.node.pair(invite) { _, _, _ -> PairingDecision(true) })
        val e = runCatching { b.node.pair(invite) { _, _, _ -> PairingDecision(true) } }.exceptionOrNull()
        assertTrue(e is ClickDropException && e.code == Reasons.BAD_TOKEN)
        listOf(pc, a, b).forEach { it.node.shutdown() }
    }

    private fun waitUntil(condition: () -> Boolean) {
        repeat(500) { if (condition()) return; Thread.sleep(20) }
        assertTrue(condition())
    }
}
