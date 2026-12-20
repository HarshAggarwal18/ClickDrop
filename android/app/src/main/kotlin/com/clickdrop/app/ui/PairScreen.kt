package com.clickdrop.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.Engine
import com.clickdrop.app.PairState

@Composable
fun PairScreen(engine: Engine, padding: PaddingValues, canClose: Boolean, onScan: () -> Unit, onClose: () -> Unit, onPaired: () -> Unit) {
    val state by engine.pairState.collectAsState()
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState())
            .padding(start = 24.dp, end = 24.dp, top = padding.calculateTopPadding() + 28.dp, bottom = padding.calculateBottomPadding() + 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        when (val s = state) {
            PairState.Idle -> {
                Mascot(Mood.WAVE, 176.dp, description = "Zippy waving hello")
                Title("Pair with your PC")
                Secondary("You do this once. After that, files go back and forth without opening anything.", center = true)
                Spacer(Modifier.height(24.dp))
                Card(padding = PaddingValues(18.dp)) {
                    Step(1, "Open ClickDrop on your PC", "Choose “Pair a phone” to show a code.", filled = true)
                    Spacer(Modifier.height(16.dp))
                    Step(2, "Scan and compare", "Both screens show the same six digits. Confirm on each.", accent = true)
                    Spacer(Modifier.height(16.dp))
                    Step(3, "Done for good", "They find each other on their own from now on.")
                }
                Spacer(Modifier.height(24.dp))
                PrimaryButton("Scan code", icon = Icons.Qr, onClick = onScan)
                Spacer(Modifier.height(14.dp))
                Secondary("Same Wi-Fi, a cable to the same router, or this phone's hotspot. No account and no internet needed.", center = true, size = 13)
                if (canClose) QuietButton("Not now", Modifier.padding(top = 6.dp), onClick = onClose)
            }
            PairState.Connecting -> Busy(Mood.SEARCH, "Connecting securely…", "Checking that this is really your PC.")
            is PairState.Confirm -> {
                var autoReceive by remember { mutableStateOf(true) }
                Mascot(Mood.SCAN, 132.dp, description = "Zippy checking a phone")
                Title("Check the code")
                Secondary("“${s.pcName}” should show the same six digits.", center = true)
                Spacer(Modifier.height(22.dp))
                val code = s.code.chunked(3).joinToString(" ")
                Text(code, Modifier.fillMaxWidth().semantics { contentDescription = "Code " + s.code.toList().joinToString(" ") },
                    fontSize = 48.sp, fontWeight = FontWeight.Bold, textAlign = TextAlign.Center, letterSpacing = 3.sp)
                Spacer(Modifier.height(6.dp))
                Secondary("Different numbers mean someone else may be trying to connect.", center = true, size = 13)
                Spacer(Modifier.height(20.dp))
                Card {
                    SwitchRow("Receive without asking", "Files from this PC go straight to your Inbox. App installers are always refused, and nothing opens by itself.",
                        autoReceive) { autoReceive = it }
                }
                Spacer(Modifier.height(24.dp))
                PrimaryButton("Codes match") { engine.confirmCode(true, autoReceive) }
                QuietButton("They're different", Modifier.padding(top = 6.dp), color = LocalPalette.current.dangerText) { engine.confirmCode(false, false) }
            }
            PairState.Waiting -> Busy(Mood.SEARCH, "Confirm on your PC", "Click “Codes match” on your PC to finish.")
            is PairState.Done -> {
                Spacer(Modifier.height(24.dp))
                Mascot(Mood.PAIRED, 200.dp, description = "Zippy giving two thumbs up")
                Title("Paired with ${s.device.name}")
                Secondary("Share → ClickDrop sends to your PC. Files from your PC arrive in the Inbox, checked and unopened.", center = true)
                Spacer(Modifier.height(30.dp))
                PrimaryButton("Done", onClick = onPaired)
            }
            is PairState.Failed -> {
                Spacer(Modifier.height(24.dp))
                Mascot(Mood.OFFLINE, 190.dp, description = "Zippy holding an unplugged cable")
                Title("Pairing didn't finish")
                Secondary(s.message + " Nothing was saved.", center = true)
                Spacer(Modifier.height(30.dp))
                PrimaryButton("Scan again", icon = Icons.Qr, onClick = onScan)
                QuietButton(if (canClose) "Cancel" else "Back", Modifier.padding(top = 6.dp)) { engine.cancelPairing(); if (canClose) onClose() }
            }
        }
    }
}

@Composable
private fun Title(text: String) {
    Spacer(Modifier.height(18.dp))
    Text(text, fontSize = 28.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.6).sp, textAlign = TextAlign.Center, lineHeight = 33.sp)
    Spacer(Modifier.height(8.dp))
}

@Composable
private fun Step(n: Int, title: String, detail: String, filled: Boolean = false, accent: Boolean = false) {
    val p = LocalPalette.current
    Row(verticalAlignment = Alignment.Top) {
        val (bg, fg) = when {
            filled -> p.text to p.card
            accent -> Amber to Ink
            else -> Color.Transparent to p.text
        }
        Box(
            Modifier.size(28.dp).clip(CircleShape).background(bg)
                .then(if (!filled && !accent) Modifier.border(1.dp, p.text.copy(alpha = 0.18f), CircleShape) else Modifier),
            contentAlignment = Alignment.Center,
        ) {
            Text(n.toString(), color = fg, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
            Secondary(detail, size = 13)
        }
    }
}

@Composable
private fun Busy(mood: Mood, title: String, detail: String) {
    Spacer(Modifier.height(48.dp))
    Mascot(mood, 180.dp)
    Title(title)
    Secondary(detail, center = true)
    Spacer(Modifier.height(24.dp))
    LinearProgressIndicator(Modifier.width(140.dp).height(4.dp).clip(CircleShape), color = LocalPalette.current.text,
        trackColor = LocalPalette.current.track)
}
