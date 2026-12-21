package com.clickdrop.core

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

class ClipTest {
    private val root: File = Files.createTempDirectory("clickdrop-clip").toFile()

    @After
    fun cleanUp() { root.deleteRecursively() }

    private fun paired(): Pair<TestSupport.Device, TestSupport.Device> {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val phone = TestSupport.Device(root, "Galaxy")
        phone.node.pair(pc.node.createInvite(120_000, listOf("127.0.0.1"))) { _, _, _ -> PairingDecision(true) }
        waitUntil { pc.node.trust.isTrusted(phone.identity.pin) }
        return pc to phone
    }

    @Test
    fun textAndLinksTravelBothWaysButImagesAreRefused() {
        val (pc, phone) = paired()
        val atPc = LinkedBlockingQueue<ClipItem>()
        val atPhone = LinkedBlockingQueue<ClipItem>()
        pc.node.addClipListener { atPc.add(it) }
        phone.node.addClipListener { atPhone.add(it) }

        phone.node.sendClip(pc.identity.pin, ClipRules.kindOfText(" https://example.com/x "), " https://example.com/x ", null)
        val link = atPc.poll(5, TimeUnit.SECONDS)!!
        assertEquals(ClipKind.LINK, link.kind)
        assertEquals("https://example.com/x", link.text)
        assertEquals("Galaxy", link.fromName)

        pc.node.sendClip(phone.identity.pin, ClipKind.TEXT, "copied on the PC\nline 2", null)
        assertEquals("copied on the PC\nline 2", atPhone.poll(5, TimeUnit.SECONDS)!!.text)

        val jpeg = TestSupport.randomFile(root, "s.jpg", 150_000, TestSupport.JPEG).readBytes()
        val refused = runCatching { phone.node.sendClip(pc.identity.pin, ClipKind.IMAGE, null, jpeg) }.exceptionOrNull()
        assertEquals(Reasons.BLOCKED_TYPE, (refused as ClickDropException).code)
        assertEquals(null, atPc.poll(500, TimeUnit.MILLISECONDS))
        pc.node.shutdown(); phone.node.shutdown()
    }

    @Test
    fun onlyPlainWebAddressesCountAsLinks() {
        assertTrue(ClipRules.isLink("https://example.com"))
        assertFalse(ClipRules.isLink("javascript:alert(1)"))
        assertFalse(ClipRules.isLink("file:///sdcard/x"))
        assertFalse(ClipRules.isLink("intent://scan#Intent;end"))
        assertFalse(ClipRules.isLink("https://user:pass@example.com"))
        assertFalse(ClipRules.isLink("https://example.com\nmore"))
    }

    @Test
    fun deviceWithClipboardOffIsRefused() {
        val (pc, phone) = paired()
        phone.node.trust.update(pc.identity.pin) { it.copy(clipboard = false) }
        val e = runCatching { pc.node.sendClip(phone.identity.pin, ClipKind.TEXT, "hi", null) }.exceptionOrNull()
        assertTrue(e is ClickDropException && e.code == Reasons.CLIPBOARD_OFF)
        pc.node.shutdown(); phone.node.shutdown()
    }
}

internal fun waitUntil(condition: () -> Boolean) {
    repeat(500) { if (condition()) return; Thread.sleep(20) }
    assertTrue(condition())
}
