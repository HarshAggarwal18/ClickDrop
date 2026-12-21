package com.clickdrop.app

import android.os.ParcelFileDescriptor
import androidx.lifecycle.Lifecycle
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/**
 * Turning on browsing asks for the fingerprint or screen lock. On 1.0 this crashed the app
 * (the fingerprint permission was missing). With a PIN set, the prompt must open, accept the
 * PIN, and report success, with the app still running.
 */
@RunWith(AndroidJUnit4::class)
class VerifyOwnerTest {
    private val inst = InstrumentationRegistry.getInstrumentation()

    private fun shell(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(inst.uiAutomation.executeShellCommand(command)).use { String(it.readBytes()) }

    @Test
    fun fingerprintPromptOpensAndAcceptsTheScreenPin() {
        shell("locksettings set-pin 1357")
        try {
            ActivityScenario.launch(MainActivity::class.java).use { scenario ->
                Thread.sleep(1500)
                val answered = CountDownLatch(1)
                var result: String? = "none"
                scenario.onActivity { it.verifyOwner("Let your PC browse this phone") { r -> result = r; answered.countDown() } }
                Thread.sleep(3000)
                shell("uiautomator dump /data/local/tmp/verify-ui.xml")
                val screen = shell("cat /data/local/tmp/verify-ui.xml")
                val texts = Regex("text=\"([^\"]+)\"").findAll(screen).map { it.groupValues[1] }.toList()
                // Unlock it the way a person would: type the screen PIN.
                shell("input text 1357")
                shell("input keyevent 66")
                assertTrue("The prompt never answered. On screen: $texts", answered.await(20, TimeUnit.SECONDS))
                assertEquals("Confirmed with the screen PIN (on screen was $texts)", null, result)
                Thread.sleep(500)
                assertEquals(Lifecycle.State.RESUMED, scenario.state)
            }
        } finally {
            shell("locksettings clear --old 1357")
        }
    }
}
