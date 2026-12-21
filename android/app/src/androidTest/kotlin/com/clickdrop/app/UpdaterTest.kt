package com.clickdrop.app

import androidx.core.content.FileProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File

/** The parts of "Check for updates" that don't need the internet. */
@RunWith(AndroidJUnit4::class)
class UpdaterTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext

    @Test
    fun versionsCompareAsNumbers() {
        assertTrue(Updater.isNewer("v1.10.0", "1.9.2"))
        assertFalse(Updater.isNewer("1.3.0", "1.3.0"))
        assertFalse(Updater.isNewer("v1.2.9", "1.3.0"))
    }

    @Test
    fun theInstalledAppHasTheSameSignerAsItself() {
        val copy = File(context.cacheDir, "update").apply { mkdirs() }.resolve("self.apk")
        File(context.applicationInfo.sourceDir).copyTo(copy, overwrite = true)
        assertEquals(true, Updater.sameSigner(context, copy))
        // The installer can be handed the checked file.
        val uri = FileProvider.getUriForFile(context, context.packageName + ".files", copy)
        assertEquals("content", uri.scheme)
        Updater.clear(context)
        assertFalse(copy.exists())
    }
}
