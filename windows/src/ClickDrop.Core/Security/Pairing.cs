using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ClickDrop.Core.Protocol;

namespace ClickDrop.Core.Security;

public static class PairingCode
{
    /// <summary>
    /// The six digits both screens show. Derived from both devices' keys and the one-time token,
    /// so a different device (or a man in the middle) produces different digits.
    /// </summary>
    public static string Compute(string serverPin, string clientPin, string token)
    {
        byte[] input = Encoding.UTF8.GetBytes($"clickdrop-pair-v1|{serverPin}|{clientPin}|{token}");
        byte[] hash = SHA256.HashData(input);
        uint value = BinaryPrimitives.ReadUInt32BigEndian(hash);
        return (value % 1_000_000).ToString("D6");
    }

    public static string NewToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(16);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TokenEquals(string expected, string? actual)
    {
        if (actual is null || actual.Length != expected.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));
    }
}

/// <summary>What the PC's QR code carries: where to connect, which key to expect, and a one-time token.</summary>
public sealed record PairingInvite(IReadOnlyList<string> Hosts, int Port, string Pin, string Token, string Name)
{
    public const string Prefix = "clickdrop://pair?";

    public string ToUri()
    {
        var sb = new StringBuilder(Prefix);
        sb.Append("v=").Append(ProtocolInfo.Version);
        sb.Append("&h=").Append(Uri.EscapeDataString(string.Join(",", Hosts)));
        sb.Append("&p=").Append(Port);
        sb.Append("&k=").Append(Pin);
        sb.Append("&t=").Append(Uri.EscapeDataString(Token));
        sb.Append("&n=").Append(Uri.EscapeDataString(Name));
        return sb.ToString();
    }

    public static PairingInvite? TryParse(string? text)
    {
        if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal) || text.Length > 2048) return null;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in text[Prefix.Length..].Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            fields[part[..eq]] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        if (!fields.TryGetValue("v", out string? v) || v != ProtocolInfo.Version.ToString()) return null;
        if (!fields.TryGetValue("k", out string? pin) || !Pins.IsWellFormed(pin)) return null;
        if (!fields.TryGetValue("t", out string? token) || token.Length is < 16 or > 64) return null;
        if (!fields.TryGetValue("p", out string? p) || !int.TryParse(p, out int port) || port is < 1 or > 65535) return null;
        string[] hosts = fields.TryGetValue("h", out string? h)
            ? h.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8).ToArray()
            : [];
        if (hosts.Length == 0) return null;
        fields.TryGetValue("n", out string? name);
        return new PairingInvite(hosts, port, pin, token, string.IsNullOrWhiteSpace(name) ? "PC" : name);
    }
}
