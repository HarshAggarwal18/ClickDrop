package com.clickdrop.core

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList

@Serializable
data class TrustedDevice(
    @SerialName("pin") val pin: String,
    @SerialName("name") val name: String,
    @SerialName("kind") val kind: String = "device",
    @SerialName("port") val port: Int = ProtocolInfo.DEFAULT_PORT,
    /** Most recent first; only local-network addresses. */
    @SerialName("addresses") val addresses: List<String> = emptyList(),
    /** Receive files from this device without asking each time. */
    @SerialName("autoReceive") val autoReceive: Boolean = false,
    /** Accept copied text, links and images from this device. */
    @SerialName("clipboard") val clipboard: Boolean = true,
    @SerialName("pairedAt") val pairedAt: Long = System.currentTimeMillis(),
    @SerialName("lastSeen") val lastSeen: Long? = null,
) {
    val shortId: String get() = Pins.short(pin)
}

/** Paired devices, saved as JSON in the app's private storage. */
class TrustStore(private val file: File?) {
    private val lock = Any()
    private val devices = ArrayList<TrustedDevice>()
    private val listeners = CopyOnWriteArrayList<() -> Unit>()
    private val json = Json { ignoreUnknownKeys = true; prettyPrint = true; encodeDefaults = true }

    init {
        if (file != null && file.exists()) {
            try {
                devices.addAll(json.decodeFromString(ListSerializer(TrustedDevice.serializer()), file.readText()).filter { Pins.isWellFormed(it.pin) })
            } catch (_: Exception) {
                // A damaged file means no trusted devices; the user pairs again.
            }
        }
    }

    fun addListener(l: () -> Unit) { listeners.add(l) }
    fun removeListener(l: () -> Unit) { listeners.remove(l) }

    fun all(): List<TrustedDevice> = synchronized(lock) { devices.toList() }
    fun find(pin: String): TrustedDevice? = synchronized(lock) { devices.firstOrNull { Pins.equal(it.pin, pin) } }
    fun findByShortId(shortId: String): TrustedDevice? = synchronized(lock) { devices.firstOrNull { it.shortId == shortId } }
    fun isTrusted(pin: String) = find(pin) != null

    fun upsert(device: TrustedDevice) {
        synchronized(lock) {
            devices.removeAll { it.pin == device.pin }
            devices.add(device)
            save()
        }
        notifyChanged()
    }

    fun remove(pin: String): Boolean {
        val removed = synchronized(lock) { devices.removeAll { it.pin == pin }.also { if (it) save() } }
        if (removed) notifyChanged()
        return removed
    }

    fun update(pin: String, change: (TrustedDevice) -> TrustedDevice) {
        val found = synchronized(lock) {
            val i = devices.indexOfFirst { it.pin == pin }
            if (i >= 0) {
                devices[i] = change(devices[i])
                save()
            }
            i >= 0
        }
        if (found) notifyChanged()
    }

    fun recordAddress(pin: String, address: String, port: Int) = update(pin) { d ->
        d.copy(
            addresses = (listOf(address) + d.addresses.filter { it != address }).take(4),
            port = if (port in 1..65535) port else d.port,
            lastSeen = System.currentTimeMillis(),
        )
    }

    private fun notifyChanged() = listeners.forEach { runCatching { it() } }

    private fun save() {
        val f = file ?: return
        f.parentFile?.mkdirs()
        val tmp = File(f.path + ".tmp")
        tmp.writeText(json.encodeToString(ListSerializer(TrustedDevice.serializer()), devices))
        if (!tmp.renameTo(f)) {
            f.delete()
            tmp.renameTo(f)
        }
    }
}
