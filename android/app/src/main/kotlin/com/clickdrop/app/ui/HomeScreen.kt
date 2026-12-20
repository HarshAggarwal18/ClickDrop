package com.clickdrop.app.ui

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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.ClickDropService
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.app.Reach
import com.clickdrop.core.FileCategory
import com.clickdrop.core.FileState
import com.clickdrop.core.Reasons
import com.clickdrop.core.TransferDirection
import com.clickdrop.core.TransferSnapshot
import com.clickdrop.core.TransferState
import kotlinx.coroutines.delay

@Composable
fun HomeScreen(engine: Engine, padding: PaddingValues, onSend: () -> Unit, onSendMedia: () -> Unit, onPair: () -> Unit) {
    val devices by engine.devices.collectAsState()
    val transfers by engine.transfers.collectAsState()
    val reach by engine.reach.collectAsState()
    val paused by engine.paused.collectAsState()
    val error by engine.startError.collectAsState()
    val target = remember(devices) { engine.target() }
    val context = LocalContext.current
    val p = LocalPalette.current

    LaunchedEffect(target?.pin, paused) {
        while (target != null && !paused) {
            engine.checkReachable()
            delay(30_000)
        }
    }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 20.dp)) {
        item { LargeTitle("ClickDrop") }
        if (!paused && error != null) {
            item {
                Card(Modifier.padding(top = 4.dp, bottom = 10.dp), PaddingValues(14.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Warning, null, tint = p.dangerText, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(10.dp))
                        Text(error!!, Modifier.weight(1f), fontSize = 14.sp)
                    }
                }
            }
        }

        // Hero: Zippy, one sentence about the PC, and how the link is right now.
        item {
            data class Hero(val mood: Mood, val title: String, val detail: String, val chip: Triple<Color, String, Boolean>?)
            val hero = when {
                target == null -> Hero(Mood.WAVE, "Pair with your PC", "Scan one code shown by ClickDrop on your PC. You only do this once.", null)
                paused -> Hero(Mood.SLEEP, "ClickDrop is paused", "Nothing can connect, send or receive until you resume.", Triple(Amber, "Paused", false))
                reach == Reach.REACHABLE -> Hero(Mood.HERO, "${target.name} is ready", arrival(target.autoReceive), Triple(CapTeal, "Connected on your network", true))
                reach == Reach.UNREACHABLE -> Hero(Mood.OFFLINE, "Can't reach ${target.name}",
                    "Check that both are on the same Wi-Fi or hotspot, and that ClickDrop is running on the PC.", Triple(Amber, "Not reachable", false))
                reach == Reach.CHECKING -> Hero(Mood.SEARCH, "Looking for ${target.name}…", arrival(target.autoReceive), Triple(p.secondary, "Checking", false))
                else -> Hero(Mood.HERO, "${target.name} is ready", arrival(target.autoReceive), Triple(p.secondary, "Last seen ${Format.ago(target.lastSeen)}", false))
            }
            Card(padding = PaddingValues(start = 20.dp, end = 20.dp, top = 18.dp, bottom = 22.dp), radius = 22.dp) {
                Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                    Mascot(hero.mood, 132.dp, description = "Zippy, the ClickDrop mascot")
                    Spacer(Modifier.height(10.dp))
                    Text(hero.title, fontSize = 24.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.4).sp, textAlign = TextAlign.Center)
                    Spacer(Modifier.height(4.dp))
                    Secondary(hero.detail, center = true)
                    hero.chip?.let { (color, text, live) ->
                        Spacer(Modifier.height(14.dp))
                        StatusChip(color, text, live)
                    }
                }
            }
        }

        item {
            Spacer(Modifier.height(14.dp))
            when {
                target == null -> PrimaryButton("Pair with PC", icon = Icons.Qr, onClick = onPair)
                paused -> PrimaryButton("Resume") { engine.resume(); ClickDropService.start(context) }
                else -> Row(verticalAlignment = Alignment.CenterVertically) {
                    PrimaryButton("Send files", Modifier.weight(1f), icon = Icons.Up, onClick = onSend)
                    Spacer(Modifier.width(10.dp))
                    RoundButton(Icons.Photos, "Send photos and videos", onSendMedia)
                }
            }
            if (target != null && !paused) {
                Secondary("Or from any app: Share → ClickDrop.", Modifier.fillMaxWidth().padding(top = 10.dp), center = true, size = 13)
            }
        }

        item {
            SectionTitle("Recent") {
                if (transfers.any { it.isFinished }) QuietButton("Clear") { engine.clearFinished() }
            }
        }
        if (transfers.isEmpty()) {
            item { Secondary("Nothing sent or received yet. Files you move show up here, verified.", Modifier.padding(horizontal = 4.dp)) }
        } else {
            item {
                Group {
                    transfers.forEachIndexed { i, s ->
                        if (i > 0) InsetDivider()
                        TransferRow(s, engine)
                    }
                }
            }
        }
    }
}

