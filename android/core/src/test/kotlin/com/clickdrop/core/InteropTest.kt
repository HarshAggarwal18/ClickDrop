package com.clickdrop.core

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import java.io.BufferedReader
import java.io.File
import java.nio.file.Files
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

/**
 * Pairs and transfers between this Kotlin implementation (the phone) and the .NET one (the PC),
 * in both directions, and checks every received copy byte for byte via SHA-256.
 * Set CLICKDROP_DOTNET_CLI to the path of clickdrop-cli.dll to run it.
 */
class InteropTest {
    private val cli = System.getenv("CLICKDROP_DOTNET_CLI") ?: ""
    private val root: File = Files.createTempDirectory("clickdrop-interop").toFile()
    private val processes = ArrayList<Process>()

    @Before
    fun requireCli() = assumeTrue("CLICKDROP_DOTNET_CLI not set", cli.isNotEmpty() && File(cli).exists())

    @After
    fun cleanUp() {
        processes.forEach { it.destroyForcibly() }
        root.deleteRecursively()
    }

    private fun dotnet(vararg args: String): Process =
        ProcessBuilder(listOf("dotnet", cli) + args).redirectErrorStream(true).start().also { processes.add(it) }

    private fun run(vararg args: String): List<String> {
        val p = dotnet(*args)
        val out = p.inputStream.bufferedReader().readLines()
        p.waitFor(120, TimeUnit.SECONDS)
        return out
    }

    private class Lines(reader: BufferedReader) {
        val queue = LinkedBlockingQueue<String>()
        init { Thread { reader.lineSequence().forEach { queue.put(it) } }.apply { isDaemon = true }.start() }
        fun next(prefix: String, timeoutSec: Long = 30): String {
            val deadline = System.currentTimeMillis() + timeoutSec * 1000
            while (System.currentTimeMillis() < deadline) {
                val line = queue.poll(200, TimeUnit.MILLISECONDS) ?: continue
                if (line.startsWith(prefix)) return line
            }
            throw AssertionError("No '$prefix' line from the .NET side")
        }
    }

