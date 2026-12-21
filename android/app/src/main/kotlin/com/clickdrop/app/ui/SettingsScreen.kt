package com.clickdrop.app.ui

import android.annotation.SuppressLint
import android.content.Intent
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.BuildConfig
import kotlinx.coroutines.launch
import android.app.StatusBarManager
import android.content.ComponentName
import android.os.Build
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import com.clickdrop.app.ClickDropService
import com.clickdrop.app.ClipTileService
import com.clickdrop.app.R
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.core.CheckResult
import com.clickdrop.core.ConnectionReport
import com.clickdrop.core.TrustedDevice

@SuppressLint("BatteryLife")
@Composable
fun SettingsScreen(engine: Engine, padding: PaddingValues, onPair: () -> Unit) {
    val devices by engine.devices.collectAsState()
    val paused by engine.paused.collectAsState()
    val context = LocalContext.current
    val focus = LocalFocusManager.current
    var autoSave by remember { mutableStateOf(engine.autoSaveMedia) }
    var clipMinutes by remember { mutableStateOf(engine.clipMinutes) }
    var keepHistory by remember { mutableStateOf(engine.keepHistory) }
    var checking by remember { mutableStateOf<Pair<String, ConnectionReport?>?>(null) }
    var clipHistory by remember { mutableStateOf(engine.keepClipHistory) }
    var autoCopy by remember { mutableStateOf(engine.autoCopy) }
    var name by remember { mutableStateOf(engine.deviceName()) }
    var removing by remember { mutableStateOf<TrustedDevice?>(null) }
    val power = context.getSystemService(PowerManager::class.java)
    var unrestricted by remember { mutableStateOf(power?.isIgnoringBatteryOptimizations(context.packageName) == true) }
    val target = remember(devices) { engine.target() }

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState())
            .padding(start = 16.dp, end = 16.dp, top = padding.calculateTopPadding(), bottom = padding.calculateBottomPadding() + 24.dp),
    ) {
        LargeTitle("Settings")

        SectionLabel(if (devices.size > 1) "Your PCs" else "Your PC")
        for (d in devices) {
            Card(Modifier.padding(bottom = 10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Glyph(Icons.Laptop, 44.dp)
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f)) {
                        Text(d.name, fontWeight = FontWeight.SemiBold, fontSize = 17.sp)
                        Secondary("Paired ${Format.ago(d.pairedAt)} · last seen ${Format.ago(d.lastSeen)}", size = 12)
                    }
                }
                Hairline()
                SwitchRow("Receive without asking",
                    "Files from this PC go straight to your Inbox. App installers are always refused, and nothing opens by itself.",
                    d.autoReceive) { engine.setAutoReceive(d.pin, it) }
                Spacer(Modifier.height(8.dp))
                SwitchRow("Share copied items",
                    "Text and links only, sent on purpose with Ctrl+Shift+C or Send copied. This phone's clipboard is never read in the background.",
                    d.clipboard) { engine.setClipboardAllowed(d.pin, it) }
                Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("ID " + Format.shortId(d.pin), fontFamily = FontFamily.Monospace, fontSize = 12.sp,
                        color = LocalPalette.current.secondary, modifier = Modifier.weight(1f))
                    if (devices.size > 1 && target?.pin != d.pin) QuietButton("Send here") { engine.setTarget(d.pin) }
                    QuietButton("Check") {
                        checking = d.name to null
                        engine.checkConnection(d.pin) { r -> checking = d.name to r }
                    }
                    QuietButton("Remove", color = LocalPalette.current.dangerText) { removing = d }
                }
            }
        }
        if (devices.isEmpty()) Secondary("No PC paired.", Modifier.padding(start = 6.dp, bottom = 8.dp))
        QuietButton(if (devices.isEmpty()) "Pair with PC" else "Pair another PC", onClick = onPair)

        SectionLabel("Receiving")
        Card {
            SwitchRow("Save photos and videos automatically",
                "Off: they wait in the Inbox until you save them. Files that look unusual are never saved automatically.",
                autoSave) { autoSave = it; engine.autoSaveMedia = it }
        }

        SectionLabel("Copy and paste")
        Card {
            SwitchRow("Copy what my PC sends", "Text you send from the PC with Ctrl+Shift+C lands on this phone's clipboard, ready to paste. Off: tap Copy in the notification.", autoCopy) {
                autoCopy = it; engine.autoCopy = it
            }
            Hairline()
            Text("Send to your PC", fontWeight = FontWeight.Medium, fontSize = 16.sp)
            Spacer(Modifier.height(3.dp))
            Secondary("Select text and tap Send to PC in the menu that appears. Or copy anything, then tap Send copied in the ClickDrop notification or the Quick Settings tile. Android lets only your keyboard read the clipboard in the background, so one tap is needed.", size = 13)
            Hairline()
            Text("Forget shared items after", fontWeight = FontWeight.Medium, fontSize = 16.sp)
            Spacer(Modifier.height(10.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                for (m in listOf(1, 2, 5, 10)) {
                    val on = m == clipMinutes
                    Box(
                        Modifier.clip(RoundedCornerShape(16.dp))
                            .background(if (on) LocalPalette.current.text else LocalPalette.current.raised)
                            .clickable(role = Role.RadioButton) { clipMinutes = m; engine.clipMinutes = m }
                            .padding(horizontal = 14.dp, vertical = 7.dp),
                    ) { Text("$m min", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = if (on) LocalPalette.current.card else LocalPalette.current.text) }
                }
            }
            Spacer(Modifier.height(6.dp))
            Secondary("After that, Copy and Ctrl+Shift+V say it expired instead of pasting something old.", size = 13)
            Hairline()
            SwitchRow("Keep recent items", "Off by default. Text and links only, in memory until ClickDrop stops.", clipHistory) {
                clipHistory = it; engine.keepClipHistory = it
            }
            if (Build.VERSION.SDK_INT >= 33) {
                Hairline()
                Text("Send copied tile", fontWeight = FontWeight.Medium, fontSize = 16.sp)
                Spacer(Modifier.height(3.dp))
                Secondary("One tap in Quick Settings sends what you copied. You can also long-press the ClickDrop icon.", size = 13)
                QuietButton("Add to Quick Settings") {
                    context.getSystemService(StatusBarManager::class.java)?.requestAddTileService(
                        ComponentName(context, ClipTileService::class.java), "Send copied",
                        android.graphics.drawable.Icon.createWithResource(context, R.drawable.ic_tile_clip),
                        context.mainExecutor,
                    ) {}
                }
            }
        }

        SharingSection(engine)

        SectionLabel("This phone")
        Card {
            Text("Name shown on your PC", fontWeight = FontWeight.Medium, fontSize = 16.sp)
            Spacer(Modifier.height(8.dp))
            OutlinedTextField(name, { name = it.take(40) }, Modifier.fillMaxWidth(), singleLine = true,
                shape = androidx.compose.foundation.shape.RoundedCornerShape(12.dp),
                colors = OutlinedTextFieldDefaults.colors(focusedBorderColor = Amber, cursorColor = LocalPalette.current.text,
                    unfocusedBorderColor = LocalPalette.current.text.copy(alpha = 0.14f)),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { engine.rename(name); focus.clearFocus() }))
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("ID " + Format.shortId(engine.node.identity.pin), fontFamily = FontFamily.Monospace, fontSize = 12.sp,
                    color = LocalPalette.current.secondary, modifier = Modifier.weight(1f))
                QuietButton("Save name") { engine.rename(name); focus.clearFocus() }
            }
        }

        SectionLabel("In your pocket")
        Card {
            Text(if (unrestricted) "Background use allowed" else "Let ClickDrop run in the background", fontWeight = FontWeight.Medium, fontSize = 16.sp)
            Spacer(Modifier.height(4.dp))
            Secondary("So files can arrive with the screen off. On Galaxy phones also check Settings › Apps › ClickDrop › Battery › Unrestricted.", size = 13)
            if (!unrestricted) {
                QuietButton("Allow") {
                    runCatching {
                        context.startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + context.packageName)))
                    }.onFailure { context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) }
                    unrestricted = power?.isIgnoringBatteryOptimizations(context.packageName) == true
                }
            }
        }

        SectionLabel("Privacy and security")
        Card {
            Secondary("Connections are encrypted, and both devices prove who they are with keys exchanged when you paired; this phone's key stays in its secure hardware. Only your local network is used. ClickDrop can't open, install or run anything on either device, and copied items are only sent when you choose to, and unknown devices are refused.", size = 13)
            Hairline()
            SwitchRow("Keep transfer history", "Names, sizes and results of the last 1000 transfers, on this phone only. Turning it off clears it.",
                keepHistory) { keepHistory = it; engine.keepHistory = it }
            Spacer(Modifier.height(6.dp))
            Row {
                QuietButton(if (paused) "Resume connections" else "Pause all connections") {
                    if (paused) { engine.resume(); ClickDropService.start(context) } else { engine.pause(); ClickDropService.refresh(context) }
                }
            }
        }
        UpdatesSection()
        Spacer(Modifier.height(18.dp))
        Secondary("ClickDrop ${BuildConfig.VERSION_NAME} · local network only", Modifier.fillMaxWidth(), center = true, size = 12)
    }

    checking?.let { (name, report) ->
        AlertDialog(
            onDismissRequest = { checking = null },
            title = { Text(when { report == null -> "Checking $name…"; report.reachable -> "$name is reachable"; else -> "Can't reach $name" }) },
            text = {
                Column {
                    if (report == null) Secondary("Looking at this phone's network and asking $name to answer.", size = 14)
                    report?.steps?.forEach { step ->
                        Row(Modifier.padding(vertical = 5.dp)) {
                            val (mark, color) = when (step.result) {
                                CheckResult.OK -> "✓" to LocalPalette.current.verifiedText
                                CheckResult.WARNING -> "!" to LocalPalette.current.amberText
                                CheckResult.PROBLEM -> "✕" to LocalPalette.current.dangerText
                            }
                            Text(mark, color = color, fontWeight = FontWeight.Bold, modifier = Modifier.width(22.dp))
                            Column {
                                Text(step.title, fontWeight = FontWeight.Medium, fontSize = 15.sp)
                                Secondary(step.detail, size = 13)
                            }
                        }
                    }
                    report?.let { Text(it.summary, fontWeight = FontWeight.Medium, fontSize = 14.sp, modifier = Modifier.padding(top = 10.dp)) }
                }
            },
            confirmButton = { TextButton({ checking = null }) { Text("Done", color = LocalPalette.current.text) } },
            containerColor = LocalPalette.current.card,
        )
    }

    removing?.let { d ->
        AlertDialog(
            onDismissRequest = { removing = null },
            title = { Text("Remove ${d.name}?") },
            text = { Text("It won't be able to connect, send or receive until you pair again. Transfers with it stop now.") },
            confirmButton = {
                TextButton({
                    engine.forget(d.pin)
                    removing = null
                    if (engine.trust.all().isEmpty()) ClickDropService.stop(context)
                }) { Text("Remove", color = LocalPalette.current.dangerText) }
            },
            dismissButton = { TextButton({ removing = null }) { Text("Cancel", color = LocalPalette.current.text) } },
            containerColor = LocalPalette.current.card,
        )
    }
}


