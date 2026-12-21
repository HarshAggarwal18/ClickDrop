using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Trust;

namespace ClickDrop.Core.Node;

public sealed class NodeOptions
{
    public string DeviceName { get; set; } = Environment.MachineName;

    public string Kind { get; set; } = ProtocolInfo.KindWindows;

    /// <summary>TCP port for connections and UDP port for discovery. 0 picks a free TCP port (tests).</summary>
    public int Port { get; set; } = ProtocolInfo.DefaultPort;

    public bool EnableDiscovery { get; set; } = true;

    public int MaxFilesPerTransfer { get; set; } = 5000;

    public long MaxTransferBytes { get; set; } = 1L << 40;

    /// <summary>Incoming transfers are refused if they would leave less than this free.</summary>
    public long KeepFreeBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>More offers than this from one device within a minute need approval, even with automatic receiving on.</summary>
    public int BurstLimitPerMinute { get; set; } = 12;

    /// <summary>File names this device never accepts (Android: app installers).</summary>
    public Func<string, bool>? IsBlocked { get; set; }

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(3);

    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromSeconds(120);
}

public sealed record PairingRequest(string PeerName, string PeerKind, string Code, string PeerPin);

public sealed record PairingDecision(bool AutoReceive);

public sealed record IncomingRequest(TrustedDevice From, IReadOnlyList<OfferedFile> Files, long TotalBytes, bool Burst);

/// <summary>The app's side of the conversation: everything that needs a person.</summary>
public interface INodeHost
{
    /// <summary>Show the six digits and ask the user to confirm. Return null to refuse.</summary>
    Task<PairingDecision?> ConfirmPairingAsync(PairingRequest request, CancellationToken ct);

    /// <summary>Ask whether to accept files (automatic receiving off, or an unusual burst).</summary>
    Task<bool> ApproveIncomingAsync(IncomingRequest request, CancellationToken ct);
}

public sealed class ClickDropException : Exception
{
    public ClickDropException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public static class Messages
{
    public static string Describe(string code) => code switch
    {
        Reasons.Declined => "Declined on the other device.",
        Reasons.Timeout => "No answer from the other device. Wake it, check it's on the same Wi-Fi, then try again.",
        Reasons.BlockedType => "This type of file is blocked on the other device.",
        Reasons.NoSpace => "Not enough free space on the other device. Free up space there, then try again.",
        Reasons.TooMany => "Too many files in one go.",
        Reasons.TooLarge => "Larger than the other device accepts.",
        Reasons.Busy => "The other device is busy. Try again.",
        Reasons.HashMismatch => "The copy didn't match the original, so it was deleted.",
        Reasons.SizeMismatch => "The file changed size while it was being sent.",
        Reasons.WriteFailed => "The other device couldn't save the file. Check its free space and save folder, then try again.",
        Reasons.UnknownDevice => "The other device doesn't trust this one anymore. Pair again.",
        Reasons.BadToken => "This pairing code has expired or was already used. Show a new one.",
        Reasons.Version => "The other device runs an incompatible version of ClickDrop.",
        Reasons.BrowseOff => "Browsing is off on the other device. Turn it on there (it asks for its password), then try again.",
        Reasons.NotFound => "That file or folder isn't there anymore, or isn't shared.",
        Reasons.ClipboardOff => "The other device doesn't accept copied items from this one. Turn it on in its Devices list.",
        "unreachable" => "Can't reach the other device. Check that both are on the same Wi-Fi or hotspot and ClickDrop is running there. Check connection shows what's wrong.",
        "paused" => "ClickDrop is paused on this device.",
        "not-paired" => "This device isn't paired.",
        _ => "Something went wrong with the connection.",
    };
}
