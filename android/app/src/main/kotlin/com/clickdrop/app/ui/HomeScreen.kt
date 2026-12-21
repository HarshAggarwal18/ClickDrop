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
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.widget.Toast
import com.clickdrop.app.ClickDropService
import com.clickdrop.app.ClipSendActivity
import com.clickdrop.app.PhoneClipboard
import com.clickdrop.core.ClipItem
import com.clickdrop.core.ClipKind
import com.clickdrop.core.ClipRules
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
fun HomeScreen(engine: Engine, padding: PaddingValues, onSend: () -> Unit, onSendMedia: () -> Unit, onSendFolder: () -> Unit, onPair: () -> Unit,
               onHistory: () -> Unit = {}, onBrowse: () -> Unit = {}) {
    val devices by engine.devices.collectAsState()
    val sharingState by engine.sharing.state.collectAsState()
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
                reach == Reach.REACHABLE -> Hero(Mood.HERO, "${target.name} is ready", arrival(target.autoReceive), Triple(CapTeal, "Connected · Encrypted", true))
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
                    Spacer(Modifier.width(10.dp))
                    RoundButton(Icons.Folder, "Send a folder", onSendFolder)
                }
            }
            if (target != null && !paused) {
                Secondary("Or from any app: Share → ClickDrop.", Modifier.fillMaxWidth().padding(top = 10.dp), center = true, size = 13)
                QuietButton("Browse ${target.name}", Modifier.fillMaxWidth(), onClick = onBrowse)
            }
            sharingState?.let { s ->
                Spacer(Modifier.height(12.dp))
                Card(padding = PaddingValues(horizontal = 16.dp, vertical = 12.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Dot(Verified, halo = true)
                        Spacer(Modifier.width(12.dp))
                        Text("${s.deviceName} can browse your shared folders until " +
                            java.text.DateFormat.getTimeInstance(java.text.DateFormat.SHORT).format(java.util.Date(s.until)) + ".",
                            fontSize = 14.sp, modifier = Modifier.weight(1f))
                        QuietButton("Turn off") { engine.sharing.turnOff() }
                    }
                }
            }
        }

        if (target != null) {
            item {
                SectionTitle("Clipboard") {
                    if (!paused) QuietButton("Send copied") {
                        val app = context.applicationContext
                        engine.shareClip(PhoneClipboard.read(context)) { _, message -> ClipSendActivity.toast(app, message) }
                    }
                }
                ClipCard(engine, paused)
            }
        }

        item {
            SectionTitle("Recent") {
                if (transfers.any { it.isFinished }) QuietButton("Clear") { engine.clearFinished() }
                QuietButton("History", onClick = onHistory)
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

@Composable
private fun ClipCard(engine: Engine, paused: Boolean) {
    val latest by engine.clip.collectAsState()
    val history by engine.clipHistory.collectAsState()
    val context = LocalContext.current
    val p = LocalPalette.current
    // Re-checks expiry while the screen is open, so an old item disappears on time.
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(latest) { while (true) { now = System.currentTimeMillis(); delay(15_000) } }
    val live = latest?.takeIf { now - it.receivedAt <= engine.clipMinutes * 60_000L }

    Group {
        if (live != null) {
            ClipRow(live, engine, context, newest = true)
        } else {
            Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.Top) {
                Tile(TileLook(Icons.Clipboard, p.neutralTint, p.neutralInk))
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text(if (latest != null) "The last item expired" else "Copy on one, paste on the other",
                        fontWeight = FontWeight.Medium, fontSize = 15.sp)
                    Spacer(Modifier.height(3.dp))
                    Secondary(
                        if (paused) "Resume ClickDrop to share copied items."
                        else "On the PC, select text and press Ctrl+Shift+C: it lands on this phone's clipboard. From this phone: select text → Send to PC, " +
                            "Share → ClickDrop, or copy, then tap Send copied. It lands on the PC's clipboard: paste with Ctrl+V.",
                        size = 13,
                    )
                }
            }
        }
        val older = history.filter { it !== live }
        for (item in older.take(5)) {
            InsetDivider()
            ClipRow(item, engine, context, newest = false)
        }
    }
}

@Composable
private fun ClipRow(item: ClipItem, engine: Engine, context: android.content.Context, newest: Boolean) {
    val p = LocalPalette.current
    val look = when (item.kind) {
        ClipKind.LINK -> TileLook(Icons.Link, p.videoTint, p.videoInk)
        ClipKind.IMAGE -> TileLook(Icons.Image, p.photoTint, p.photoInk)
        ClipKind.TEXT -> TileLook(Icons.Clipboard, p.docTint, p.docInk)
    }
    val title = when (item.kind) {
        ClipKind.LINK -> Format.describeLink(item.text ?: "")
        ClipKind.IMAGE -> "Image · ${Format.bytes((item.image?.size ?: 0).toLong())}"
        ClipKind.TEXT -> Format.preview(item.text ?: "", 60)
    }
    ListRow(
        look, title,
        subtitle = { Secondary("From ${item.fromName} · ${Format.ago(item.receivedAt)}", size = 12, maxLines = 1) },
        trailing = {
            if (item.kind == ClipKind.LINK && newest && ClipRules.isLink(item.text)) {
                PillButton("Open") {
                    runCatching {
                        context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(item.text!!.trim())).addCategory(Intent.CATEGORY_BROWSABLE))
                    }
                }
                Spacer(Modifier.width(6.dp))
            }
            PillButton("Copy") {
                engine.copy(item)
                if (Build.VERSION.SDK_INT < 33) Toast.makeText(context, "Copied", Toast.LENGTH_SHORT).show()
            }
        },
    )
}

private fun arrival(autoReceive: Boolean) =
    if (autoReceive) "Its files arrive without asking" else "You approve its files first"

@Composable
internal fun TransferRow(s: TransferSnapshot, engine: Engine, fromHistory: Boolean = false) {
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
                !s.isFinished -> QuietButton("Cancel", color = p.dangerText) { engine.cancel(s.id) }
                s.state == TransferState.DONE && held > 0 -> Badge("$held to check", p.amberText)
                s.state == TransferState.DONE -> Badge("Verified", p.verifiedText)
                s.state == TransferState.CANCELED -> Badge("Canceled", p.secondary)
                outgoing && !fromHistory -> IconButton(onClick = { engine.retry(s.id) }) { Icon(Icons.Retry, "Try again", Modifier.size(18.dp), tint = p.amberText) }
                outgoing -> Badge("Not sent", p.dangerText)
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