private sealed interface UpdateState {
    data object Idle : UpdateState
    data object Checking : UpdateState
    data class Downloading(val version: String, val progress: Float) : UpdateState
    data class Message(val text: String) : UpdateState
    data class Ready(val version: String, val apk: java.io.File) : UpdateState
}

/** Check for updates: downloads the newest ClickDrop from GitHub, checks it, and hands it to Android's installer. */
@Composable
private fun UpdatesSection() {
    val context = LocalContext.current
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    var state by remember { mutableStateOf<UpdateState>(UpdateState.Idle) }
    var auto by remember { mutableStateOf(com.clickdrop.app.Updater.autoCheck(context)) }

    fun check() {
        state = UpdateState.Checking
        scope.launch {
            state = try {
                when (val o = com.clickdrop.app.Updater.prepare(context) { p ->
                    scope.launch { state = UpdateState.Downloading((state as? UpdateState.Downloading)?.version ?: "", p) }
                }) {
                    com.clickdrop.app.Updater.Outcome.UpToDate -> UpdateState.Message("You have the latest version.")
                    is com.clickdrop.app.Updater.Outcome.NewKey -> UpdateState.Message(
                        "ClickDrop ${o.release.version} is signed with ClickDrop's new permanent key, so Android needs one last uninstall: " +
                        "uninstall ClickDrop, install the new APK from the Releases page, and pair again. After that, updates install from here.")
                    is com.clickdrop.app.Updater.Outcome.Ready -> UpdateState.Ready(o.release.version, o.apk)
                }
            } catch (e: Exception) {
                UpdateState.Message(e.message ?: "Couldn't check for updates. Check your internet connection.")
            }
            (state as? UpdateState.Ready)?.let { com.clickdrop.app.Updater.install(context, it.apk) }
        }
    }

    SectionLabel("Updates")
    Card {
        Text("ClickDrop ${BuildConfig.VERSION_NAME}", fontWeight = FontWeight.Medium, fontSize = 16.sp)
        Spacer(Modifier.height(4.dp))
        Secondary(when (val s = state) {
            UpdateState.Idle -> "Updates come from ClickDrop's GitHub releases. Each one is checked before Android installs it over this one, keeping your pairing."
            UpdateState.Checking -> "Checking…"
            is UpdateState.Downloading -> "Downloading… ${(s.progress * 100).toInt()}%"
            is UpdateState.Message -> s.text
            is UpdateState.Ready -> "ClickDrop ${s.version} is downloaded and checked. Tap Update on Android's screen. If Android asks, allow ClickDrop to install apps."
        }, size = 13)
        Row {
            when (val s = state) {
                UpdateState.Checking, is UpdateState.Downloading -> {}
                is UpdateState.Ready -> QuietButton("Install ${s.version}") { com.clickdrop.app.Updater.install(context, s.apk) }
                else -> QuietButton("Check for updates") { check() }
            }
        }
        Hairline()
        SwitchRow("Check once a day", "Tells you when a new version is out. Uses the internet only for that, and sends nothing about you.", auto) {
            auto = it; com.clickdrop.app.Updater.setAutoCheck(context, it)
        }
    }
}
