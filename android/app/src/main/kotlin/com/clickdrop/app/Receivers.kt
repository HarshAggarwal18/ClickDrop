package com.clickdrop.app

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/** Starts ClickDrop after a restart or an update, if a PC is paired. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
            ClickDropService.start(context)
        }
    }
}

/** Buttons in ClickDrop's own notifications. Not exported: other apps can't press them. */
class ActionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val engine = context.engine
        when (intent.action) {
            ACCEPT -> engine.answer(intent.getIntExtra(EXTRA_REQUEST, -1), true)
            DECLINE -> engine.answer(intent.getIntExtra(EXTRA_REQUEST, -1), false)
            CANCEL -> intent.getStringExtra(EXTRA_ID)?.let { engine.cancel(it) }
            PAUSE -> { engine.pause(); ClickDropService.refresh(context) }
            RESUME -> { engine.resume(); ClickDropService.start(context) }
            STOP_SHARING -> engine.sharing.turnOff()
            COPY_CLIP -> {
                val ok = engine.copyLatest()
                // Android 13+ shows its own "Copied" confirmation.
                if (!ok || android.os.Build.VERSION.SDK_INT < 33) {
                    android.widget.Toast.makeText(context, if (ok) "Copied" else "That item has expired. Share it again from the PC.",
                        android.widget.Toast.LENGTH_SHORT).show()
                }
            }
        }
    }

    companion object {
        const val ACCEPT = "com.clickdrop.app.ACCEPT"
        const val DECLINE = "com.clickdrop.app.DECLINE"
        const val CANCEL = "com.clickdrop.app.CANCEL"
        const val PAUSE = "com.clickdrop.app.PAUSE"
        const val RESUME = "com.clickdrop.app.RESUME"
        const val COPY_CLIP = "com.clickdrop.app.COPY_CLIP"
        const val STOP_SHARING = "com.clickdrop.app.STOP_SHARING"
        const val EXTRA_REQUEST = "request"
        const val EXTRA_ID = "id"
    }
}
