package com.clickdrop.app.ui

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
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
import androidx.core.content.ContextCompat
import com.clickdrop.app.Engine
import com.clickdrop.app.Format
import com.clickdrop.app.Inbox
import com.clickdrop.core.FileCategory
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
fun InboxScreen(engine: Engine, padding: PaddingValues) {
    val items by engine.inboxItems.collectAsState()
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var confirmRisky by remember { mutableStateOf<Inbox.Item?>(null) }
    var confirmDelete by remember { mutableStateOf<Inbox.Item?>(null) }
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

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 16.dp)) {
        item { LargeTitle("Inbox", "Files from your PC wait here. ClickDrop never opens them by itself.") }
        val safe = items.filter { !it.flagged }
        if (safe.size > 1) {
            item {
                Spacer(Modifier.height(8.dp))
                PrimaryButton(if (busy) "Saving…" else "Save ${Format.files(safe.size)} to phone", enabled = !busy) { save(safe) }
            }
        }
        if (items.isEmpty()) {
            item {
                Spacer(Modifier.height(24.dp))
                Column(Modifier.padding(horizontal = 24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                    Glyph(Icons.Inbox, 64.dp)
                    Spacer(Modifier.height(12.dp))
                    Secondary("Nothing here. Files your PC sends will appear here, checked and unopened.", center = true)
                }
            }
        }
        item { Spacer(Modifier.height(8.dp)) }
        items(items, key = { it.file.absolutePath }) { item ->
            Card(Modifier.padding(top = 10.dp), PaddingValues(14.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val icon = when {
                        item.flagged -> Icons.Warning
                        item.category == FileCategory.IMAGE -> Icons.Image
                        item.category == FileCategory.VIDEO -> Icons.Video
                        else -> Icons.Document
                    }
                    Glyph(icon, 40.dp, tint = if (item.flagged) Warning else null)
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f)) {
                        Text(item.name, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Secondary(Format.bytes(item.size) + " · " + Format.ago(item.modified), size = 12)
                        if (item.flagged) Secondary("Check before opening: ${item.reason ?: "unusual file"}", size = 12, color = Warning)
                    }
                }
                Row(Modifier.padding(top = 6.dp)) {
                    QuietButton(if (item.category == FileCategory.IMAGE || item.category == FileCategory.VIDEO) "Save to Gallery" else "Save") {
                        if (item.flagged) confirmRisky = item else save(listOf(item))
                    }
                    QuietButton("Share") { context.startActivity(engine.inbox.shareIntent(item)) }
                    Spacer(Modifier.weight(1f))
                    QuietButton("Delete", color = Danger) { confirmDelete = item }
                }
            }
        }
    }

    confirmRisky?.let { item ->
        AlertDialog(
            onDismissRequest = { confirmRisky = null },
            title = { Text("Save this file?") },
            text = { Text("“${item.name}” ${item.reason ?: "is unusual"}. Files like this can harm your phone if opened. It will be saved to Downloads, not the Gallery. Only open it if you expected it.") },
            confirmButton = { TextButton({ confirmRisky = null; save(listOf(item)) }) { Text("Save to Downloads") } },
            dismissButton = { TextButton({ confirmRisky = null }) { Text("Cancel") } },
        )
    }
    confirmDelete?.let { item ->
        AlertDialog(
            onDismissRequest = { confirmDelete = null },
            title = { Text("Delete “${item.name}”?") },
            text = { Text("It's removed from the Inbox. The copy on your PC isn't affected.") },
            confirmButton = { TextButton({ engine.inbox.delete(item); engine.refreshInbox(); confirmDelete = null }) { Text("Delete", color = Danger) } },
            dismissButton = { TextButton({ confirmDelete = null }) { Text("Cancel") } },
        )
    }
}
