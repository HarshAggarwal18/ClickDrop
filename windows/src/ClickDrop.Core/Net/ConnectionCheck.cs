using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Node;
using ClickDrop.Core.Trust;

namespace ClickDrop.Core.Net;

public enum CheckResult
{
    Ok,
    Warning,
    Problem,
}

public sealed record CheckStep(string Title, string Detail, CheckResult Result);

public sealed record ConnectionReport(IReadOnlyList<CheckStep> Steps, string Summary, bool Reachable);

/// <summary>
/// "Check connection": finds out why a paired device can't be reached and says what to do. Typical causes are
/// different networks, Wi-Fi that keeps devices apart (common on campus, office and public Wi-Fi) and, on Windows,
/// a network marked Public so the firewall blocks the phone.
/// </summary>
public static class ConnectionCheck
{
    public static async Task<ConnectionReport> RunAsync(ClickDropNode node, TrustedDevice peer, bool? onPublicNetwork, CancellationToken ct)
    {
        var steps = new List<CheckStep>();
        var mine = LocalSubnets();
        if (mine.Count == 0)
        {
            steps.Add(new("This device is on a local network", "No Wi-Fi or Ethernet connection with a local address.", CheckResult.Problem));
            return new(steps, "Connect to Wi-Fi (or your phone's hotspot) and check again.", false);
        }
        steps.Add(new("This device is on a local network",
            string.Join(", ", mine.Select(s => $"{s.Address} ({s.Name})").Distinct().Take(3)), CheckResult.Ok));

        var known = peer.Addresses.Select(a => IPAddress.TryParse(a, out IPAddress? ip) ? ip : null).Where(ip => ip is not null).Cast<IPAddress>().ToList();
        bool? sameNetwork = known.Count == 0 ? null : known.Any(ip => mine.Any(s => s.Contains(ip)));
        steps.Add(sameNetwork switch
        {
            true => new($"Same network as {peer.Name}", $"Last seen at {known[0]}.", CheckResult.Ok),
            false => new($"Same network as {peer.Name}", $"Last seen at {known[0]}, which is a different network.", CheckResult.Warning),
            _ => new($"Same network as {peer.Name}", "Not seen on this network yet.", CheckResult.Warning),
        });

        if (onPublicNetwork == true)
        {
            steps.Add(new("Network type", "Windows treats this network as Public, so its firewall can block the phone.", CheckResult.Warning));
        }

        var watch = Stopwatch.StartNew();
        bool reachable;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            try { reachable = await node.PingAsync(peer.Pin, cts.Token).ConfigureAwait(false); }
            catch (Exception) { reachable = false; }
        }
        watch.Stop();
        steps.Add(reachable
            ? new($"{peer.Name} answers", $"In {watch.ElapsedMilliseconds} ms, encrypted and verified.", CheckResult.Ok)
            : new($"{peer.Name} answers", "No answer.", CheckResult.Problem));

        string summary = reachable ? "Everything works." : (sameNetwork, onPublicNetwork) switch
        {
            (_, true) => "Mark this network as Private in Windows (Settings › Network & internet › your network › Private), then check again. " +
                         "If it still fails, use your phone's hotspot.",
            (true, _) => $"Both are on the same network but can't reach each other. Many campus, office and public Wi-Fi networks block this. " +
                         $"Turn on your phone's hotspot and connect this PC to it, and make sure ClickDrop is open on {peer.Name}.",
            (false, _) => $"Connect both to the same Wi-Fi, or connect this PC to your phone's hotspot.",
            _ => $"Make sure ClickDrop is open on {peer.Name} and both are on the same Wi-Fi or hotspot.",
        };
        return new(steps, summary, reachable);
    }

    /// <summary>A local IPv4 network this device is on.</summary>
    public sealed record Subnet(string Name, IPAddress Address, IPAddress Mask)
    {
        public bool Contains(IPAddress other)
        {
            if (other.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] a = Address.GetAddressBytes(), b = other.GetAddressBytes(), m = Mask.GetAddressBytes();
            for (int i = 0; i < 4; i++) if ((a[i] & m[i]) != (b[i] & m[i])) return false;
            return true;
        }
    }

    public static List<Subnet> LocalSubnets()
    {
        var list = new List<Subnet>();
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || !LocalNetwork.IsLocal(u.Address)) continue;
                    IPAddress mask = u.IPv4Mask is { } m && !m.Equals(IPAddress.Any) ? m : IPAddress.Parse("255.255.255.0");
                    list.Add(new(ni.Name, u.Address, mask));
                }
            }
        }
        catch (Exception)
        {
            // Some virtual adapters throw; what was collected is enough.
        }
        return list;
    }
}
