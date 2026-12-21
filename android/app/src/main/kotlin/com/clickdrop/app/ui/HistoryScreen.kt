package com.clickdrop.app.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.clickdrop.app.Engine
import com.clickdrop.app.TransferHistory

/** Everything sent and received, newest first, with search. */
@Composable
fun HistoryScreen(engine: Engine, padding: PaddingValues, onClose: () -> Unit) {
    BackHandler(onBack = onClose)
    val all by engine.historyItems.collectAsState()
    var query by remember { mutableStateOf("") }
    var shown by remember { mutableIntStateOf(100) }
    var confirmClear by remember { mutableStateOf(false) }
    val p = LocalPalette.current
    val matches = remember(all, query) { all.filter { TransferHistory.matches(it, query) } }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp, padding.calculateTopPadding(), 16.dp, padding.calculateBottomPadding() + 24.dp)) {
        item {
            Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                QuietButton("‹ Back", onClick = onClose)
                androidx.compose.foundation.layout.Spacer(Modifier.weight(1f))
                if (all.isNotEmpty()) QuietButton("Clear", color = p.dangerText) { confirmClear = true }
            }
            LargeTitle("History", "Everything sent and received. Names and results only, kept on this phone.")
            OutlinedTextField(query, { query = it; shown = 100 }, Modifier.fillMaxWidth().padding(bottom = 12.dp), singleLine = true,
                placeholder = { Text("Search by file, folder or PC") },
                leadingIcon = { Icon(Icons.Search, null, Modifier.padding(start = 4.dp), tint = p.secondary) },
                shape = RoundedCornerShape(12.dp),
                colors = OutlinedTextFieldDefaults.colors(focusedBorderColor = Amber, cursorColor = p.text, unfocusedBorderColor = p.text.copy(alpha = 0.14f)))
        }
        when {
            !engine.keepHistory -> item { Secondary("History is off. Turn it on in Settings › Privacy and security.", Modifier.padding(4.dp)) }
            all.isEmpty() -> item { Secondary("Nothing yet. Finished transfers show up here.", Modifier.padding(4.dp)) }
            matches.isEmpty() -> item { Secondary("Nothing matches that search.", Modifier.padding(4.dp)) }
            else -> {
                item {
                    Group {
                        matches.take(shown).forEachIndexed { i, s ->
                            if (i > 0) InsetDivider()
                            TransferRow(s, engine, fromHistory = true)
                        }
                    }
                }
                if (matches.size > shown) item { QuietButton("Show more", Modifier.fillMaxWidth()) { shown += 200 } }
            }
        }
    }

    if (confirmClear) {
        AlertDialog(
            onDismissRequest = { confirmClear = false },
            title = { Text("Clear history?") },
            text = { Text("The list of past transfers is deleted. Files in your Inbox and Gallery stay where they are.") },
            confirmButton = { TextButton({ engine.clearHistory(); confirmClear = false }) { Text("Clear", color = p.dangerText) } },
            dismissButton = { TextButton({ confirmClear = false }) { Text("Cancel", color = p.text) } },
            containerColor = p.card,
        )
    }
}
