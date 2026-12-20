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
        }
    }

    companion object {
        const val ACCEPT = "com.clickdrop.app.ACCEPT"
        const val DECLINE = "com.clickdrop.app.DECLINE"
        const val CANCEL = "com.clickdrop.app.CANCEL"
        const val PAUSE = "com.clickdrop.app.PAUSE"
        const val RESUME = "com.clickdrop.app.RESUME"
        const val EXTRA_REQUEST = "request"
        const val EXTRA_ID = "id"
    }
}
