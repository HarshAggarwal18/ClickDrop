package com.clickdrop.app

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material3.Text
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.IntentCompat
import com.clickdrop.app.ui.Card
import com.clickdrop.app.ui.ClickDropTheme
import com.clickdrop.app.ui.Glyph
import com.clickdrop.app.ui.Icons
import com.clickdrop.app.ui.QuietButton
import com.clickdrop.app.ui.Secondary
import com.clickdrop.core.ClipRules
import com.clickdrop.core.TrustedDevice

/** Share → ClickDrop (files, text or a link) and Send to PC (selected text). With one paired PC it sends at once. */
class ShareActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val uris = sharedUris(intent)
        val text = if (uris.isEmpty()) sharedText(intent) else null
        if (uris.isEmpty() && text == null) {
            toast("There's nothing ClickDrop can send here.")
            finish()
            return
        }
        val devices = engine.trust.all()
        when {
            devices.isEmpty() -> {
                toast("Pair ClickDrop with your PC first.")
                startActivity(Intent(this, MainActivity::class.java))
                finish()
            }
            devices.size == 1 -> send(uris, text, devices[0])
            else -> setContent {
                ClickDropTheme {
                    Box(Modifier.fillMaxSize().clickable { finish() }.padding(20.dp), contentAlignment = Alignment.BottomCenter) {
                        Card(Modifier.clickable(enabled = false) {}) {
                            Text(if (text != null) "Send ${if (ClipRules.isLink(text)) "link" else "text"} to" else "Send ${Format.files(uris.size)} to", fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
                            Spacer(Modifier.height(12.dp))
                            for (d in devices.sortedByDescending { it.lastSeen ?: it.pairedAt }) {
                                Row(Modifier.fillMaxWidth().clickable { send(uris, text, d) }.padding(vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                                    Glyph(Icons.Laptop, 40.dp)
                                    Spacer(Modifier.width(12.dp))
                                    Text(d.name, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                                    Secondary(Format.ago(d.lastSeen), size = 12)
                                }
                            }
                            QuietButton("Cancel", Modifier.align(Alignment.End)) { finish() }
                        }
                    }
                }
            }
        }
    }

    private fun send(uris: List<Uri>, text: String?, device: TrustedDevice) {
        if (text != null) {
            val app = applicationContext
            engine.shareClip(PhoneClip.Text(text), device.pin) { _, message -> ClipSendActivity.toast(app, message) }
            finish()
            return
        }
        try {
            ClickDropService.send(this, uris, device.pin)
            toast("Sending ${Format.files(uris.size)} to ${device.name}")
        } catch (e: Exception) {
            toast("Couldn't start sending: ${e.message}")
        }
        finish()
    }

    private fun toast(text: String) = Toast.makeText(applicationContext, text, Toast.LENGTH_SHORT).show()

    /**
     * Shared text or a link (Share → ClickDrop), or text picked from the selection menu (Send to PC).
     * When an app shares "Look at this https://…", only the link is sent, so the PC can offer to open it.
     */
    private fun sharedText(intent: Intent): String? {
        val raw = when (intent.action) {
            Intent.ACTION_PROCESS_TEXT -> intent.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)
            Intent.ACTION_SEND -> intent.getCharSequenceExtra(Intent.EXTRA_TEXT)
            else -> null
        }?.toString()?.takeIf { it.isNotBlank() } ?: return null
        if (intent.action == Intent.ACTION_SEND && !ClipRules.isLink(raw)) {
            val links = raw.split(Regex("\\s+")).filter { ClipRules.isLink(it) }
            if (links.size == 1 && raw.length <= 300) return links[0]
        }
        return raw
    }

    private fun sharedUris(intent: Intent): List<Uri> {
        val out = LinkedHashSet<Uri>()
        when (intent.action) {
            Intent.ACTION_SEND -> IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java)?.let { out.add(it) }
            Intent.ACTION_SEND_MULTIPLE -> IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java)?.let { out.addAll(it) }
        }
        intent.clipData?.let { clip -> for (i in 0 until clip.itemCount) clip.getItemAt(i).uri?.let { out.add(it) } }
        // Only content links: a file:// path could point into ClickDrop's own private files.
        return out.filter { it.scheme == "content" && it.authority != "$packageName.files" }
    }
}
