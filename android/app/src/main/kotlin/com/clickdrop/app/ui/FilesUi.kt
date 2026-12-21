package com.clickdrop.app.ui

import android.net.Uri
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.BrowsePassword
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.app.PasswordCheck
import com.clickdrop.core.BrowseEntry
import com.clickdrop.core.ClickDropException
import com.clickdrop.core.FileTypes
import com.clickdrop.core.Reasons
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.DateFormat
import java.util.Date

/** Things only the activity can do: pick a folder to share, and ask for the fingerprint or screen lock. */
class PhoneActions(
    val pickBrowseFolder: () -> Unit,
    /** Calls back with null when confirmed, else why not. */
    val verifyOwner: (title: String, done: (String?) -> Unit) -> Unit,
)

val LocalPhoneActions = compositionLocalOf { PhoneActions({}, { _, done -> done("Not available here.") }) }

private fun time(ms: Long): String = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(ms))

// ───────────── Settings: let the PC browse this phone ─────────────

@Composable
fun SharingSection(engine: Engine) {
    val p = LocalPalette.current
    val actions = LocalPhoneActions.current
    val state by engine.sharing.state.collectAsState()
    val folders by engine.browseFolderList.collectAsState()
    val log by engine.sharing.log.collectAsState()
    val devices by engine.devices.collectAsState()
    val pc = remember(devices) { engine.target() }
    var minutes by remember { mutableIntStateOf(engine.browseMinutes) }
    var asking by remember { mutableStateOf<PasswordMode?>(null) }
    var notice by remember { mutableStateOf<String?>(null) }
    var now by remember { mutableStateOf(System.currentTimeMillis()) }
    var passwordSet by remember { mutableStateOf(engine.browsePassword.isSet) }
    LaunchedEffect(state) { while (state != null) { now = System.currentTimeMillis(); delay(15_000) } }
    LaunchedEffect(Unit) { engine.sharing.onStopped = { why -> if (why != null) notice = why } }

    fun turnOn() {
        val target = pc ?: return
        actions.verifyOwner("Let ${target.name} browse this phone") { problem ->
            if (problem != null) notice = problem
            else runCatching { engine.sharing.turnOn(target.pin, target.name, minutes) }
                .onFailure { engine.sharing.turnOff(); notice = "Couldn't turn on browsing: ${it.message}" }
        }
    }

    SectionLabel("Let your PC browse")
    Card {
        val on = state
        Row(verticalAlignment = Alignment.CenterVertically) {
            Dot(if (on != null) Verified else p.secondary.copy(alpha = 0.5f), halo = on != null)
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(if (on != null) "On for ${on.deviceName}" else "Off", fontWeight = FontWeight.Medium, fontSize = 16.sp)
                Secondary(when {
                    on != null -> "Until ${time(on.until)} (${((on.until - now) / 60_000 + 1).coerceAtLeast(1)} min), or until your screen turns off."
                    pc == null -> "Pair with your PC first."
                    folders.isEmpty() -> "Add a folder below, then turn it on."
                    else -> "${pc.name} will see only the folders below. Read-only."
                }, size = 13)
            }
        }
        Spacer(Modifier.height(10.dp))
        if (on != null) SecondaryButton("Turn off", Modifier.fillMaxWidth()) { engine.sharing.turnOff() }
        else PrimaryButton("Turn on…", Modifier.fillMaxWidth(), enabled = pc != null && folders.isNotEmpty()) {
            asking = if (engine.browsePassword.isSet) PasswordMode.ENTER else PasswordMode.SET_THEN_ENTER
        }
        Hairline()
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Shared folders", fontWeight = FontWeight.Medium, fontSize = 16.sp, modifier = Modifier.weight(1f))
            QuietButton("Add folder") { actions.pickBrowseFolder() }
        }
        if (folders.isEmpty()) Secondary("None yet. Only folders you add here can be seen, never the whole phone.", size = 13)
        folders.forEach { uri -> FolderLine(engine, uri) }
        Hairline()
        Text("Switch off after", fontWeight = FontWeight.Medium, fontSize = 16.sp)
        Spacer(Modifier.height(10.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            for (m in listOf(5, 15, 30, 60)) {
                val sel = m == minutes
                Box(
                    Modifier.clip(RoundedCornerShape(16.dp))
                        .background(if (sel) p.text else p.raised)
                        .clickable(role = Role.RadioButton) { minutes = m; engine.browseMinutes = m }
                        .padding(horizontal = 14.dp, vertical = 7.dp),
                ) { Text(if (m == 60) "1 hour" else "$m min", fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = if (sel) p.card else p.text) }
            }
        }
        Hairline()
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text("Password", fontWeight = FontWeight.Medium, fontSize = 16.sp)
                Secondary(if (passwordSet) "Set. Only a scrambled one-way fingerprint is kept, locked in this phone's secure hardware."
                    else "You'll choose one the first time you turn this on.", size = 13)
            }
            if (passwordSet) QuietButton("Change") { asking = PasswordMode.CHANGE }
        }
    }
    Secondary("Your PC can only list these folders and copy files. It can never change, delete, add or open anything on this phone. Hidden files, app data and key files are never shown. While it's on, anything that takes over your PC could copy what's shared, so keep it on only while you need it.",
        Modifier.padding(start = 6.dp, end = 6.dp, top = 8.dp), size = 12)

    if (log.isNotEmpty()) {
        SectionLabel("What your PC looked at") { QuietButton("Clear") { engine.sharing.clearLog() } }
        Card {
            log.takeLast(25).asReversed().forEach { l ->
                Row(Modifier.padding(vertical = 4.dp)) {
                    Text(time(l.time), fontSize = 12.sp, color = p.secondary, modifier = Modifier.width(64.dp))
                    Text(when (l.action) {
                        "on" -> "Turned on for ${l.device} (${l.path})"
                        "off" -> "Turned off"
                        "list" -> "${l.device} opened ${l.path}"
                        "get" -> "${l.device} copied ${l.path}"
                        else -> l.path
                    }, fontSize = 13.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }

    asking?.let { mode ->
        PasswordDialog(engine.browsePassword, mode, pc?.name ?: "Your PC",
            onDone = { result ->
                asking = null
                passwordSet = engine.browsePassword.isSet
                when (result) {
                    PasswordResult.ENTERED -> turnOn()
                    PasswordResult.FORGOT -> actions.verifyOwner("Reset the ClickDrop browsing password") { problem ->
                        if (problem != null) notice = problem
                        else { engine.sharing.turnOff(); engine.browsePassword.forget(); passwordSet = false; asking = PasswordMode.SET_ONLY }
                    }
                    else -> {}
                }
            })
    }
    notice?.let { text ->
        AlertDialog(
            onDismissRequest = { notice = null },
            title = { Text("Browsing is off") },
            text = { Text(text) },
            confirmButton = { TextButton({ notice = null }) { Text("OK", color = p.text) } },
            containerColor = p.card,
        )
    }
}

@Composable
private fun FolderLine(engine: Engine, uri: Uri) {
    val p = LocalPalette.current
    val name = remember(uri) { engine.sharing.displayName(android.provider.DocumentsContract.buildDocumentUriUsingTree(uri,
        android.provider.DocumentsContract.getTreeDocumentId(uri))) ?: "Folder no longer available" }
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Icon(Icons.Folder, null, Modifier.size(18.dp), tint = p.amberText)
        Spacer(Modifier.width(10.dp))
        Text(name, fontSize = 14.sp, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
        QuietButton("Remove", color = p.dangerText) { engine.removeBrowseFolder(uri) }
    }
}

enum class PasswordMode { ENTER, SET_THEN_ENTER, SET_ONLY, CHANGE }
enum class PasswordResult { ENTERED, SAVED, CANCELED, FORGOT }

/** Sets or checks the browsing password. The text stays in this dialog; only its slow hash is ever stored. */
@Composable
fun PasswordDialog(password: BrowsePassword, mode: PasswordMode, pcName: String, onDone: (PasswordResult) -> Unit) {
    val p = LocalPalette.current
    val scope = rememberCoroutineScope()
    // CHANGE: check the old one first, then set. SET_THEN_ENTER: set, then go straight on (just typed it).
    var setting by remember { mutableStateOf(mode == PasswordMode.SET_THEN_ENTER || mode == PasswordMode.SET_ONLY) }
    var first by remember { mutableStateOf("") }
    var repeat by remember { mutableStateOf("") }
    var status by remember { mutableStateOf(password.lockedUntil?.let { "Too many wrong tries. Try again after ${time(it)}." } ?: "") }
    var busy by remember { mutableStateOf(false) }
    val locked = !setting && password.lockedUntil != null
    val weak = if (setting && first.isNotEmpty()) BrowsePassword.weakness(first) else null
    val canGo = !busy && !locked && first.isNotEmpty() && (!setting || (weak == null && first == repeat))
    val fieldColors = OutlinedTextFieldDefaults.colors(focusedBorderColor = Amber, cursorColor = p.text, unfocusedBorderColor = p.text.copy(alpha = 0.14f))

    fun go() {
        busy = true
        val typed = first
        scope.launch {
            if (setting) {
                val error = withContext(Dispatchers.Default) { runCatching { password.set(typed) }.exceptionOrNull() }
                busy = false
                if (error != null) { status = error.message ?: "Couldn't save."; return@launch }
                onDone(if (mode == PasswordMode.SET_THEN_ENTER) PasswordResult.ENTERED else PasswordResult.SAVED)
            } else {
                status = "Checking…"
                val r = withContext(Dispatchers.Default) { password.check(typed) }
                busy = false
                first = ""
                when (r) {
                    PasswordCheck.OK -> if (mode == PasswordMode.CHANGE) { setting = true; status = "" } else onDone(PasswordResult.ENTERED)
                    PasswordCheck.LOCKED_OUT -> status = "Too many wrong tries. Try again after ${password.lockedUntil?.let(::time) ?: "15 minutes"}."
                    else -> password.triesLeft.let { status = "That's not it. $it ${if (it == 1) "try" else "tries"} left before a 15-minute wait." }
                }
            }
        }
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDone(PasswordResult.CANCELED) },
        icon = { Icon(Icons.Lock, null, tint = p.amberText) },
        title = { Text(if (setting) "Choose a browsing password" else if (mode == PasswordMode.CHANGE) "Current password" else "Let $pcName browse") },
        text = {
            Column {
                Secondary(if (setting) "You'll type it each time you let your PC browse this phone. At least ${BrowsePassword.MIN_LENGTH} characters, and not your phone's PIN."
                    else if (mode == PasswordMode.CHANGE) "Type your current password first."
                    else "$pcName will see the folders you shared until it switches off. Next, confirm with your fingerprint or screen lock.", size = 14)
                Spacer(Modifier.height(12.dp))
                OutlinedTextField(first, { first = it }, Modifier.fillMaxWidth(), singleLine = true, enabled = !locked,
                    label = { Text(if (setting) "New password" else "Password") },
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, autoCorrectEnabled = false),
                    shape = RoundedCornerShape(12.dp), colors = fieldColors)
                if (setting) {
                    Spacer(Modifier.height(8.dp))
                    OutlinedTextField(repeat, { repeat = it }, Modifier.fillMaxWidth(), singleLine = true,
                        label = { Text("Type it again") },
                        visualTransformation = PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, autoCorrectEnabled = false),
                        shape = RoundedCornerShape(12.dp), colors = fieldColors)
                }
                val line = weak ?: if (setting && repeat.isNotEmpty() && repeat != first) "The two don't match yet." else status
                if (line.isNotEmpty()) Secondary(line, Modifier.padding(top = 8.dp), size = 13, color = if (line == "Checking…") null else p.dangerText)
                if (!setting) QuietButton("Forgot password") { onDone(PasswordResult.FORGOT) }
            }
        },
        confirmButton = {
            TextButton({ go() }, enabled = canGo) {
                if (busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp, color = p.text)
                else Text(if (setting) "Save" else "Continue", color = if (canGo) p.text else p.secondary)
            }
        },
        dismissButton = { TextButton({ onDone(PasswordResult.CANCELED) }, enabled = !busy) { Text("Cancel", color = p.text) } },
        containerColor = p.card,
    )
}

