package com.clickdrop.core

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.File
import java.nio.file.Files

class BrowseTest {
    private val root: File = Files.createTempDirectory("clickdrop-browse").toFile()

    @After
    fun cleanUp() { root.deleteRecursively() }

    @Test
    fun browsingIsOffUntilTurnedOnAndRequestedFilesArriveWithoutAPrompt() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val phone = TestSupport.Device(root, "Galaxy")
        pc.node.createInvite(120_000, listOf("127.0.0.1")).let { phone.node.pair(it) { _, _, _ -> PairingDecision(false) } }
        waitUntil { pc.node.trust.isTrusted(phone.identity.pin) }

        val docs = File(phone.folder, "docs").apply { mkdirs() }
        File(docs, "notes.txt").writeText("hello from the phone")
        File(docs, "sub").mkdirs()

        fun refused(block: () -> Unit, code: String) {
            try { block(); fail("expected $code") } catch (e: ClickDropException) { assertEquals(code, e.code) }
        }
        // Nothing is browsable by default.
        refused({ pc.node.listRemote(phone.identity.pin, "") }, Reasons.BROWSE_OFF)
        val source = TestSupport.SharedFolder(docs)
        phone.node.browseSource = source
        refused({ pc.node.listRemote(phone.identity.pin, "") }, Reasons.BROWSE_OFF)

        source.open = true
        val listing = pc.node.listRemote(phone.identity.pin, "")
        assertEquals(listOf("notes.txt", "sub"), listing.entries.map { it.name })
        assertTrue(listing.entries[1].dir)
        refused({ pc.node.listRemote(phone.identity.pin, "../..") }, Reasons.NOT_FOUND)

        // The PC asks for a file: it arrives through the normal verified transfer, without approval on the PC.
        val before = pc.host.approvals
        val id = pc.node.requestFile(phone.identity.pin, "notes.txt")
        assertEquals(32, id.length)
        waitUntil { pc.node.transfers().any { it.direction == TransferDirection.INCOMING && it.state == TransferState.DONE } }
        assertEquals(before, pc.host.approvals)
        assertEquals("hello from the phone", File(pc.inbox, "notes.txt").readText())

        // Turning it off stops the very next request.
        source.open = false
        refused({ pc.node.requestFile(phone.identity.pin, "notes.txt") }, Reasons.BROWSE_OFF)
        pc.node.shutdown(); phone.node.shutdown()
    }
}
