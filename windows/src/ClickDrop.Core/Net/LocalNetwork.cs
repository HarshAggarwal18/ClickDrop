using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ClickDrop.Core.Net;

public static class LocalNetwork
{
    /// <summary>
    /// True for addresses that can only be on a local network: private IPv4 ranges, link-local and loopback.
    /// ClickDrop refuses to talk to anything else, so it never reaches over the internet.
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = address.GetAddressBytes();
            bool linkLocal = b[0] == 0xfe && (b[1] & 0xc0) == 0x80;
            bool uniqueLocal = (b[0] & 0xfe) == 0xfc;
            return linkLocal || uniqueLocal;
        }
        return false;
    }

    public static bool TryParseLocal(string? text, out IPAddress address)
    {
        address = IPAddress.None;
        if (text is null || !IPAddress.TryParse(text, out IPAddress? parsed)) return false;
        if (!IsLocal(parsed)) return false;
        address = parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed;
        return true;
    }

    /// <summary>This machine's local IPv4 addresses on interfaces that are up, best first.</summary>
    public static IReadOnlyList<IPAddress> LocalIPv4Addresses()
    {
        var result = new List<(IPAddress Address, int Rank)>();
        foreach (NetworkInterface nic in SafeInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            string desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
            bool virtualAdapter = desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("hyper-v")
                || desc.Contains("vethernet") || desc.Contains("wsl") || desc.Contains("docker") || desc.Contains("vpn");
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                           && !g.Address.Equals(IPAddress.Any));
            foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (!IsLocal(ua.Address) || IPAddress.IsLoopback(ua.Address)) continue;
                int rank = (virtualAdapter ? 10 : 0) + (hasGateway ? 0 : 5)
                         + (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1);
                result.Add((ua.Address, rank));
            }
        }
        return result.OrderBy(r => r.Rank).Select(r => r.Address).Distinct().ToList();
    }

    /// <summary>Directed broadcast addresses of the local IPv4 networks, plus the limited broadcast address.</summary>
    public static IReadOnlyList<IPAddress> BroadcastAddresses()
    {
        var result = new List<IPAddress>();
        foreach (NetworkInterface nic in SafeInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || !IsLocal(ua.Address) || IPAddress.IsLoopback(ua.Address)) continue;
                int prefix = ua.PrefixLength;
                if (prefix <= 0 || prefix >= 31) continue;
                uint ip = ToUInt(ua.Address);
                uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
                result.Add(FromUInt(ip | ~mask));
            }
        }
        result.Add(IPAddress.Broadcast);
        return result.Distinct().ToList();
    }

    private static IEnumerable<NetworkInterface> SafeInterfaces()
    {
        try { return NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return Array.Empty<NetworkInterface>(); }
    }

    private static uint ToUInt(IPAddress a)
    {
        byte[] b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress FromUInt(uint v) =>
        new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
}
