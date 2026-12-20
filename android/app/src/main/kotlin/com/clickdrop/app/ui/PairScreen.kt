package com.clickdrop.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.Engine
import com.clickdrop.app.PairState

@Composable
fun PairScreen(engine: Engine, padding: PaddingValues, canClose: Boolean, onScan: () -> Unit, onClose: () -> Unit, onPaired: () -> Unit) {
    val state by engine.pairState.collectAsState()
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState())
            .padding(start = 24.dp, end = 24.dp, top = padding.calculateTopPadding() + 40.dp, bottom = padding.calculateBottomPadding() + 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(0.dp),
    ) {
        when (val s = state) {
            PairState.Idle -> {
                Glyph(Icons.Qr, 76.dp, gradient = true)
                Title("Pair with your PC")
                Secondary("You do this once. After that, files go back and forth without opening anything.", center = true)
                Spacer(Modifier.height(26.dp))
                Card {
                    Step("1", "On your PC, open ClickDrop and choose “Pair a phone”.")
                    Spacer(Modifier.height(12.dp))
                    Step("2", "Scan the code it shows, then check that both screens show the same six digits.")
                }
                Spacer(Modifier.height(24.dp))
                PrimaryButton("Scan code", onClick = onScan)
                Spacer(Modifier.height(12.dp))
                Secondary("Both devices need the same Wi-Fi, a cable to the same router, or this phone's hotspot. No account, no internet.", center = true, size = 13)
                if (canClose) QuietButton("Not now", Modifier.padding(top = 8.dp), onClick = onClose)
            }
            PairState.Connecting -> Busy("Connecting securely…", "Checking that this is really your PC.")
            is PairState.Confirm -> {
                var autoReceive by remember { mutableStateOf(true) }
                Glyph(Icons.Lock, 64.dp, gradient = true)
                Title("Do the codes match?")
                Secondary("Check that “${s.pcName}” shows the same number.", center = true)
                Spacer(Modifier.height(22.dp))
                Card(padding = PaddingValues(vertical = 26.dp)) {
                    Text(s.code.chunked(3).joinToString(" "), Modifier.fillMaxWidth(), fontSize = 46.sp, fontWeight = FontWeight.SemiBold,
                        textAlign = androidx.compose.ui.text.style.TextAlign.Center, letterSpacing = 2.sp)
                }
                Spacer(Modifier.height(8.dp))
                Secondary("If they're different, someone else may be trying to connect. Choose “They don't match”.", center = true, size = 13)
                Spacer(Modifier.height(16.dp))
                Card {
                    SwitchRow("Receive without asking", "Files from this PC go straight to your Inbox. Nothing opens by itself.", autoReceive) { autoReceive = it }
                }
                Spacer(Modifier.height(22.dp))
                PrimaryButton("Codes match") { engine.confirmCode(true, autoReceive) }
                QuietButton("They don't match", Modifier.padding(top = 8.dp), color = Danger) { engine.confirmCode(false, false) }
            }
            PairState.Waiting -> Busy("Confirm on your PC", "Click “Codes match” on your PC to finish.")
            is PairState.Done -> {
                Glyph(Icons.Check, 76.dp, gradient = true)
                Title("Paired with ${s.device.name}")
                Secondary("Share → ClickDrop sends to your PC. Files from your PC arrive in the Inbox, checked and unopened.", center = true)
                Spacer(Modifier.height(28.dp))
                PrimaryButton("Done", onClick = onPaired)
            }
            is PairState.Failed -> {
                Glyph(Icons.Warning, 76.dp, tint = Warning)
                Title("Pairing didn't finish")
                Secondary(s.message + " Nothing was saved.", center = true)
                Spacer(Modifier.height(28.dp))
                PrimaryButton("Scan again", onClick = onScan)
                QuietButton(if (canClose) "Cancel" else "Back", Modifier.padding(top = 8.dp)) { engine.cancelPairing(); if (canClose) onClose() }
            }
        }
    }
}

@Composable
private fun Title(text: String) {
    Spacer(Modifier.height(20.dp))
    Text(text, fontSize = 26.sp, fontWeight = FontWeight.Bold, textAlign = androidx.compose.ui.text.style.TextAlign.Center)
    Spacer(Modifier.height(8.dp))
}

@Composable
private fun Step(n: String, text: String) {
    androidx.compose.foundation.layout.Row(verticalAlignment = Alignment.Top) {
        Text(n, fontWeight = FontWeight.Bold, color = Teal, fontSize = 16.sp, modifier = Modifier.size(24.dp))
        Text(text, fontSize = 15.sp, lineHeight = 21.sp)
    }
}

@Composable
private fun Busy(title: String, detail: String) {
    Spacer(Modifier.height(60.dp))
    CircularProgressIndicator(color = Teal, strokeWidth = 3.dp, modifier = Modifier.size(44.dp))
    Title(title)
    Secondary(detail, center = true)
}
