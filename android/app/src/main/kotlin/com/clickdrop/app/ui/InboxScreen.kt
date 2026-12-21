package com.clickdrop.app.ui

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.app.Inbox
import com.clickdrop.core.FileCategory
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun InboxScreen(engine: Engine, padding: PaddingValues) {
    val items by engine.inboxItems.collectAsState()
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var confirmRisky by remember { mutableStateOf<Inbox.Item?>(null) }
    var confirmDelete by remember { mutableStateOf<Inbox.Item?>(null) }
    var open by remember { mutableStateOf<Inbox.Item?>(null) }
    val writePermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}

    LaunchedEffect(Unit) { engine.refreshInbox() }

    fun canWrite(): Boolean {
        if (Build.VERSION.SDK_INT >= 29) return true
        val ok = ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
        if (!ok) writePermission.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        return ok
    }

    fun save(list: List<Inbox.Item>) {
        if (busy || list.isEmpty() || !canWrite()) return
        busy = true
        scope.launch {
            val result = withContext(Dispatchers.IO) {
                var saved = 0
                var where = ""
                var failed = 0
                for (item in list) {
                    runCatching { engine.inbox.save(item) }.onSuccess { saved++; where = it }.onFailure { failed++ }
                }
                Triple(saved, where, failed)
            }
            busy = false
            engine.refreshInbox()
            val (saved, where, failed) = result
            val text = when {
                failed > 0 -> "Saved $saved, $failed couldn't be saved (storage full?)."
                saved == 1 -> "Saved to $where"
                else -> "Saved ${Format.files(saved)}"
            }
            Toast.makeText(context, text, Toast.LENGTH_SHORT).show()
        }
    }

    val p = LocalPalette.current
    val safe = items.filter { !it.flagged }
    val flagged = items.filter { it.flagged }
    val media = safe.filter { it.category == FileCategory.IMAGE || it.category == FileCategory.VIDEO }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 20.dp)) {
        item { LargeTitle("Inbox", "Nothing here opens by itself. You decide what goes to your Gallery.") }

        if (items.isEmpty()) {
            item {
                Column(Modifier.fillMaxWidth().padding(top = 36.dp, start = 24.dp, end = 24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Mascot(Mood.EMPTY, 176.dp, description = "Zippy holding an empty tray")
                    Spacer(Modifier.height(16.dp))
                    Text("Nothing waiting", fontSize = 22.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.3).sp)
                    Spacer(Modifier.height(6.dp))
                    Secondary("Files your PC sends land here, checked and unopened.", center = true)
                }
            }
        }

        if (safe.size > 1) {
            item {
                Spacer(Modifier.height(8.dp))
                val label = when {
                    busy -> "Saving…"
                    media.size == safe.size -> "Save ${safe.size} ${if (safe.all { it.category == FileCategory.IMAGE }) "photos" else "items"} to Gallery"
                    else -> "Save ${Format.files(safe.size)} to phone"
                }
                PrimaryButton(label, enabled = !busy, icon = Icons.Down) { save(safe) }
            }
        }

        if (safe.isNotEmpty()) {
            item {
                SectionLabel("From your PC")
                Group {
                    safe.forEachIndexed { i, item ->
                        if (i > 0) InsetDivider()
                        ListRow(tileFor(item.category), item.name, Modifier.clickable { open = item },
                            subtitle = { Secondary((item.folder?.let { "$it · " } ?: "") + Format.bytes(item.size) + " · " + Format.ago(item.modified), size = 13, maxLines = 1) },
                            trailing = { Badge("Verified", p.verifiedText) })
                    }
                }
            }
        }

        if (flagged.isNotEmpty()) {
            item {
                SectionLabel("Needs a look")
                Group {
                    flagged.forEachIndexed { i, item ->
                        if (i > 0) InsetDivider()
                        ListRow(tileFor(item.category, flagged = true), item.name, Modifier.clickable { open = item },
                            subtitle = { Secondary(item.reason?.replaceFirstChar { it.uppercase() } ?: "Unusual file", size = 13, maxLines = 2) },
                            trailing = { PillButton("Review") { open = item } })
                    }
                }
            }
        }

        if (items.isNotEmpty()) {
            item {
                Secondary("Files stay private to ClickDrop until you save or share them. No previews or thumbnails are made.",
                    Modifier.fillMaxWidth().padding(start = 4.dp, end = 4.dp, top = 18.dp), size = 13)
            }
        }
    }

    open?.let { item ->
        ModalBottomSheet(onDismissRequest = { open = null }, containerColor = p.card) {
            Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 28.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Tile(tileFor(item.category, item.flagged), 48.dp)
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(item.name, fontWeight = FontWeight.SemiBold, fontSize = 17.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Secondary((item.folder?.let { "In $it · " } ?: "") + Format.bytes(item.size) + " · " + Format.ago(item.modified), size = 13)
                    }
                }
                if (item.flagged) {
                    Spacer(Modifier.height(14.dp))
                    Secondary((item.reason ?: "This file is unusual.") + " Only save it if you expected it.", size = 14, color = p.amberText)
                }
                Spacer(Modifier.height(20.dp))
                val isMedia = item.category == FileCategory.IMAGE || item.category == FileCategory.VIDEO
                if (item.flagged) {
                    SecondaryButton("Save to Downloads…") { open = null; confirmRisky = item }
                } else {
                    PrimaryButton(if (isMedia) "Save to Gallery" else "Save to Downloads", icon = Icons.Down) { open = null; save(listOf(item)) }
                }
                Spacer(Modifier.height(10.dp))
                SecondaryButton("Share…") { open = null; context.startActivity(engine.inbox.shareIntent(item)) }
                QuietButton("Delete", Modifier.align(Alignment.CenterHorizontally).padding(top = 6.dp), color = p.dangerText) {
                    open = null
                    confirmDelete = item
                }
            }
        }
    }

    confirmRisky?.let { item ->
        AlertDialog(
            onDismissRequest = { confirmRisky = null },
            containerColor = p.card,
            title = { Text("Save this file?") },
            text = { Text("${item.reason ?: "This file is unusual."} Files like this can harm your phone if opened. It will be saved to Downloads, not the Gallery. Only open it if you expected it.") },
            confirmButton = { TextButton({ confirmRisky = null; save(listOf(item)) }) { Text("Save to Downloads", color = p.amberText) } },
            dismissButton = { TextButton({ confirmRisky = null }) { Text("Cancel", color = p.text) } },
        )
    }
    confirmDelete?.let { item ->
        AlertDialog(
            onDismissRequest = { confirmDelete = null },
            containerColor = p.card,
            title = { Text("Delete “${item.name}”?") },
            text = { Text("It's removed from the Inbox. The copy on your PC isn't affected.") },
            confirmButton = { TextButton({ engine.inbox.delete(item); engine.refreshInbox(); confirmDelete = null }) { Text("Delete", color = p.dangerText) } },
            dismissButton = { TextButton({ confirmDelete = null }) { Text("Cancel", color = p.text) } },
        )
    }
}
