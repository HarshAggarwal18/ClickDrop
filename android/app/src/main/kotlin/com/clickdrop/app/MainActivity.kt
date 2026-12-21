package com.clickdrop.app

import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.launch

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
    private var browsing by mutableStateOf(false)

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

    // A folder the PC may browse: Android grants read access to that folder only (kept until you remove it).
    private val pickBrowseFolder = registerForActivityResult(ActivityResultContracts.OpenDocumentTree()) { tree ->
        if (tree != null) engine.addBrowseFolder(tree)
    }

    private var pendingVerify: ((String?) -> Unit)? = null
    private val confirmCredential = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { r ->
        pendingVerify?.invoke(if (r.resultCode == RESULT_OK) null else "Not confirmed, so nothing changed.")
        pendingVerify = null
    }

    /**
     * Fingerprint, face or the screen lock. A screen lock is required: browsing switches off when the phone
     * locks, which means nothing without one.
     */
    @androidx.annotation.VisibleForTesting
    internal fun verifyOwner(title: String, done: (String?) -> Unit) {
        val keyguard = getSystemService(android.app.KeyguardManager::class.java)
        if (keyguard?.isDeviceSecure != true) {
            done("Set a screen lock (PIN, pattern or password) in your phone's settings first. Browsing switches off when the phone locks, so it needs one.")
            return
        }
        if (Build.VERSION.SDK_INT >= 28) {
            val builder = android.hardware.biometrics.BiometricPrompt.Builder(this).setTitle(title).setSubtitle("Confirm it's you")
            if (Build.VERSION.SDK_INT >= 30) {
                builder.setAllowedAuthenticators(android.hardware.biometrics.BiometricManager.Authenticators.BIOMETRIC_STRONG or
                    android.hardware.biometrics.BiometricManager.Authenticators.DEVICE_CREDENTIAL)
            } else {
                @Suppress("DEPRECATION") builder.setDeviceCredentialAllowed(true)
            }
            // Answer once only: some phones report an error after success when the prompt closes.
            var answered = false
            val once: (String?) -> Unit = { problem -> if (!answered) { answered = true; done(problem) } }
            try {
                builder.build().authenticate(android.os.CancellationSignal(), mainExecutor,
                    object : android.hardware.biometrics.BiometricPrompt.AuthenticationCallback() {
                        override fun onAuthenticationSucceeded(result: android.hardware.biometrics.BiometricPrompt.AuthenticationResult?) = once(null)
                        override fun onAuthenticationError(code: Int, message: CharSequence?) = once("Not confirmed: $message")
                    })
            } catch (e: Exception) {
                once("Couldn't ask for your fingerprint or screen lock (${e.javaClass.simpleName}). Nothing was turned on.")
            }
        } else {
            @Suppress("DEPRECATION")
            val intent = keyguard.createConfirmDeviceCredentialIntent(title, "Confirm it's you")
            if (intent == null) { done(null); return }
            pendingVerify = done
            confirmCredential.launch(intent)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        // A finished update leaves its APK behind; the new version tidies it up.
        if (savedInstanceState == null) Updater.clear(this)
        tab = savedInstanceState?.getInt(EXTRA_TAB) ?: intent.getIntExtra(EXTRA_TAB, 0)
        browsing = savedInstanceState?.getBoolean(EXTRA_BROWSE) ?: intent.getBooleanExtra(EXTRA_BROWSE, false)
        val engine = engine
        if (engine.trust.all().isNotEmpty()) ClickDropService.start(this)
        if (Build.VERSION.SDK_INT >= 33 && !engine.askedForNotifications) {
            engine.askedForNotifications = true
            notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
        setContent {
            ClickDropTheme {
                androidx.compose.runtime.CompositionLocalProvider(com.clickdrop.app.ui.LocalPhoneActions provides com.clickdrop.app.ui.PhoneActions(
                    { runCatching { pickBrowseFolder.launch(null) } }, ::verifyOwner)) {
                Root(engine, tab, { tab = it }, browsing, { browsing = it }, ::startScan, { pick.launch(arrayOf("*/*")) }, {
                    pickMedia.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo))
                }, { runCatching { pickFolder.launch(null) } })
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        tab = intent.getIntExtra(EXTRA_TAB, tab)
        if (intent.getBooleanExtra(EXTRA_BROWSE, false)) browsing = true
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt(EXTRA_TAB, tab)
        outState.putBoolean(EXTRA_BROWSE, browsing)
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
        lifecycleScope.launch { Updater.dailyCheck(applicationContext)?.let { Notifications.update(applicationContext, it.version) } }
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
        const val EXTRA_BROWSE = "browse"
    }
}

@Composable
private fun Root(engine: Engine, tab: Int, onTab: (Int) -> Unit, browsing: Boolean, onBrowsing: (Boolean) -> Unit, onScan: () -> Unit, onPick: () -> Unit, onPickMedia: () -> Unit, onPickFolder: () -> Unit) {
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
            if (!showPair && !history && !browsing) {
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
        } else if (browsing) {
            com.clickdrop.app.ui.BrowsePcScreen(engine, padding, onClose = { onBrowsing(false) })
        } else if (history) {
            com.clickdrop.app.ui.HistoryScreen(engine, padding, onClose = { history = false })
        } else when (tab) {
            1 -> InboxScreen(engine, padding)
            2 -> SettingsScreen(engine, padding, onPair = { pairing = true })
            else -> HomeScreen(engine, padding, onSend = onPick, onSendMedia = onPickMedia, onSendFolder = onPickFolder, onPair = { pairing = true },
                onHistory = { history = true }, onBrowse = { onBrowsing(true) })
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
