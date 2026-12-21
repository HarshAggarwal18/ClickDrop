package com.clickdrop.app

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.clickdrop.core.CancelSignal
import com.clickdrop.core.ClickDropNode
import com.clickdrop.core.FileTypes
import com.clickdrop.core.FolderReceiveStorage
import com.clickdrop.core.IncomingRequest
import com.clickdrop.core.NodeHost
import com.clickdrop.core.NodeOptions
import com.clickdrop.core.OutgoingFile
import com.clickdrop.core.PairingDecision
import com.clickdrop.core.PairingRequest
import com.clickdrop.core.TransferState
import com.clickdrop.core.TrustStore
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.security.MessageDigest
import kotlin.random.Random

/**
 * Runs on a real Android system (emulator in CI): both identities live in Android Keystore and the
 * connection uses Android's own TLS (Conscrypt), in both the client and the server role.
 */
@RunWith(AndroidJUnit4::class)
class OnDeviceTest {
    private val yes = object : NodeHost {
        override fun confirmPairing(request: PairingRequest, cancel: CancelSignal) = PairingDecision(true)
        override fun approveIncoming(request: IncomingRequest, cancel: CancelSignal) = true
    }

    private fun sha(b: ByteArray) = MessageDigest.getInstance("SHA-256").digest(b)

    @Test
    fun pairAndSendBothWaysWithKeystoreKeys() {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val pcId = AndroidIdentity.loadOrCreate("test-pc")
        val phoneId = AndroidIdentity.loadOrCreate("test-phone")
        assertNotEquals(pcId.pin, phoneId.pin)
        assertEquals(pcId.pin, AndroidIdentity.loadOrCreate("test-pc").pin)

        val pcDir = File(ctx.cacheDir, "pc").apply { deleteRecursively(); mkdirs() }
        val phoneDir = File(ctx.cacheDir, "phone").apply { deleteRecursively(); mkdirs() }
        val pc = ClickDropNode(NodeOptions("PC", kind = "windows", port = 0, enableDiscovery = false), pcId, TrustStore(null),
            FolderReceiveStorage(pcDir), yes)
        val phone = ClickDropNode(NodeOptions("Phone", port = 0, enableDiscovery = false, isBlocked = FileTypes::isAndroidInstaller),
            phoneId, TrustStore(null), FolderReceiveStorage(phoneDir), yes)
        pc.start()
        phone.start()
        try {
            val invite = pc.createInvite(60_000, listOf("127.0.0.1"))
            val paired = phone.pair(invite) { _, _, _ -> PairingDecision(true) }
            assertEquals(pcId.pin, paired.pin)
            Thread.sleep(300)

            val video = Random.nextBytes(8_000_000)
            val src = File(ctx.cacheDir, "clip.mp4").apply { writeBytes(video) }
            val down = pc.send(phoneId.pin, listOf(OutgoingFile.fromFile(src)))
            assertEquals(TransferState.DONE, down.state)
            assertArrayEquals(sha(video), sha(File(phoneDir, "clip.mp4").readBytes()))

            val photo = Random.nextBytes(2_000_000)
            val photoFile = File(ctx.cacheDir, "IMG_1.jpg").apply { writeBytes(photo) }
            val up = phone.send(pcId.pin, listOf(OutgoingFile.fromFile(photoFile), OutgoingFile.fromFile(photoFile)))
            assertEquals(TransferState.DONE, up.state)
            assertArrayEquals(sha(photo), sha(File(pcDir, "IMG_1.jpg").readBytes()))
            assertArrayEquals(sha(photo), sha(File(pcDir, "IMG_1 (1).jpg").readBytes()))

            val apk = File(ctx.cacheDir, "app.apk").apply { writeBytes(byteArrayOf(0x50, 0x4b, 3, 4)) }
            val blocked = pc.send(phoneId.pin, listOf(OutgoingFile.fromFile(apk)))
            assertNotEquals(TransferState.DONE, blocked.state)
            assertFalse(File(phoneDir, "app.apk").exists())
        } finally {
            pc.shutdown()
            phone.shutdown()
        }
    }

    @Test
    fun browsingPasswordIsAKeystoreSealedHashAndSharingSwitchesOff() {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val file = File(ctx.cacheDir, "browse-lock-test.bin").apply { delete() }
        val password = BrowsePassword(file)
        assertEquals(PasswordCheck.NOT_SET, password.check("anything"))
        password.set("correct horse 42")
        val stored = file.readBytes()
        assertFalse(String(stored, Charsets.ISO_8859_1).contains("correct"))
        assertEquals(PasswordCheck.OK, BrowsePassword(file).check("correct horse 42"))
        var last = PasswordCheck.OK
        repeat(5) { last = password.check("wrong $it") }
        assertEquals(PasswordCheck.LOCKED_OUT, last)
        assertEquals(PasswordCheck.LOCKED_OUT, password.check("correct horse 42"))
        file.delete()

        val sharing = PhoneSharing(ctx) { emptyList() }
        assertFalse(sharing.isOpenTo("pc"))
        sharing.turnOn("pc", "OMEN", 15)
        org.junit.Assert.assertTrue(sharing.isOpenTo("pc"))
        assertFalse(sharing.isOpenTo("someone-else"))
        assertEquals(0, sharing.list("pc", "").entries.size)
        var stopped = false
        try { repeat(PhoneSharing.MAX_REQUESTS_PER_MINUTE + 5) { sharing.list("pc", "") } } catch (e: com.clickdrop.core.ClickDropException) { stopped = true }
        org.junit.Assert.assertTrue(stopped)
        assertFalse(sharing.isOpenTo("pc"))
    }
}