// ───────────── Browse the PC ─────────────

@Composable
fun BrowsePcScreen(engine: Engine, padding: PaddingValues, onClose: () -> Unit) {
    val p = LocalPalette.current
    var path by remember { mutableStateOf("") }
    var entries by remember { mutableStateOf<List<BrowseEntry>?>(null) }
    var more by remember { mutableStateOf(false) }
    var problem by remember { mutableStateOf<Pair<String, String>?>(null) }
    var loading by remember { mutableStateOf(false) }
    var reload by remember { mutableIntStateOf(0) }
    val asked = remember { mutableStateMapOf<String, String>() }
    val pc = remember { engine.target() }
    val context = LocalContext.current
    BackHandler { if (path.isEmpty()) onClose() else path = path.substringBeforeLast('/', "") }

    LaunchedEffect(path, reload) {
        loading = true
        engine.listPc(path) { result ->
            android.os.Handler(android.os.Looper.getMainLooper()).post {
                loading = false
                result.onSuccess { entries = it.entries; more = it.more; problem = null }
                result.onFailure { e ->
                    entries = null
                    val code = (e as? ClickDropException)?.code
                    problem = when (code) {
                        Reasons.BROWSE_OFF -> "Browsing is off on your PC" to "On ${pc?.name ?: "your PC"}, open ClickDrop → Files → Let your phone browse this PC, and choose Turn on. It asks for its password and Windows Hello, and switches off when the PC locks."
                        Reasons.NOT_FOUND -> { if (path.isNotEmpty()) path = ""; "Not there anymore" to (e.message ?: "") }
                        else -> "Couldn't reach ${pc?.name ?: "your PC"}" to (e.message ?: "")
                    }
                }
            }
        }
    }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 24.dp)) {
        item {
            Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                QuietButton("‹ Back") { if (path.isEmpty()) onClose() else path = path.substringBeforeLast('/', "") }
                Spacer(Modifier.weight(1f))
                if (loading) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp, color = p.secondary)
                else QuietButton("Refresh") { reload++ }
            }
            LargeTitle(if (path.isEmpty()) "Browse ${pc?.name ?: "PC"}" else path.substringAfterLast('/'),
                if (path.isEmpty()) "Folders your PC shared with this phone. Read-only." else path.replace("/", "  ›  "))
        }
        problem?.let { (title, text) ->
            item {
                Card {
                    Text(title, fontWeight = FontWeight.Medium, fontSize = 16.sp)
                    if (text.isNotEmpty()) { Spacer(Modifier.height(4.dp)); Secondary(text, size = 13) }
                    Spacer(Modifier.height(10.dp))
                    SecondaryButton("Try again") { reload++ }
                }
            }
        }
        entries?.let { list ->
            if (list.isEmpty()) item { Secondary(if (path.isEmpty()) "Nothing shared yet. Add a folder on your PC under Files." else "This folder is empty.", Modifier.padding(4.dp)) }
            else item {
                Group {
                    list.forEachIndexed { i, e ->
                        if (i > 0) InsetDivider()
                        val full = if (path.isEmpty()) e.name else "$path/${e.name}"
                        val look = if (e.dir) TileLook(Icons.Folder, p.raised, p.amberText) else tileFor(FileTypes.categoryOf(e.name))
                        ListRow(look, e.name,
                            Modifier.then(if (e.dir) Modifier.clickable { path = full } else Modifier),
                            subtitle = {
                                Secondary(if (e.dir) (if (path.isEmpty()) "Shared folder" else "Folder")
                                    else listOfNotNull(e.size.takeIf { it >= 0 }?.let(Format::bytes),
                                        e.mtime.takeIf { it > 0 }?.let { DateFormat.getDateInstance(DateFormat.MEDIUM).format(Date(it)) }).joinToString(" · "), size = 13)
                            },
                            trailing = {
                                if (e.dir) Text("›", fontSize = 20.sp, color = p.secondary)
                                else when (val s = asked[full]) {
                                    null -> PillButton("Get") {
                                        asked[full] = "Asking…"
                                        engine.downloadFromPc(full) { r ->
                                            android.os.Handler(android.os.Looper.getMainLooper()).post {
                                                r.onSuccess { asked[full] = "In Inbox soon" }
                                                r.onFailure { asked.remove(full); android.widget.Toast.makeText(context, it.message, android.widget.Toast.LENGTH_LONG).show() }
                                            }
                                        }
                                    }
                                    else -> Secondary(s, size = 13)
                                }
                            })
                    }
                }
            }
            if (more) item { Secondary("Showing the first 2,000 items in this folder.", Modifier.padding(8.dp), size = 12) }
        }
        item { Secondary("Files you get arrive in the Inbox like any transfer: checked against the original, and nothing opens by itself.", Modifier.padding(top = 12.dp, start = 6.dp, end = 6.dp), size = 12) }
    }
}
