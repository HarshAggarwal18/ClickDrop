package com.clickdrop.app.ui

import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.app.Reach
import com.clickdrop.core.Reasons
import com.clickdrop.core.TransferDirection
import com.clickdrop.core.TransferSnapshot
import com.clickdrop.core.TransferState
import kotlinx.coroutines.delay

@Composable
fun HomeScreen(engine: Engine, padding: PaddingValues, onSend: () -> Unit, onPair: () -> Unit) {
    val devices by engine.devices.collectAsState()
    val transfers by engine.transfers.collectAsState()
    val reach by engine.reach.collectAsState()
    val paused by engine.paused.collectAsState()
    val error by engine.startError.collectAsState()
    val target = remember(devices) { engine.target() }
    val p = LocalPalette.current

    LaunchedEffect(target?.pin, paused) {
        while (target != null && !paused) {
            engine.checkReachable()
            delay(30_000)
        }
    }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 16.dp)) {
        item { LargeTitle("ClickDrop") }
        if (paused || error != null) {
            item {
                Card(Modifier.padding(top = 8.dp), PaddingValues(14.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Warning, null, tint = Warning, modifier = Modifier.size(20.dp))
                        Spacer(Modifier.width(10.dp))
                        Text(if (paused) "Paused. Nothing can connect until you resume." else error!!, Modifier.weight(1f), fontSize = 14.sp)
                        if (paused) QuietButton("Resume") { engine.resume() }
                    }
                }
            }
        }
        item {
            Spacer(Modifier.height(10.dp))
            if (target == null) {
                Card {
                    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                        Glyph(Icons.Qr, 64.dp, gradient = true)
                        Spacer(Modifier.height(14.dp))
                        Text("Pair with your PC", fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
                        Spacer(Modifier.height(6.dp))
                        Secondary("Scan one code shown by ClickDrop on your PC. You do this once.", center = true)
                        Spacer(Modifier.height(16.dp))
                        PrimaryButton("Pair with PC", onClick = onPair)
                    }
                }
            } else {
                Card {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Glyph(Icons.Laptop, 54.dp, gradient = true)
                        Spacer(Modifier.width(14.dp))
                        Column(Modifier.weight(1f)) {
                            Text(target.name, fontSize = 20.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Spacer(Modifier.height(3.dp))
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                val (color, text) = when {
                                    paused -> Warning to "Paused"
                                    reach == Reach.REACHABLE -> Success to "Connected · encrypted"
                                    reach == Reach.UNREACHABLE -> Warning to "Not reachable · same Wi-Fi? PC on?"
                                    reach == Reach.CHECKING -> p.secondary to "Looking for it…"
                                    else -> p.secondary to "Last seen ${Format.ago(target.lastSeen)}"
                                }
                                Dot(color)
                                Spacer(Modifier.width(6.dp))
                                Secondary(text, size = 13)
                            }
                        }
                    }
                    Spacer(Modifier.height(18.dp))
                    PrimaryButton("Send files", enabled = !paused, onClick = onSend)
                    Spacer(Modifier.height(10.dp))
                    Secondary("Or from any app: Share → ClickDrop. Files from ${target.name} arrive in your Inbox.", size = 13)
                }
            }
        }
        item {
            Row(verticalAlignment = Alignment.Bottom) {
                Column(Modifier.weight(1f)) { SectionLabel("Recent") }
                if (transfers.any { it.isFinished }) QuietButton("Clear") { engine.clearFinished() }
            }
        }
        if (transfers.isEmpty()) {
            item { Secondary("Nothing sent or received yet.", Modifier.padding(start = 6.dp)) }
        }
        items(transfers, key = { it.id }) { s -> TransferRow(s, engine) }
    }
}

@Composable
private fun TransferRow(s: TransferSnapshot, engine: Engine) {
    val outgoing = s.direction == TransferDirection.OUTGOING
    val first = s.files.firstOrNull()?.name ?: "Files"
    val title = if (s.files.size <= 1) first else "$first and ${s.files.size - 1} more"
    val failed = s.state == TransferState.FAILED || s.state == TransferState.DECLINED
    Card(Modifier.padding(bottom = 10.dp), PaddingValues(14.dp)) {
        Row(verticalAlignment = Alignment.Top) {
            Glyph(if (outgoing) Icons.Up else Icons.Down, 38.dp)
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(title, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(statusOf(s), fontSize = 13.sp, color = if (failed) Danger else LocalPalette.current.text)
                Secondary((if (outgoing) "To " else "From ") + s.peerName + " · " + Format.files(s.files.size) +
                    (if (s.totalBytes >= 0) " · " + Format.bytes(s.totalBytes) else "") + " · " + Format.time(s.started), size = 12)
                if (!s.isFinished) {
                    Spacer(Modifier.height(6.dp))
                    Bar(if (s.state == TransferState.TRANSFERRING && s.totalBytes > 0) (s.bytesDone.toFloat() / s.totalBytes).coerceIn(0f, 1f) else null)
                }
            }
            if (!s.isFinished) {
                IconButton(onClick = { engine.cancel(s.id) }) { Icon(Icons.Close, "Cancel", Modifier.size(18.dp)) }
            } else if (outgoing && s.state != TransferState.DONE) {
                IconButton(onClick = { engine.retry(s.id) }) { Icon(Icons.Retry, "Try again", Modifier.size(18.dp), tint = Teal) }
            }
        }
    }
}

private fun statusOf(s: TransferSnapshot): String {
    val outgoing = s.direction == TransferDirection.OUTGOING
    return when (s.state) {
        TransferState.CONNECTING -> "Connecting…"
        TransferState.WAITING_FOR_APPROVAL -> if (outgoing) "Waiting for the PC to accept" else "Waiting for you to accept"
        TransferState.TRANSFERRING -> "${Format.bytes(s.bytesDone)} of ${Format.bytes(s.totalBytes)} · ${Format.speed(s.bytesPerSecond)}" +
            (s.secondsLeft?.let { " · ${Format.duration(it)} left" } ?: "")
        TransferState.DONE -> if (outgoing) "Sent and verified" else {
            val held = s.files.count { it.held }
            if (held > 0) "In your Inbox · $held to check before opening" else "In your Inbox · verified"
        }
        TransferState.PARTLY_DONE -> "${s.files.count { it.state == com.clickdrop.core.FileState.DONE }} of ${s.files.size} arrived · " +
            Reasons.describe(s.files.firstOrNull { it.reason != null }?.reason)
        TransferState.CANCELED -> "Canceled"
        TransferState.DECLINED, TransferState.FAILED -> Reasons.describe(s.error)
    }
}

