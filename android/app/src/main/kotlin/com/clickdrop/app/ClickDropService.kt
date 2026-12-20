package com.clickdrop.app

import android.app.Service
import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.util.Log
import android.widget.Toast
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.clickdrop.core.TransferSnapshot

/**
 * Keeps ClickDrop listening for your paired PC while the phone is in your pocket. A foreground service
 * (with its quiet "ready" notification) is how Android lets an app stay reachable; it does nothing until the
 * PC connects, and holds Wi-Fi and CPU awake only while a transfer is running.
 */
class ClickDropService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var networkCallback: ConnectivityManager.NetworkCallback? = null
    private val listener: (TransferSnapshot) -> Unit = { s -> main.post { onTransfer(s) } }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        goForeground()
        val engine = engine
        synchronized(engine.transferListeners) { engine.transferListeners.add(listener) }
        engine.ensureRunning()
        engine.announce()
        watchNetwork()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        goForeground()
        val engine = engine
        if (engine.trust.all().isEmpty() && intent?.action != ACTION_SEND) {
            stopSelf()
            return START_NOT_STICKY
        }
        when (intent?.action) {
            ACTION_SEND -> {
                val uris = buildList {
                    val clip = intent.clipData
                    if (clip != null) for (i in 0 until clip.itemCount) clip.getItemAt(i).uri?.let { add(it) }
                }
                try {
                    engine.send(uris, intent.getStringExtra(EXTRA_PIN))
                } catch (e: Exception) {
                    Toast.makeText(this, e.message ?: "Couldn't send.", Toast.LENGTH_LONG).show()
                }
            }
            else -> engine.ensureRunning()
        }
        return START_STICKY
    }

    private fun goForeground() {
        val engine = engine
        val target = engine.target()
        val paused = engine.paused.value
        val text = when {
            paused -> "Nothing can connect until you resume."
            target == null -> "Waiting for pairing"
            else -> "Paired with ${target.name} · encrypted, local network only"
        }
        val n = Notifications.status(this, text, paused)
        try {
            ServiceCompat.startForeground(this, Notifications.STATUS_ID, n,
                if (Build.VERSION.SDK_INT >= 29) ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE else 0)
        } catch (e: Exception) {
            Log.w(Engine.TAG, "Couldn't start in the foreground", e)
        }
    }

    private fun onTransfer(s: TransferSnapshot) {
        Notifications.transfer(this, s)
        val active = engine.transfers.value.any { !it.isFinished }
        if (active) holdAwake() else releaseAwake()
    }

    private fun holdAwake() {
        if (wakeLock == null) {
            wakeLock = (getSystemService(POWER_SERVICE) as PowerManager)
                .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "ClickDrop:transfer").apply { setReferenceCounted(false) }
        }
        wakeLock?.acquire(10 * 60 * 1000L)
        if (wifiLock == null) {
            val wifi = applicationContext.getSystemService(WIFI_SERVICE) as WifiManager
            @Suppress("DEPRECATION")
            val mode = if (Build.VERSION.SDK_INT >= 34) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wifiLock = wifi.createWifiLock(mode, "ClickDrop:transfer").apply { setReferenceCounted(false) }
        }
        if (wifiLock?.isHeld == false) wifiLock?.acquire()
    }

    private fun releaseAwake() {
        runCatching { if (wakeLock?.isHeld == true) wakeLock?.release() }
        runCatching { if (wifiLock?.isHeld == true) wifiLock?.release() }
    }

    /** When Wi-Fi comes back or changes, tell the PC where the phone is now. */
    private fun watchNetwork() {
        val cm = getSystemService(ConnectivityManager::class.java) ?: return
        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                main.postDelayed({ engine.announce() }, 1500)
            }
        }
        val request = NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET).build()
        runCatching { cm.registerNetworkCallback(request, callback) }.onSuccess { networkCallback = callback }
    }

    override fun onDestroy() {
        synchronized(engine.transferListeners) { engine.transferListeners.remove(listener) }
        networkCallback?.let { cb -> runCatching { getSystemService(ConnectivityManager::class.java)?.unregisterNetworkCallback(cb) } }
        releaseAwake()
        super.onDestroy()
    }

    companion object {
        const val ACTION_SEND = "com.clickdrop.app.SEND_FILES"
        const val EXTRA_PIN = "pin"

        /** Starts (or refreshes) the service if a PC is paired. */
        fun start(context: Context) {
            if (context.engine.trust.all().isEmpty()) return
            runCatching { ContextCompat.startForegroundService(context, Intent(context, ClickDropService::class.java)) }
                .onFailure { Log.w(Engine.TAG, "Couldn't start the service", it) }
        }

        fun refresh(context: Context) = start(context)

        fun stop(context: Context) {
            context.stopService(Intent(context, ClickDropService::class.java))
            NotificationManagerCompat.from(context).cancel(Notifications.STATUS_ID)
        }

        /** Hands the files (and the permission to read them) to the service, which keeps it while sending. */
        fun send(context: Context, uris: List<Uri>, pin: String?) {
            if (uris.isEmpty()) return
            val clip = ClipData.newRawUri("files", uris[0])
            for (u in uris.drop(1)) clip.addItem(ClipData.Item(u))
            val intent = Intent(context, ClickDropService::class.java)
                .setAction(ACTION_SEND)
                .putExtra(EXTRA_PIN, pin)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            intent.clipData = clip
            ContextCompat.startForegroundService(context, intent)
        }
    }
}
