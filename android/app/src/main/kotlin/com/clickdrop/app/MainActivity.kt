package com.clickdrop.app

import android.Manifest
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.result.PickVisualMediaRequest
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.ui.ClickDropTheme
import com.clickdrop.app.ui.HomeScreen
import com.clickdrop.app.ui.Icons
import com.clickdrop.app.ui.InboxScreen
import com.clickdrop.app.ui.LocalPalette
import com.clickdrop.app.ui.PairScreen
import com.clickdrop.app.ui.SettingsScreen
import com.clickdrop.app.ui.Danger
import com.clickdrop.app.ui.Mascot
import com.clickdrop.app.ui.Mood
import com.clickdrop.app.ui.PrimaryButton
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions

class MainActivity : ComponentActivity() {
    private var tab by mutableIntStateOf(0)

    private val scan = registerForActivityResult(ScanContract()) { result ->
        if (result.contents != null) engine.startPairing(result.contents)
    }

    private val pick = registerForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isNotEmpty()) runCatching { ClickDropService.send(this, uris, null) }
    }

    // The system photo picker: no storage permission needed, and only the chosen items are shared with ClickDrop.
    private val pickMedia = registerForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(100)) { uris ->
        if (uris.isNotEmpty()) runCatching { ClickDropService.send(this, uris, null) }
    }

    // A folder: only that folder and what's inside it are shared with ClickDrop, and only for this send.
    private val pickFolder = registerForActivityResult(ActivityResultContracts.OpenDocumentTree()) { tree ->
        if (tree != null) engine.sendFolder(tree) { message ->
            runOnUiThread { android.widget.Toast.makeText(applicationContext, message, android.widget.Toast.LENGTH_SHORT).show() }
        }
    }

    private val notifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) {}

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        tab = savedInstanceState?.getInt(EXTRA_TAB) ?: intent.getIntExtra(EXTRA_TAB, 0)
        val engine = engine
        if (engine.trust.all().isNotEmpty()) ClickDropService.start(this)
        if (Build.VERSION.SDK_INT >= 33 && !engine.askedForNotifications) {
            engine.askedForNotifications = true
            notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
        setContent {
            ClickDropTheme {
                Root(engine, tab, { tab = it }, ::startScan, { pick.launch(arrayOf("*/*")) }, {
                    pickMedia.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo))
                }, { runCatching { pickFolder.launch(null) } })
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        tab = intent.getIntExtra(EXTRA_TAB, tab)
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt(EXTRA_TAB, tab)
    }

    override fun onStart() {
        super.onStart()
        engine.uiVisible = true
    }

    override fun onStop() {
        engine.uiVisible = false
        super.onStop()
    }

    override fun onResume() {
        super.onResume()
        engine.refreshInbox()
    }

    private fun startScan() {
        scan.launch(ScanOptions()
            .setDesiredBarcodeFormats(ScanOptions.QR_CODE)
            .setPrompt("Scan the code shown by ClickDrop on your PC")
            .setBeepEnabled(false)
            .setOrientationLocked(false))
    }

    companion object {
        const val EXTRA_TAB = "tab"
    }
}

@Composable
private fun Root(engine: Engine, tab: Int, onTab: (Int) -> Unit, onScan: () -> Unit, onPick: () -> Unit, onPickMedia: () -> Unit, onPickFolder: () -> Unit) {
    val devices by engine.devices.collectAsState()
    val pairState by engine.pairState.collectAsState()
    val approval by engine.approval.collectAsState()
    val inbox by engine.inboxItems.collectAsState()
    var pairing by remember { mutableStateOf(false) }
    var history by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    val context = androidx.compose.ui.platform.LocalContext.current
    val p = LocalPalette.current
    val showPair = devices.isEmpty() || pairing || pairState != PairState.Idle

    Scaffold(
        containerColor = p.background,
        bottomBar = {
            if (!showPair && !history) {
                Column {
                    Box(Modifier.fillMaxWidth().height(1.dp).background(p.hairline))
                    NavigationBar(containerColor = p.nav, tonalElevation = 0.dp) {
                        val colors = NavigationBarItemDefaults.colors(selectedIconColor = p.navSelected, selectedTextColor = p.text,
                            indicatorColor = p.navIndicator, unselectedIconColor = p.secondary, unselectedTextColor = p.secondary)
                        val label = @Composable { text: String, selected: Boolean ->
                            Text(text, fontSize = 11.sp, fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium)
                        }
                        NavigationBarItem(tab == 0, { onTab(0) }, { Icon(Icons.Home, null, Modifier.size(22.dp)) },
                            label = { label("Home", tab == 0) }, colors = colors)
                        NavigationBarItem(tab == 1, { onTab(1) }, {
                            BadgedBox(badge = {
                                if (inbox.isNotEmpty()) Badge(containerColor = Danger, contentColor = Color.White) { Text(inbox.size.toString()) }
                            }) {
                                Icon(Icons.Inbox, null, Modifier.size(22.dp))
                            }
                        }, label = { label("Inbox", tab == 1) }, colors = colors)
                        NavigationBarItem(tab == 2, { onTab(2) }, { Icon(Icons.Settings, null, Modifier.size(22.dp)) },
                            label = { label("Settings", tab == 2) }, colors = colors)
                    }
                }
            }
        },
    ) { padding ->
        if (showPair) {
            PairScreen(engine, padding, canClose = devices.isNotEmpty(), onScan = onScan,
                onClose = { engine.cancelPairing(); pairing = false },
                onPaired = {
                    engine.cancelPairing()
                    pairing = false
                    onTab(0)
                    ClickDropService.start(context)
                })
        } else if (history) {
            com.clickdrop.app.ui.HistoryScreen(engine, padding, onClose = { history = false })
        } else when (tab) {
            1 -> InboxScreen(engine, padding)
            2 -> SettingsScreen(engine, padding, onPair = { pairing = true })
            else -> HomeScreen(engine, padding, onSend = onPick, onSendMedia = onPickMedia, onSendFolder = onPickFolder, onPair = { pairing = true },
                onHistory = { history = true })
        }
    }

    approval?.let { a ->
        val r = a.request
        val first = r.files.firstOrNull()?.name ?: "Files"
        AlertDialog(
            onDismissRequest = {},
            modifier = Modifier.padding(horizontal = 28.dp),
            properties = DialogProperties(usePlatformDefaultWidth = false),
            containerColor = p.card,
            icon = { Mascot(Mood.REVIEW, 96.dp) },
            title = { Text("${r.from.name} wants to send ${Format.files(r.files.size)}", textAlign = TextAlign.Center) },
            text = {
                Text((if (r.files.size == 1) first else "$first and ${r.files.size - 1} more") + " · " + Format.bytes(r.totalBytes) +
                    (if (r.burst) "\n\nThat's more than usual in a minute, so ClickDrop is asking first." else "") +
                    "\n\nThey'll wait in your Inbox, unopened.", color = p.secondary)
            },
            confirmButton = { PrimaryButton("Accept", Modifier.width(120.dp)) { engine.answer(a.id, true) } },
            dismissButton = { TextButton({ engine.answer(a.id, false) }) { Text("Decline", color = p.text, fontWeight = FontWeight.Medium) } },
        )
    }
}
