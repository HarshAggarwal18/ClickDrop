package com.clickdrop.app

import android.content.Intent
import android.os.ParcelFileDescriptor
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.clickdrop.core.ClipKind
import com.clickdrop.core.CancelSignal
import com.clickdrop.core.ClickDropNode
import com.clickdrop.core.FolderReceiveStorage
import com.clickdrop.core.IncomingRequest
import com.clickdrop.core.NodeHost
import com.clickdrop.core.NodeOptions
import com.clickdrop.core.OutgoingFile
import com.clickdrop.core.PairingDecision
import com.clickdrop.core.PairingRequest
import com.clickdrop.core.TransferState
import com.clickdrop.core.TrustStore
import com.clickdrop.core.requestFile
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import kotlin.concurrent.thread
import kotlin.random.Random

/**
 * Walks the real app through pairing with a stand-in PC on this device, then captures each screen in light and dark
 * mode to /data/local/tmp/screens (CI pulls them). Only loopback is used.
 */
@RunWith(AndroidJUnit4::class)
class ScreensTest {
    private val inst = InstrumentationRegistry.getInstrumentation()
    private val ctx = inst.targetContext

    private fun shell(command: String) {
        ParcelFileDescriptor.AutoCloseInputStream(inst.uiAutomation.executeShellCommand(command)).use { it.readBytes() }
    }

    private fun waitFor(what: String, seconds: Int = 30, condition: () -> Boolean) {
        val end = System.currentTimeMillis() + seconds * 1000L
        while (!condition()) {
            assertTrue("Timed out waiting for $what", System.currentTimeMillis() < end)
            Thread.sleep(100)
        }
    }

    private fun settle() {
        inst.waitForIdleSync()
        Thread.sleep(1500)
    }

    /** Captures the current screen in light, then dark mode. */
    private fun both(name: String) {
        shell("cmd uimode night no")
        settle()
        shell("screencap -p $DIR/$name-light.png")
        shell("cmd uimode night yes")
        settle()
        shell("screencap -p $DIR/$name-dark.png")
        shell("cmd uimode night no")
        settle()
    }

