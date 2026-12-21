package com.clickdrop.core

import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface

enum class CheckResult { OK, WARNING, PROBLEM }

data class CheckStep(val title: String, val detail: String, val result: CheckResult)

data class ConnectionReport(val steps: List<CheckStep>, val summary: String, val reachable: Boolean)

/**
 * "Check connection": finds out why the paired PC can't be reached and says what to do. Typical causes are
 * different networks and Wi-Fi that keeps devices apart (common on campus, office and public Wi-Fi).
 * Runs network calls: never call it on Android's main thread.
 */
object ConnectionCheck {
    data class Subnet(val name: String, val address: Inet4Address, val prefix: Int) {
        fun contains(other: InetAddress): Boolean {
            if (other !is Inet4Address) return false
            val mask = if (prefix <= 0) 0 else -1 shl (32 - prefix)
            return (toInt(address) and mask) == (toInt(other) and mask)
        }

        private fun toInt(a: Inet4Address) = a.address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 0xFF) }
    }

    fun localSubnets(): List<Subnet> = runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { it.isUp && !it.isLoopback }
            .flatMap { ni ->
                ni.interfaceAddresses.mapNotNull { ia ->
                    val a = ia.address as? Inet4Address ?: return@mapNotNull null
                    if (!LocalNetwork.isLocal(a)) null else Subnet(ni.name, a, ia.networkPrefixLength.toInt().takeIf { it in 1..32 } ?: 24)
                }
            }
    }.getOrDefault(emptyList())

    fun run(node: ClickDropNode, peer: TrustedDevice): ConnectionReport {
        val steps = ArrayList<CheckStep>()
        val mine = localSubnets()
        if (mine.isEmpty()) {
            steps.add(CheckStep("This phone is on a local network", "No Wi-Fi or hotspot connection with a local address.", CheckResult.PROBLEM))
            return ConnectionReport(steps, "Connect to Wi-Fi, or turn on your hotspot and connect the PC to it, then check again.", false)
        }
        steps.add(CheckStep("This phone is on a local network",
            mine.take(3).joinToString(", ") { "${it.address.hostAddress} (${it.name})" }, CheckResult.OK))

        val known = peer.addresses.mapNotNull { runCatching { InetAddress.getByName(it) }.getOrNull() }.filterIsInstance<Inet4Address>()
        val same: Boolean? = if (known.isEmpty()) null else known.any { ip -> mine.any { it.contains(ip) } }
        steps.add(when (same) {
            true -> CheckStep("Same network as ${peer.name}", "Last seen at ${known[0].hostAddress}.", CheckResult.OK)
            false -> CheckStep("Same network as ${peer.name}", "Last seen at ${known[0].hostAddress}, which is a different network.", CheckResult.WARNING)
            null -> CheckStep("Same network as ${peer.name}", "Not seen on this network yet.", CheckResult.WARNING)
        })

        val started = System.nanoTime()
        val reachable = runCatching { node.ping(peer.pin) }.getOrDefault(false)
        val ms = (System.nanoTime() - started) / 1_000_000
        steps.add(if (reachable) CheckStep("${peer.name} answers", "In $ms ms, encrypted and verified.", CheckResult.OK)
            else CheckStep("${peer.name} answers", "No answer.", CheckResult.PROBLEM))

        val summary = when {
            reachable -> "Everything works."
            same == true -> "Both are on the same network but can't reach each other. Many campus, office and public Wi-Fi networks block this. " +
                "Turn on this phone's hotspot and connect ${peer.name} to it. On the PC, also check that ClickDrop is running and the network is set to Private."
            same == false -> "Connect both to the same Wi-Fi, or turn on this phone's hotspot and connect ${peer.name} to it."
            else -> "Make sure ClickDrop is running on ${peer.name} and both are on the same Wi-Fi or hotspot."
        }
        return ConnectionReport(steps, summary, reachable)
    }
}
