package com.clickdrop.app

import android.Manifest
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.size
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
import androidx.compose.ui.unit.dp
import com.clickdrop.app.ui.ClickDropTheme
import com.clickdrop.app.ui.HomeScreen
import com.clickdrop.app.ui.Icons
import com.clickdrop.app.ui.InboxScreen
import com.clickdrop.app.ui.LocalPalette
import com.clickdrop.app.ui.PairScreen
import com.clickdrop.app.ui.SettingsScreen
import com.clickdrop.app.ui.Teal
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

    private val notifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) {}

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        tab = intent.getIntExtra(EXTRA_TAB, 0)
        val engine = engine
        if (engine.trust.all().isNotEmpty()) ClickDropService.start(this)
        if (Build.VERSION.SDK_INT >= 33 && !engine.askedForNotifications) {
            engine.askedForNotifications = true
            notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
        setContent {
            ClickDropTheme {
                Root(engine, tab, { tab = it }, ::startScan, { pick.launch(arrayOf("*/*")) })
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        tab = intent.getIntExtra(EXTRA_TAB, tab)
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
private fun Root(engine: Engine, tab: Int, onTab: (Int) -> Unit, onScan: () -> Unit, onPick: () -> Unit) {
    val devices by engine.devices.collectAsState()
    val pairState by engine.pairState.collectAsState()
    val approval by engine.approval.collectAsState()
    val inbox by engine.inboxItems.collectAsState()
    var pairing by remember { mutableStateOf(false) }
    val context = androidx.compose.ui.platform.LocalContext.current
    val p = LocalPalette.current
    val showPair = devices.isEmpty() || pairing || pairState != PairState.Idle

    Scaffold(
        containerColor = p.background,
        bottomBar = {
            if (!showPair) {
                NavigationBar(containerColor = p.card, tonalElevation = 0.dp) {
                    val colors = NavigationBarItemDefaults.colors(selectedIconColor = Teal, selectedTextColor = Teal,
                        indicatorColor = p.soft, unselectedIconColor = p.secondary, unselectedTextColor = p.secondary)
                    NavigationBarItem(tab == 0, { onTab(0) }, { Icon(Icons.Home, null, Modifier.size(22.dp)) }, label = { Text("Home") }, colors = colors)
                    NavigationBarItem(tab == 1, { onTab(1) }, {
                        BadgedBox(badge = { if (inbox.isNotEmpty()) Badge(containerColor = Teal) { Text(inbox.size.toString()) } }) {
                            Icon(Icons.Inbox, null, Modifier.size(22.dp))
                        }
                    }, label = { Text("Inbox") }, colors = colors)
                    NavigationBarItem(tab == 2, { onTab(2) }, { Icon(Icons.Settings, null, Modifier.size(22.dp)) }, label = { Text("Settings") }, colors = colors)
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
        } else when (tab) {
            1 -> InboxScreen(engine, padding)
            2 -> SettingsScreen(engine, padding, onPair = { pairing = true })
            else -> HomeScreen(engine, padding, onSend = onPick, onPair = { pairing = true })
        }
    }

    approval?.let { a ->
        val r = a.request
        val first = r.files.firstOrNull()?.name ?: "Files"
        AlertDialog(
            onDismissRequest = {},
            title = { Text("${r.from.name} wants to send ${Format.files(r.files.size)}") },
            text = {
                Text((if (r.files.size == 1) first else "$first and ${r.files.size - 1} more") + " · " + Format.bytes(r.totalBytes) +
                    (if (r.burst) "\n\nUnusually many transfers in the last minute, so ClickDrop is asking first." else "") +
                    "\n\nThey'll wait in your Inbox, unopened.")
            },
            confirmButton = { TextButton({ engine.answer(a.id, true) }) { Text("Accept") } },
            dismissButton = { TextButton({ engine.answer(a.id, false) }) { Text("Decline") } },
        )
    }
}