    private fun open(tab: Int) {
        ctx.startActivity(Intent(ctx, MainActivity::class.java)
            .putExtra(MainActivity.EXTRA_TAB, tab)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        settle()
    }

    private fun file(name: String, size: Int, header: ByteArray): File {
        val bytes = Random.nextBytes(size)
        header.copyInto(bytes)
        return File(ctx.cacheDir, name).apply { writeBytes(bytes) }
    }

    @Test
    fun captureScreens() {
        val engine = ctx.engine
        shell("rm -rf $DIR")
        shell("mkdir -p $DIR")
        shell("pm grant ${ctx.packageName} android.permission.POST_NOTIFICATIONS")
        engine.askedForNotifications = true

        // First launch: not paired.
        inst.startActivitySync(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        both("a01-pair")

        val yes = object : NodeHost {
            override fun confirmPairing(request: PairingRequest, cancel: CancelSignal) = PairingDecision(true)
            override fun approveIncoming(request: IncomingRequest, cancel: CancelSignal) = true
        }
        val pcDir = File(ctx.cacheDir, "screens-pc").apply { deleteRecursively(); mkdirs() }
        val pc = ClickDropNode(NodeOptions("HP OMEN", kind = "windows", port = 0, enableDiscovery = false),
            AndroidIdentity.loadOrCreate("screens-pc"), TrustStore(null), FolderReceiveStorage(pcDir), yes)
        pc.start()
        try {
            // Pairing: compare the code, then done.
            engine.startPairing(pc.createInvite(120_000, listOf("127.0.0.1")).toUri())
            waitFor("the code to compare") { engine.pairState.value is PairState.Confirm }
            both("a02-pair-confirm")
            engine.confirmCode(true, true)
            waitFor("pairing to finish") { engine.pairState.value is PairState.Done }
            both("a03-paired")
            engine.cancelPairing()

            // Files from the PC: two photos, a document and an archive that waits for a look.
            val phonePin = engine.node.identity.pin
            val files = listOf(
                file("IMG_2041.jpg", 3_200_000, byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte())),
                file("IMG_2042.jpg", 2_900_000, byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte())),
                file("Lab report.pdf", 1_100_000, "%PDF-1.7\n".toByteArray()),
                file("Notes.zip", 640_000, byteArrayOf(0x50, 0x4B, 3, 4)),
            )
            val photos = pc.send(phonePin, files.take(2).map { OutgoingFile.fromFile(it) })
            assertEquals(TransferState.DONE, photos.state)
            val rest = pc.send(phonePin, files.drop(2).map { OutgoingFile.fromFile(it) })
            assertEquals(TransferState.DONE, rest.state)
            engine.refreshInbox()
            // A link copied on the PC (copied there, or Ctrl+Shift+C) arrives as a clip and shows on Home with Open and Copy.
            pc.sendClip(phonePin, ClipKind.LINK, "https://github.com/HarshAggarwal18/ClickDrop/releases", null)
            waitFor("the shared link") { engine.clip.value?.kind == ClipKind.LINK }
            // It's already on the phone's clipboard (automatic copy is on by default).
            waitFor("the link on the phone's clipboard") {
                var text: String? = null
                inst.runOnMainSync {
                    text = ctx.getSystemService(android.content.ClipboardManager::class.java)?.primaryClip?.getItemAt(0)?.text?.toString()
                }
                text == "https://github.com/HarshAggarwal18/ClickDrop/releases"
            }
            // A newer copy replaces it: never the first one again.
            pc.sendClip(phonePin, ClipKind.TEXT, "the newer copy", null)
            waitFor("the newer copy on the phone's clipboard") {
                var text: String? = null
                inst.runOnMainSync {
                    text = ctx.getSystemService(android.content.ClipboardManager::class.java)?.primaryClip?.getItemAt(0)?.text?.toString()
                }
                text == "the newer copy"
            }
            pc.sendClip(phonePin, ClipKind.LINK, "https://github.com/HarshAggarwal18/ClickDrop/releases", null)
            waitFor("the shared link again") { engine.clip.value?.text?.startsWith("https://") == true }
            open(0)
            both("a04-home")
            open(1)
            both("a05-inbox")
            engine.sharing.turnOn(pc.identity.pin, "HP OMEN", 15)
            open(2)
            both("a06-settings")
            engine.sharing.turnOff()

            // Browsing the PC's shared folders (the PC has browsing switched on for this phone).
            val shared = File(ctx.cacheDir, "screens-shared").apply { deleteRecursively(); mkdirs() }
            File(shared, "Lecture notes").mkdirs()
            File(shared, "Projects").mkdirs()
            file("Thesis draft.pdf", 2_400_000, "%PDF-1.7\n".toByteArray()).copyTo(File(shared, "Thesis draft.pdf"))
            file("Poster.png", 900_000, byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47)).copyTo(File(shared, "Poster.png"))
            pc.browseSource = object : com.clickdrop.core.BrowseSource {
                override fun isOpenTo(peerPin: String) = true
                override fun list(peerPin: String, path: String) = com.clickdrop.core.BrowseListing(
                    if (path.isEmpty()) listOf(com.clickdrop.core.BrowseEntry("Documents", true, -1, 0))
                    else shared.listFiles()!!.sortedWith(compareBy({ it.isFile }, { it.name }))
                        .map { com.clickdrop.core.BrowseEntry(it.name, it.isDirectory, if (it.isFile) it.length() else -1, it.lastModified()) }, false)
                override fun open(peerPin: String, path: String) = OutgoingFile.fromFile(File(shared, path.substringAfter('/')))
            }
            // The activity is already open, so it gets the request through onNewIntent (no new activity starts).
            ctx.startActivity(Intent(ctx, MainActivity::class.java).putExtra(MainActivity.EXTRA_BROWSE, true)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP))
            Thread.sleep(2500)
            settle()
            both("a08-browse-pc")
            val got = engine.node.requestFile(pc.identity.pin, "Documents/Thesis draft.pdf")
            assertEquals(32, got.length)
            waitFor("the requested file") { engine.inbox.list().any { it.name == "Thesis draft.pdf" } }
            shell("input keyevent KEYCODE_BACK")
            settle()

            // Asking first: turn off "Receive without asking" and send one more.
            engine.setAutoReceive(pc.identity.pin, false)
            val asking = thread { pc.send(phonePin, listOf(OutgoingFile.fromFile(files[0]))) }
            waitFor("the approval request") { engine.approval.value != null }
            open(0)
            both("a07-approval")
            engine.approval.value?.let { engine.answer(it.id, false) }
            asking.join(30_000)
        } finally {
            pc.shutdown()
            shell("cmd uimode night no")
        }
    }

    private companion object {
        const val DIR = "/data/local/tmp/screens"
    }
}