private fun arrival(autoReceive: Boolean) =
    if (autoReceive) "Its files arrive without asking · Encrypted" else "You approve its files first · Encrypted"

@Composable
private fun TransferRow(s: TransferSnapshot, engine: Engine) {
    val p = LocalPalette.current
    val outgoing = s.direction == TransferDirection.OUTGOING
    val names = s.files.map { it.name }
    val category = commonCategory(names)
    val first = names.firstOrNull() ?: "Files"
    val title = when {
        names.size <= 1 -> first
        category == FileCategory.IMAGE -> "${names.size} photos"
        category == FileCategory.VIDEO -> "${names.size} videos"
        category == FileCategory.DOCUMENT -> "${names.size} documents"
        else -> "$first and ${names.size - 1} more"
    }
    val held = s.files.count { it.held }
    val where = (if (outgoing) "To " else "From ") + s.peerName

    ListRow(
        tileFor(category),
        title,
        subtitle = {
            if (!s.isFinished) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val moving = s.state == TransferState.TRANSFERRING && s.totalBytes > 0
                    Bar(if (moving) (s.bytesDone.toFloat() / s.totalBytes).coerceIn(0f, 1f) else null, Modifier.weight(1f))
                    Spacer(Modifier.width(8.dp))
                    Secondary(activeText(s), size = 12, maxLines = 1)
                }
            } else {
                val detail = when (s.state) {
                    TransferState.DONE -> "$where · ${Format.bytes(s.totalBytes)} · ${Format.ago(s.started)}"
                    TransferState.CANCELED -> "$where · ${Format.ago(s.started)}"
                    TransferState.PARTLY_DONE -> "${s.files.count { it.state == FileState.DONE }} of ${s.files.size} arrived · " +
                        Reasons.describe(s.files.firstOrNull { it.reason != null }?.reason)
                    else -> Reasons.describe(s.error)
                }
                Secondary(detail, size = 13, maxLines = 2)
            }
        },
        trailing = {
            when {
                !s.isFinished -> IconButton(onClick = { engine.cancel(s.id) }) { Icon(Icons.Close, "Cancel", Modifier.size(16.dp)) }
                s.state == TransferState.DONE && held > 0 -> Badge("$held to check", p.amberText)
                s.state == TransferState.DONE -> Badge("Verified", p.verifiedText)
                outgoing -> IconButton(onClick = { engine.retry(s.id) }) { Icon(Icons.Retry, "Try again", Modifier.size(18.dp), tint = p.amberText) }
                s.state == TransferState.CANCELED -> Badge("Canceled", p.secondary)
                else -> Badge("Didn't arrive", p.dangerText)
            }
        },
    )
}

private fun activeText(s: TransferSnapshot): String {
    val outgoing = s.direction == TransferDirection.OUTGOING
    return when (s.state) {
        TransferState.CONNECTING -> "Connecting…"
        TransferState.WAITING_FOR_APPROVAL -> if (outgoing) "Waiting for the PC" else "Waiting for you"
        else -> s.secondsLeft?.let { Format.duration(it) + " left" }
            ?: if (s.totalBytes > 0) "${(100 * s.bytesDone / s.totalBytes)}%" else Format.bytes(s.bytesDone)
    }
}