    @Test
    fun pairAndTransferBothWaysWithDotNet() {
        val pcState = File(root, "pc").path
        val pcSave = File(root, "pc-received").apply { mkdirs() }
        run("init", pcState)

        val serve = dotnet("serve", pcState, "--save", pcSave.path, "--invite", "--auto-receive", "--seconds", "120", "--name", "OMEN")
        val pcOut = Lines(serve.inputStream.bufferedReader())
        val invite = PairingInvite.parse(pcOut.next("INVITE").removePrefix("INVITE "))!!

        // Pair: the phone scans the PC's code.
        val phone = TestSupport.Device(root, "Galaxy")
        var phoneCode = ""
        val pcDevice = phone.node.pair(invite) { code, name, _ -> phoneCode = code; assertEquals("OMEN", name); PairingDecision(true) }
        val pcCode = pcOut.next("PAIRCODE").split(' ')[1]
        assertEquals("Both screens must show the same six digits", pcCode, phoneCode)
        pcOut.next("PAIRED")
        assertEquals(invite.pin, pcDevice.pin)

        // Phone → PC: several photos, an empty file and an odd name (Windows can't hold < > in a name to begin with).
        val windows = System.getProperty("os.name").startsWith("Windows")
        val oddName = if (windows) "na\u202Eme1.txt" else "na\u202Eme<1>.txt"
        val out = File(phone.folder, "out")
        val photos = (1..4).map { TestSupport.randomFile(out, "IMG_20261220_00$it.jpg", 2_000_000 + it * 1000, TestSupport.JPEG) } +
            TestSupport.randomFile(out, "empty.txt", 0) + TestSupport.randomFile(out, oddName, 10)
        val up = phone.node.send(pcDevice.pin, photos.map { OutgoingFile.fromFile(it) })
        assertEquals(up.error, TransferState.DONE, up.state)
        val received = (photos.indices).map { pcOut.next("RECEIVED") }
        photos.forEachIndexed { i, f -> assertEquals("copy of ${f.name}", TestSupport.sha(f), received[i].split(' ')[1]) }
        assertTrue(File(pcSave, if (windows) "name1.txt" else "name_1_.txt").exists())

        // PC → phone: a video, with an app installer the phone must refuse.
        val video = TestSupport.randomFile(File(root, "pc-out"), "Trip-2026.mp4", 40_000_000, TestSupport.MP4)
        val apk = TestSupport.randomFile(File(root, "pc-out"), "update.apk", 4096)
        val sendOut = run("send", pcState, "--to", phone.identity.pin, video.path, apk.path)
        assertTrue(sendOut.joinToString("\n"), sendOut.any { it.startsWith("SENT ${TestSupport.sha(video)}") })
        assertTrue(sendOut.joinToString("\n"), sendOut.any { it.startsWith("NOTSENT update.apk") })
        assertEquals(TestSupport.sha(video), TestSupport.sha(File(phone.inbox, "Trip-2026.mp4")))
        assertFalse(File(phone.inbox, "update.apk").exists())

        // Clipboard both ways: a link from the phone, text and an image from the PC.
        phone.node.sendClip(pcDevice.pin, ClipKind.LINK, "https://example.com/paper?id=7", null)
        val clipLine = pcOut.next("CLIP").split(' ')
        assertEquals("link", clipLine[1])
        assertEquals("https://example.com/paper?id=7", String(java.util.Base64.getDecoder().decode(clipLine[2]), Charsets.UTF_8))
        val clips = java.util.concurrent.LinkedBlockingQueue<ClipItem>()
        phone.node.addClipListener { clips.add(it) }
        val text = "Line one\nलाइन दो ✓"
        run("clip", pcState, "--to", phone.identity.pin, "--text", java.util.Base64.getEncoder().encodeToString(text.toByteArray(Charsets.UTF_8)))
        assertEquals(text, clips.poll(10, java.util.concurrent.TimeUnit.SECONDS)?.text)
        val png = TestSupport.randomFile(File(root, "pc-out"), "shot.png", 200_000, byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        run("clip", pcState, "--to", phone.identity.pin, "--image", png.path)
        val image = clips.poll(10, java.util.concurrent.TimeUnit.SECONDS)
        assertEquals("image/png", image?.mime)
        assertTrue(png.readBytes().contentEquals(image!!.image!!))

        // Browsing: refused until switched on here, then the PC lists a shared folder and asks for a file.
        val shared = File(phone.folder, "shared").apply { mkdirs() }
        val doc = TestSupport.randomFile(shared, "report.pdf", 300_000, "%PDF-1.7\n".toByteArray())
        File(shared, "Notes").mkdirs()
        val off = run("browse", pcState, "--to", phone.identity.pin)
        assertTrue(off.joinToString("\n"), off.any { it.startsWith("ERROR browse-off") })
        phone.node.browseSource = TestSupport.SharedFolder(shared).apply { open = true }
        val listed = run("browse", pcState, "--to", phone.identity.pin)
        assertTrue(listed.joinToString("\n"), listed.contains("ENTRY dir -1 Notes"))
        assertTrue(listed.joinToString("\n"), listed.contains("ENTRY file 300000 report.pdf"))
        val escape = run("browse", pcState, "--to", phone.identity.pin, "--path", "../keys")
        assertTrue(escape.joinToString("\n"), escape.any { it.startsWith("ERROR not-found") })
        assertTrue(run("browse", pcState, "--to", phone.identity.pin, "--get", "report.pdf").any { it.startsWith("REQUESTED ") })
        assertEquals(TestSupport.sha(doc), pcOut.next("RECEIVED").split(' ')[1])

        phone.node.shutdown()
    }

    @Test
    fun dotNetRejectsUnpairedPhone() {
        val pcState = File(root, "pc").path
        val pcSave = File(root, "pc-received").apply { mkdirs() }
        run("init", pcState)
        val serve = dotnet("serve", pcState, "--save", pcSave.path, "--invite", "--seconds", "60")
        val pcOut = Lines(serve.inputStream.bufferedReader())
        val invite = PairingInvite.parse(pcOut.next("INVITE").removePrefix("INVITE "))!!
        val port = pcOut.queue.let { invite.port }

        val stranger = TestSupport.Device(root, "Stranger")
        stranger.node.trust.upsert(TrustedDevice(invite.pin, "OMEN", port = port, addresses = listOf("127.0.0.1")))
        val f = TestSupport.randomFile(stranger.folder, "x.jpg", 1000, TestSupport.JPEG)
        val result = stranger.node.send(invite.pin, listOf(OutgoingFile.fromFile(f)))
        assertEquals(TransferState.FAILED, result.state)
        assertNotEquals(null, result.error)
        assertTrue(pcSave.listFiles()!!.none { it.name == "x.jpg" })
        stranger.node.shutdown()
    }
}
