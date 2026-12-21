package com.clickdrop.app

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.clickdrop.core.ClipItem
import com.clickdrop.core.ClipKind
import com.clickdrop.core.ClipRules
import com.clickdrop.core.IncomingRequest
import com.clickdrop.core.Reasons
import com.clickdrop.core.TransferDirection
import com.clickdrop.core.TransferSnapshot
import com.clickdrop.core.TransferState

object Notifications {
    const val STATUS_ID = 1
    private const val CH_STATUS = "status"
    private const val CH_PROGRESS = "progress"
    private const val CH_DONE = "done"
    private const val CH_REQUESTS = "requests"
    private const val CH_CLIPS = "clips"
    private const val CH_UPDATES = "updates"
    private const val UPDATE_ID = 4200
    private const val CLIP_ID = 4000
    private const val CH_SHARING = "sharing"
    private const val SHARING_ID = 4100
    private const val BRAND = 0xFFF29400.toInt() // amber, a shade deeper so it reads on white

    fun createChannels(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java)
        nm.createNotificationChannels(listOf(
            NotificationChannel(CH_STATUS, "Ready to receive", NotificationManager.IMPORTANCE_MIN).apply {
                description = "Shown while ClickDrop keeps the connection to your PC ready."
                setShowBadge(false)
            },
            NotificationChannel(CH_PROGRESS, "Transfers in progress", NotificationManager.IMPORTANCE_LOW).apply { setShowBadge(false) },
            NotificationChannel(CH_DONE, "Finished transfers", NotificationManager.IMPORTANCE_DEFAULT),
            NotificationChannel(CH_REQUESTS, "Requests to send you files", NotificationManager.IMPORTANCE_HIGH),
            NotificationChannel(CH_SHARING, "Your PC can browse this phone", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Shown the whole time your PC can look through the folders you shared."
                setShowBadge(false)
            },
            NotificationChannel(CH_UPDATES, "Updates", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "When a new version of ClickDrop is out."
            },
            NotificationChannel(CH_CLIPS, "Copied on your PC", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Text and links sent from your PC with Ctrl+Shift+C."
            },
        ))
    }

    private fun openApp(context: Context, tab: Int = 0): PendingIntent =
        PendingIntent.getActivity(context, 100 + tab,
            Intent(context, MainActivity::class.java).putExtra(MainActivity.EXTRA_TAB, tab).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    private fun action(context: Context, code: Int, intent: Intent): PendingIntent =
        PendingIntent.getBroadcast(context, code, intent.setClass(context, ActionReceiver::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    fun status(context: Context, text: String, paused: Boolean): Notification =
        NotificationCompat.Builder(context, CH_STATUS)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle(if (paused) "ClickDrop is paused" else "ClickDrop is ready")
            .setContentText(text)
            .setOngoing(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .setContentIntent(openApp(context))
            .addAction(0, "Send copied", PendingIntent.getActivity(context, 9, ClipSendActivity.intent(context),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
            .addAction(0, if (paused) "Resume" else "Pause",
                action(context, 1, Intent(if (paused) ActionReceiver.RESUME else ActionReceiver.PAUSE)))
            .build()

    private fun allowed(context: Context) = Build.VERSION.SDK_INT < 33 ||
        ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    @Suppress("MissingPermission")
    private fun post(context: Context, id: Int, n: Notification) {
        if (allowed(context)) runCatching { NotificationManagerCompat.from(context).notify(id, n) }
    }

    private fun idOf(transferId: String) = 1000 + (transferId.hashCode() and 0x3fffffff) % 100_000

    fun transfer(context: Context, s: TransferSnapshot) {
        val id = idOf(s.id)
        val outgoing = s.direction == TransferDirection.OUTGOING
        val first = s.files.firstOrNull()?.name ?: "Files"
        val what = if (s.files.size <= 1) first else "$first and ${s.files.size - 1} more"
        val nm = NotificationManagerCompat.from(context)
        if (!s.isFinished) {
            val pct = if (s.totalBytes > 0) (100 * s.bytesDone / s.totalBytes).toInt() else 0
            val detail = when (s.state) {
                TransferState.TRANSFERRING -> "${Format.bytes(s.bytesDone)} of ${Format.bytes(s.totalBytes)} · ${Format.speed(s.bytesPerSecond)}" +
                    (s.secondsLeft?.let { " · ${Format.duration(it)} left" } ?: "")
                TransferState.WAITING_FOR_APPROVAL -> if (outgoing) "Waiting for the PC to accept" else "Waiting for you to accept"
                else -> "Connecting…"
            }
            post(context, id, NotificationCompat.Builder(context, CH_PROGRESS)
                .setSmallIcon(R.drawable.ic_notification)
                .setColor(BRAND)
                .setContentTitle(if (outgoing) "Sending to ${s.peerName}" else "Receiving from ${s.peerName}")
                .setContentText(detail)
                .setSubText(what)
                .setProgress(100, pct, s.state != TransferState.TRANSFERRING)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setSilent(true)
                .setContentIntent(openApp(context))
                .addAction(0, "Cancel", action(context, id, Intent(ActionReceiver.CANCEL).putExtra(ActionReceiver.EXTRA_ID, s.id)))
                .build())
            return
        }
        nm.cancel(id)
        if (s.state == TransferState.CANCELED) return
        val ok = s.state == TransferState.DONE
        val held = s.files.count { it.held }
        val title = when {
            ok && outgoing -> "Sent to ${s.peerName}"
            ok -> "Received ${Format.files(s.files.size)} from ${s.peerName}"
            s.state == TransferState.PARTLY_DONE -> "Some files didn't arrive"
            outgoing -> "Couldn't send to ${s.peerName}"
            else -> "Couldn't receive from ${s.peerName}"
        }
        val text = when {
            ok && !outgoing && held > 0 -> "In your ClickDrop Inbox. $held to check before opening."
            ok && !outgoing -> "In your ClickDrop Inbox · checked against the original"
            ok -> "$what · checked on the PC"
            else -> Reasons.describe(s.error ?: s.files.firstOrNull { it.reason != null }?.reason)
        }
        post(context, id, NotificationCompat.Builder(context, CH_DONE)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setAutoCancel(true)
            .setSilent(outgoing && ok)
            .setContentIntent(openApp(context, if (outgoing) 0 else 1))
            .build())
    }

    fun showApproval(context: Context, id: Int, r: IncomingRequest, quiet: Boolean = false) {
        val first = r.files.firstOrNull()?.name ?: "Files"
        val what = (if (r.files.size == 1) first else "$first and ${r.files.size - 1} more") + " · " + Format.bytes(r.totalBytes)
        val text = if (r.burst) "$what\nUnusually many transfers in the last minute, so ClickDrop is asking first." else what
        post(context, 500 + id, NotificationCompat.Builder(context, CH_REQUESTS)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle("${r.from.name} wants to send ${Format.files(r.files.size)}")
            .setContentText(what)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setOngoing(true)
            .setSilent(quiet)
            .setContentIntent(openApp(context))
            .addAction(0, "Decline", action(context, 2000 + id, Intent(ActionReceiver.DECLINE).putExtra(ActionReceiver.EXTRA_REQUEST, id)))
            .addAction(0, "Accept", action(context, 3000 + id, Intent(ActionReceiver.ACCEPT).putExtra(ActionReceiver.EXTRA_REQUEST, id)))
            .build())
    }

    /**
     * Something the PC shared: one notification, replaced by each newer item so an older one is never offered.
     * Links get an Open button; nothing opens unless you tap it. Images aren't previewed.
     */
    fun clip(context: Context, item: ClipItem, minutes: Int, quiet: Boolean, copied: Boolean = false) {
        val ready = if (copied) "On your clipboard, paste anywhere" else "tap Copy, then paste anywhere"
        val (title, text) = when (item.kind) {
            ClipKind.LINK -> "Link from ${item.fromName}" to (Format.describeLink(item.text ?: "") + (if (copied) " · On your clipboard. Open it?" else " · Open it?"))
            ClipKind.IMAGE -> "Image from ${item.fromName}" to "${Format.bytes((item.image?.size ?: 0).toLong())} · $ready"
            ClipKind.TEXT -> "Text from ${item.fromName}" to (if (copied) "$ready\n" else "") + Format.preview(item.text ?: "", 300)
        }
        val b = NotificationCompat.Builder(context, CH_CLIPS)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setAutoCancel(true)
            .setSilent(quiet)
            .setTimeoutAfter(minutes * 60_000L)
            // On the lock screen only "Shared from PC" shows, never the content.
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPublicVersion(NotificationCompat.Builder(context, CH_CLIPS)
                .setSmallIcon(R.drawable.ic_notification).setColor(BRAND)
                .setContentTitle("ClickDrop").setContentText("Something shared from ${item.fromName}").build())
            .setContentIntent(openApp(context))
        val url = item.text?.trim()
        if (item.kind == ClipKind.LINK && ClipRules.isLink(url)) {
            val open = Intent(Intent.ACTION_VIEW, Uri.parse(url)).addCategory(Intent.CATEGORY_BROWSABLE).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            b.addAction(0, "Open", PendingIntent.getActivity(context, CLIP_ID, open, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
        }
        b.addAction(0, if (copied) "Copy again" else "Copy", action(context, CLIP_ID + 1, Intent(ActionReceiver.COPY_CLIP)))
        post(context, CLIP_ID, b.build())
    }

    /** Stays up the whole time the PC can browse; one tap turns it off. */
    fun sharing(context: Context, pcName: String, until: Long) {
        val time = java.text.DateFormat.getTimeInstance(java.text.DateFormat.SHORT).format(java.util.Date(until))
        post(context, SHARING_ID, NotificationCompat.Builder(context, CH_SHARING)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle("$pcName can browse your shared folders")
            .setContentText("Read-only, until $time or until your screen turns off.")
            .setOngoing(true)
            .setSilent(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(openApp(context, 2))
            .addAction(0, "Turn off", action(context, 7, Intent(ActionReceiver.STOP_SHARING)))
            .build())
    }

    fun cancelSharing(context: Context) = NotificationManagerCompat.from(context).cancel(SHARING_ID)

    fun update(context: Context, version: String) = post(context, UPDATE_ID,
        NotificationCompat.Builder(context, CH_UPDATES)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(BRAND)
            .setContentTitle("ClickDrop $version is out")
            .setContentText("Open Settings › Updates to install it. Your pairing stays.")
            .setAutoCancel(true)
            .setContentIntent(openApp(context, 2))
            .build())

    fun cancelClip(context: Context) = NotificationManagerCompat.from(context).cancel(CLIP_ID)

    fun cancelApproval(context: Context, id: Int) = NotificationManagerCompat.from(context).cancel(500 + id)
}
