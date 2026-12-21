using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;

namespace ClickDrop.Cli;

/// <summary>
/// Developer tool: runs the ClickDrop protocol from a terminal. Used by the cross-implementation tests.
/// It keeps its key in a plain file, so it is not meant for everyday use.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: clickdrop-cli <init|pin|serve|pair|send|trust> <stateDir> [options]");
            return 2;
        }
        string command = args[0];
        string state = args[1];
        var opts = ParseOptions(args.Skip(2).ToArray(), out List<string> rest);
        try
        {
            switch (command)
            {
                case "init":
                    Directory.CreateDirectory(state);
                    File.WriteAllBytes(Path.Combine(state, "identity.p12"), DeviceIdentity.CreatePkcs12());
                    using (DeviceIdentity id = LoadIdentity(state)) Console.WriteLine($"PIN {id.Pin}");
                    return 0;
                case "pin":
                    using (DeviceIdentity id = LoadIdentity(state)) Console.WriteLine($"PIN {id.Pin}");
                    return 0;
                case "trust":
                {
                    var trust = new TrustStore(Path.Combine(state, "devices.json"));
                    var ep = IPEndPoint.Parse(opts["address"]);
                    trust.Upsert(new TrustedDevice
                    {
                        Pin = opts["pin"], Name = opts.GetValueOrDefault("name", "peer"), Kind = "device",
                        Port = ep.Port, Addresses = new List<string> { ep.Address.ToString() },
                        AutoReceive = opts.ContainsKey("auto-receive"), PairedAt = DateTimeOffset.UtcNow,
                    });
                    Console.WriteLine("TRUSTED");
                    return 0;
                }
                case "serve":
                    return await ServeAsync(state, opts);
                case "pair":
                    return await PairAsync(state, opts);
                case "send":
                    return await SendAsync(state, opts, rest);
                case "clip":
                    return await ClipAsync(state, opts);
                case "browse":
                    return await BrowseAsync(state, opts);
                default:
                    Console.Error.WriteLine("unknown command");
                    return 2;
            }
        }
        catch (ClickDropException e)
        {
            Console.WriteLine($"ERROR {e.Code} {e.Message}");
            return 1;
        }
    }

    private static async Task<int> ServeAsync(string state, Dictionary<string, string> opts)
    {
        using DeviceIdentity id = LoadIdentity(state);
        var trust = new TrustStore(Path.Combine(state, "devices.json"));
        var storage = new FolderReceiveStorage(opts["save"]);
        var host = new AutoHost(opts.GetValueOrDefault("confirm", "yes") == "yes", opts.ContainsKey("auto-receive"),
            opts.GetValueOrDefault("approve", "yes") == "yes");
        var options = new NodeOptions
        {
            DeviceName = opts.GetValueOrDefault("name", "cli-pc"),
            Kind = ProtocolInfo.KindWindows,
            Port = int.Parse(opts.GetValueOrDefault("port", "0")),
            EnableDiscovery = false,
        };
        await using var node = new ClickDropNode(options, id, trust, storage, host);
        node.TransferChanged += s =>
        {
            if (s.Direction != TransferDirection.Incoming || !s.IsFinished) return;
            foreach (FileSnapshot f in s.Files)
            {
                if (f.State == FileState.Done) Console.WriteLine($"RECEIVED {f.Sha256} held={f.Held.ToString().ToLowerInvariant()} {f.SavedPath}");
                else Console.WriteLine($"NOTRECEIVED {f.Name} {f.Reason}");
            }
            Console.WriteLine($"TRANSFER {s.State}");
        };
        node.Paired += d => Console.WriteLine($"PAIRED {d.Pin} {d.Name}");
        node.ClipReceived += c => Console.WriteLine(c.Kind == ClipKind.Image
            ? $"CLIP image {c.Mime} {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(c.Image!))}"
            : $"CLIP {ClipItem.KindName(c.Kind)} {Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(c.Text!))}");
        node.PairingFailed += m => Console.WriteLine($"PAIRFAILED {m}");
        await node.StartAsync();
        Console.WriteLine($"LISTENING {node.Port}");
        if (opts.ContainsKey("invite"))
        {
            PairingInvite invite = node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
            Console.WriteLine($"INVITE {invite.ToUri()}");
        }
        int seconds = int.Parse(opts.GetValueOrDefault("seconds", "60"));
        Task stdinClosed = opts.ContainsKey("stdin")
            ? Task.Run(() => { while (Console.In.ReadLine() is { } line && line != "quit") { } })
            : Task.Delay(Timeout.Infinite);
        await Task.WhenAny(stdinClosed, Task.Delay(TimeSpan.FromSeconds(seconds)));
        return 0;
    }

    private static async Task<int> PairAsync(string state, Dictionary<string, string> opts)
    {
        using DeviceIdentity id = LoadIdentity(state);
        var trust = new TrustStore(Path.Combine(state, "devices.json"));
        var invite = PairingInvite.TryParse(opts["invite"]) ?? throw new ClickDropException("bad-invite", "Not a ClickDrop code");
        var options = new NodeOptions { DeviceName = opts.GetValueOrDefault("name", "cli-peer"), EnableDiscovery = false, Port = 0 };
        await using var node = new ClickDropNode(options, id, trust, new FolderReceiveStorage(Path.GetTempPath()), new AutoHost(true, true, true));
        TrustedDevice device = await node.PairAsync(invite, (code, name, _) =>
        {
            Console.WriteLine($"PAIRCODE {code} {name}");
            return Task.FromResult<PairingDecision?>(new PairingDecision(true));
        }, CancellationToken.None);
        Console.WriteLine($"PAIRED {device.Pin} {device.Name}");
        return 0;
    }

    private static async Task<int> SendAsync(string state, Dictionary<string, string> opts, List<string> files)
    {
        using DeviceIdentity id = LoadIdentity(state);
        var trust = new TrustStore(Path.Combine(state, "devices.json"));
        string pin = opts.TryGetValue("to", out string? to) ? to : trust.All().First().Pin;
        var options = new NodeOptions { DeviceName = opts.GetValueOrDefault("name", "cli-pc"), EnableDiscovery = false, Port = 0 };
        await using var node = new ClickDropNode(options, id, trust, new FolderReceiveStorage(Path.GetTempPath()), new AutoHost(true, true, true));
        var started = DateTimeOffset.UtcNow;
        TransferSnapshot result = await node.SendAsync(pin, files.Select(p => OutgoingFile.FromPath(p)).ToList());
        double seconds = (DateTimeOffset.UtcNow - started).TotalSeconds;
        foreach (FileSnapshot f in result.Files)
            Console.WriteLine(f.State == FileState.Done ? $"SENT {f.Sha256} held={f.Held.ToString().ToLowerInvariant()} {f.Name}" : $"NOTSENT {f.Name} {f.Reason}");
        long bytes = result.Files.Where(f => f.State == FileState.Done).Sum(f => f.Size);
        Console.WriteLine($"TRANSFER {result.State} {bytes} bytes in {seconds:F2}s ({bytes / Math.Max(seconds, 0.001) / 1e6:F1} MB/s) {result.Error}");
        return result.State == TransferState.Done ? 0 : 1;
    }

    /// <summary>clip &lt;state&gt; --to PIN (--text BASE64 | --image PATH): shares one copied item.</summary>
    private static async Task<int> ClipAsync(string state, Dictionary<string, string> opts)
    {
        using DeviceIdentity id = LoadIdentity(state);
        var trust = new TrustStore(Path.Combine(state, "devices.json"));
        string pin = opts.TryGetValue("to", out string? to) ? to : trust.All().First().Pin;
        var options = new NodeOptions { DeviceName = opts.GetValueOrDefault("name", "cli-pc"), EnableDiscovery = false, Port = 0 };
        await using var node = new ClickDropNode(options, id, trust, new FolderReceiveStorage(Path.GetTempPath()), new AutoHost(true, true, true));
        if (opts.TryGetValue("image", out string? image))
        {
            await node.SendClipAsync(pin, ClipKind.Image, null, File.ReadAllBytes(image));
        }
        else
        {
            string text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(opts["text"]));
            await node.SendClipAsync(pin, ClipRules.KindOfText(text), text, null);
        }
        Console.WriteLine("CLIPSENT");
        return 0;
    }

    /// <summary>browse &lt;state&gt; --to PIN [--path P] [--get P]: lists a folder on the peer, or asks it for one file.</summary>
    private static async Task<int> BrowseAsync(string state, Dictionary<string, string> opts)
    {
        using DeviceIdentity id = LoadIdentity(state);
        var trust = new TrustStore(Path.Combine(state, "devices.json"));
        string pin = opts.TryGetValue("to", out string? to) ? to : trust.All().First().Pin;
        var options = new NodeOptions { DeviceName = opts.GetValueOrDefault("name", "cli-pc"), EnableDiscovery = false, Port = 0 };
        await using var node = new ClickDropNode(options, id, trust, new FolderReceiveStorage(Path.GetTempPath()), new AutoHost(true, true, true));
        if (opts.TryGetValue("get", out string? get))
        {
            Console.WriteLine($"REQUESTED {await node.RequestFileAsync(pin, get)}");
            return 0;
        }
        BrowseListing listing = await node.ListRemoteAsync(pin, opts.GetValueOrDefault("path", ""));
        foreach (BrowseEntry e in listing.Entries) Console.WriteLine($"ENTRY {(e.Dir ? "dir" : "file")} {e.Size} {e.Name}");
        Console.WriteLine($"LISTED {listing.Entries.Count} more={listing.More.ToString().ToLowerInvariant()}");
        return 0;
    }

    private static DeviceIdentity LoadIdentity(string state) =>
        DeviceIdentity.FromPkcs12(File.ReadAllBytes(Path.Combine(state, "identity.p12")), X509KeyStorageFlags.Exportable);

    private static Dictionary<string, string> ParseOptions(string[] args, out List<string> rest)
    {
        var result = new Dictionary<string, string>();
        rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                string key = args[i][2..];
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                result[key] = hasValue ? args[++i] : "true";
            }
            else rest.Add(args[i]);
        }
        return result;
    }

    private sealed class AutoHost : INodeHost
    {
        private readonly bool _confirmPairing;
        private readonly bool _autoReceive;
        private readonly bool _approve;

        public AutoHost(bool confirmPairing, bool autoReceive, bool approve)
        {
            _confirmPairing = confirmPairing;
            _autoReceive = autoReceive;
            _approve = approve;
        }

        public Task<PairingDecision?> ConfirmPairingAsync(PairingRequest request, CancellationToken ct)
        {
            Console.WriteLine($"PAIRCODE {request.Code} {request.PeerName}");
            return Task.FromResult(_confirmPairing ? new PairingDecision(_autoReceive) : null);
        }

        public Task<bool> ApproveIncomingAsync(IncomingRequest request, CancellationToken ct)
        {
            Console.WriteLine($"APPROVAL {request.Files.Count} files from {request.From.Name}");
            return Task.FromResult(_approve);
        }
    }
}
