package com.clickdrop.core

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files

class FolderTest {
    private val root: File = Files.createTempDirectory("clickdrop-folder").toFile()

    @After
    fun cleanUp() { root.deleteRecursively() }

    @Test
    fun foldersKeepTheirShapeStayInsideAndNeverMerge() {
        val pc = TestSupport.Device(root, "OMEN", ProtocolInfo.KIND_WINDOWS)
        val phone = TestSupport.Device(root, "Galaxy")
        pc.node.createInvite(120_000, listOf("127.0.0.1")).let { invite ->
            phone.node.pair(invite) { _, _, _ -> PairingDecision(true) }
        }
        waitUntil { pc.node.trust.isTrusted(phone.identity.pin) }
        val src = File(pc.folder, "src").apply { mkdirs() }
        val a = File(src, "a.txt").apply { writeText("a") }
        val b = File(src, "b.txt").apply { writeText("b") }
        val evil = File(src, "evil.txt").apply { writeText("x") }
        val files = listOf(
            OutgoingFile.fromFile(a, "Trip"),
            OutgoingFile.fromFile(b, "Trip/Day 1/Raw"),
            OutgoingFile.fromFile(evil, "../../..\\outside/./.incoming"),
        )
        assertEquals(TransferState.DONE, pc.node.send(phone.identity.pin, files).state)
        assertEquals("a", File(phone.inbox, "Trip/a.txt").readText())
        assertEquals("b", File(phone.inbox, "Trip/Day 1/Raw/b.txt").readText())
        assertTrue(File(phone.inbox, "outside/_incoming/evil.txt").isFile)
        assertTrue(phone.inbox.walkTopDown().filter { it.isFile }.all { it.canonicalPath.startsWith(phone.inbox.canonicalPath) })

        assertEquals(TransferState.DONE, pc.node.send(phone.identity.pin, files.take(1)).state)
        assertTrue(File(phone.inbox, "Trip (1)/a.txt").isFile)
        pc.node.shutdown(); phone.node.shutdown()
    }
}
