package com.clickdrop.app

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/**
 * Updates from ClickDrop's GitHub releases, so you never hunt for a new APK. The only internet ClickDrop uses,
 * and only when you check (or once a day if you allow it). Nothing about you or your devices is sent.
 *
 * An update must pass two checks before Android is asked to install it:
 *  1. its SHA-256 matches the release's SHA256SUMS.txt (a complete, uncorrupted download), and
 *  2. it's signed with the same key as the ClickDrop you have. Android enforces this too, which is what keeps
 *     anyone without the key from replacing ClickDrop, even if they could change the download.
 */
object Updater {
    private const val LATEST = "https://api.github.com/repos/HarshAggarwal18/ClickDrop/releases/latest"
    private const val APK = "ClickDrop.apk"
    private const val SUMS = "SHA256SUMS.txt"

    data class Release(val version: String, val apkUrl: String, val sumsUrl: String, val size: Long)

    sealed interface Outcome {
        data object UpToDate : Outcome
        data class Ready(val release: Release, val apk: File) : Outcome
        /** Built with a different key from the installed app: Android will only take it after one uninstall. */
        data class NewKey(val release: Release) : Outcome
    }

    private fun prefs(context: Context) = context.getSharedPreferences("updates", Context.MODE_PRIVATE)

    fun autoCheck(context: Context) = prefs(context).getBoolean("auto", true)
    fun setAutoCheck(context: Context, on: Boolean) = prefs(context).edit().putBoolean("auto", on).apply()

    /** "1.10.0" > "1.9.2"; a leading "v" is ignored. */
    fun isNewer(candidate: String, current: String): Boolean {
        fun parts(v: String) = v.trim().removePrefix("v").split('.', '-').take(3).map { it.toIntOrNull() ?: 0 }
        val a = parts(candidate); val b = parts(current)
        for (i in 0 until 3) {
            val x = a.getOrElse(i) { 0 }; val y = b.getOrElse(i) { 0 }
            if (x != y) return x > y
        }
        return false
    }

    suspend fun latest(): Release = withContext(Dispatchers.IO) {
        val json = JSONObject(String(get(LATEST, 1_000_000), Charsets.UTF_8))
        val tag = json.getString("tag_name")
        val assets = json.getJSONArray("assets")
        var apk: String? = null; var sums: String? = null; var size = 0L
        for (i in 0 until assets.length()) {
            val a = assets.getJSONObject(i)
            when (a.getString("name")) {
                APK -> { apk = a.getString("browser_download_url"); size = a.optLong("size") }
                SUMS -> sums = a.getString("browser_download_url")
            }
        }
        if (apk == null || sums == null) throw IOException("The latest release has no phone app yet. Try again in a few minutes.")
        Release(tag.removePrefix("v"), apk, sums, size)
    }

    /** Daily background check from [MainActivity]: returns a newer release, or null. Never throws. */
    suspend fun dailyCheck(context: Context): Release? {
        val p = prefs(context)
        if (!autoCheck(context) || System.currentTimeMillis() - p.getLong("last", 0) < 24 * 3_600_000L) return null
        return runCatching {
            latest().also { p.edit().putLong("last", System.currentTimeMillis()).apply() }
                .takeIf { isNewer(it.version, BuildConfig.VERSION_NAME) && p.getString("told", "") != it.version }
                ?.also { p.edit().putString("told", it.version).apply() }
        }.getOrNull()
    }

    /** Checks, downloads and verifies. [progress] gets 0..1 while downloading. */
    suspend fun prepare(context: Context, progress: (Float) -> Unit): Outcome = withContext(Dispatchers.IO) {
        val release = latest()
        if (!isNewer(release.version, BuildConfig.VERSION_NAME)) return@withContext Outcome.UpToDate
        val expected = String(get(release.sumsUrl, 100_000), Charsets.UTF_8).lineSequence()
            .map { it.trim().split(Regex("\\s+\\*?")) }
            .firstOrNull { it.size == 2 && it[1] == APK }?.get(0)?.lowercase()
            ?: throw IOException("The release has no checksum for the phone app.")
        val dir = File(context.cacheDir, "update").apply { deleteRecursively(); mkdirs() }
        val file = File(dir, "ClickDrop-${release.version}.apk")
        val actual = download(release.apkUrl, file, release.size, progress)
        if (actual != expected) {
            file.delete()
            throw IOException("The download didn't match its checksum, so it was deleted. Try again.")
        }
        if (sameSigner(context, file) == false) {
            file.delete()
            return@withContext Outcome.NewKey(release)
        }
        Outcome.Ready(release, file)
    }

    /** Hands the verified APK to Android's installer, which shows its own "Update" screen. */
    fun install(context: Context, apk: File) {
        val uri = FileProvider.getUriForFile(context, context.packageName + ".files", apk)
        context.startActivity(Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK))
    }

    fun clear(context: Context) { File(context.cacheDir, "update").deleteRecursively() }

    /** True when the APK carries the installed app's signing key, false when it doesn't, null when Android can't say. */
    @Suppress("DEPRECATION")
    fun sameSigner(context: Context, apk: File): Boolean? {
        val pm = context.packageManager
        fun certs(info: PackageInfo?): Set<String>? {
            if (info == null) return null
            val sigs = if (Build.VERSION.SDK_INT >= 28) info.signingInfo?.apkContentsSigners else info.signatures
            return sigs?.map { sha256(it.toByteArray()) }?.toSet()?.takeIf { it.isNotEmpty() }
        }
        val flags = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val mine = certs(runCatching { pm.getPackageInfo(context.packageName, flags) }.getOrNull()) ?: return null
        val theirs = certs(runCatching { pm.getPackageArchiveInfo(apk.path, flags) }.getOrNull()) ?: return null
        return mine == theirs
    }

    private fun sha256(bytes: ByteArray) =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

    private fun open(url: String): HttpURLConnection {
        val c = URL(url).openConnection() as HttpURLConnection
        c.connectTimeout = 15_000
        c.readTimeout = 30_000
        c.instanceFollowRedirects = true
        c.setRequestProperty("User-Agent", "ClickDrop")
        c.setRequestProperty("Accept", "application/vnd.github+json, application/octet-stream")
        if (c.responseCode !in 200..299) {
            c.disconnect()
            throw IOException(if (c.responseCode == 403 || c.responseCode == 429) "GitHub is busy. Try again in a few minutes."
                              else "Couldn't reach GitHub (${c.responseCode}).")
        }
        return c
    }

    private fun get(url: String, limit: Int): ByteArray {
        val c = open(url)
        try {
            val out = java.io.ByteArrayOutputStream()
            c.inputStream.use { input ->
                val buf = ByteArray(16 * 1024)
                while (true) {
                    val n = input.read(buf)
                    if (n < 0) break
                    out.write(buf, 0, n)
                    if (out.size() > limit) throw IOException("Unexpected answer from GitHub.")
                }
            }
            return out.toByteArray()
        } finally { c.disconnect() }
    }

    private fun download(url: String, to: File, size: Long, progress: (Float) -> Unit): String {
        val c = open(url)
        val digest = MessageDigest.getInstance("SHA-256")
        try {
            var done = 0L
            c.inputStream.use { input ->
                to.outputStream().use { out ->
                    val buf = ByteArray(64 * 1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        out.write(buf, 0, n); digest.update(buf, 0, n); done += n
                        if (done > 200L * 1024 * 1024) throw IOException("The download is far larger than expected.")
                        if (size > 0) progress((done.toFloat() / size).coerceIn(0f, 1f))
                    }
                }
            }
        } finally { c.disconnect() }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }
}
