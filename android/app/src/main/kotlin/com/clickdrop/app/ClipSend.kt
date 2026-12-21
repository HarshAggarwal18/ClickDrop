package com.clickdrop.app

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import androidx.activity.ComponentActivity

/**
 * An invisible window that reads the clipboard and sends it to the PC. Android 10+ only lets an app read the
 * clipboard while one of its windows has focus, so the tile and the app shortcut open this for a moment.
 * Not exported: other apps can't make ClickDrop send your clipboard.
 */
class ClipSendActivity : ComponentActivity() {
    private var done = false

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || done) return
        done = true
        val clip = PhoneClipboard.read(this)
        val app = applicationContext
        engine.shareClip(clip) { _, message -> toast(app, message) }
        finish()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (engine.trust.all().isEmpty()) {
            toast(applicationContext, "Pair ClickDrop with your PC first.")
            startActivity(Intent(this, MainActivity::class.java))
            done = true
            finish()
        }
    }

    companion object {
        fun intent(context: Context) = Intent(context, ClipSendActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION)

        fun toast(context: Context, text: String) =
            Handler(Looper.getMainLooper()).post { Toast.makeText(context, text, Toast.LENGTH_SHORT).show() }
    }
}

/** Quick Settings tile: "Send copied". One tap shares what you copied with your PC. */
class ClipTileService : TileService() {
    override fun onStartListening() {
        super.onStartListening()
        val tile = qsTile ?: return
        val paired = engine.trust.all().isNotEmpty()
        tile.state = if (paired) Tile.STATE_INACTIVE else Tile.STATE_UNAVAILABLE
        if (Build.VERSION.SDK_INT >= 29) tile.subtitle = if (paired) engine.target()?.name else "Not paired"
        tile.updateTile()
    }

    override fun onClick() {
        super.onClick()
        val launch = {
            val intent = ClipSendActivity.intent(this)
            if (Build.VERSION.SDK_INT >= 34) {
                startActivityAndCollapse(PendingIntent.getActivity(this, 7, intent, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            } else {
                @Suppress("DEPRECATION")
                startActivityAndCollapse(intent)
            }
        }
        if (isLocked) unlockAndRun(launch) else launch()
    }
}
