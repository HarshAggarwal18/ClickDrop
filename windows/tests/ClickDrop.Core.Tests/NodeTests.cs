using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;
using Xunit;

namespace ClickDrop.Core.Tests;

public sealed class NodeTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clickdrop-tests-" + Guid.NewGuid().ToString("N"));
    private Device _pc = null!;
    private Device _phone = null!;

    public async Task InitializeAsync()
    {
        _pc = await Device.StartAsync(Path.Combine(_root, "pc"), "OMEN", ProtocolInfo.KindWindows);
        _phone = await Device.StartAsync(Path.Combine(_root, "phone"), "Galaxy", ProtocolInfo.KindAndroid,
            isBlocked: FileTypes.IsAndroidInstaller);
    }

    public async Task DisposeAsync()
    {
        await _pc.DisposeAsync();
        await _phone.DisposeAsync();
        try { Directory.Delete(_root, true); } catch { }
    }

    private async Task PairAsync(bool autoReceive = true)
    {
        PairingInvite invite = _pc.Node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        _pc.Host.PairingDecision = new PairingDecision(autoReceive);
        string? phoneCode = null;
        await _phone.Node.PairAsync(invite, (code, _, _) =>
        {
            phoneCode = code;
            return Task.FromResult<PairingDecision?>(new PairingDecision(autoReceive));
        }, CancellationToken.None);
        await WaitUntil(() => _pc.Node.Trust.IsTrusted(_phone.Node.Identity.Pin));
        Assert.Equal(phoneCode, _pc.Host.LastPairingCode);
    }

    [Fact]
    public async Task PairsAndSendsBothWays()
    {
        await PairAsync();
        string[] files = { MakeFile(_phone, "IMG_0001.jpg", 3_000_000), MakeFile(_phone, "empty.txt", 0), MakeFile(_phone, "notes.txt", 70_000) };

        TransferSnapshot up = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, files.Select(p => OutgoingFile.FromPath(p)).ToList());
        Assert.Equal(TransferState.Done, up.State);
        foreach (string f in files)
        {
            string received = Path.Combine(_pc.SaveFolder, Path.GetFileName(f));
            Assert.Equal(Sha(f), Sha(received));
        }

        string video = MakeFile(_pc, "Trip.mp4", 12_000_000);
        TransferSnapshot down = await _pc.Node.SendAsync(_phone.Node.Identity.Pin, new[] { OutgoingFile.FromPath(video) });
        Assert.Equal(TransferState.Done, down.State);
        Assert.Equal(Sha(video), Sha(Path.Combine(_phone.SaveFolder, "Trip.mp4")));
    }

    [Fact]
    public async Task NeverOverwrites()
    {
        await PairAsync();
        string f = MakeFile(_phone, "same.txt", 1000);
        await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.True(File.Exists(Path.Combine(_pc.SaveFolder, "same.txt")));
        Assert.True(File.Exists(Path.Combine(_pc.SaveFolder, "same (1).txt")));
    }

    [Fact]
    public async Task UnknownDevicesAreRejected()
    {
        await PairAsync();
        await using Device stranger = await Device.StartAsync(Path.Combine(_root, "stranger"), "Stranger", ProtocolInfo.KindAndroid);
        // The stranger knows the PC's pin and address, but the PC doesn't trust the stranger's key.
        stranger.Node.Trust.Upsert(new TrustedDevice
        {
            Pin = _pc.Node.Identity.Pin, Name = "OMEN", Port = _pc.Node.Port, Addresses = new List<string> { "127.0.0.1" }, AutoReceive = true,
        });
        string f = MakeFile(stranger, "malware.jpg", 1000);
        TransferSnapshot result = await stranger.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Failed, result.State);
        Assert.False(File.Exists(Path.Combine(_pc.SaveFolder, "malware.jpg")));
    }

    [Fact]
    public async Task ImpostorPcIsRejected()
    {
        await PairAsync();
        // A different device answering at the PC's address can't prove it holds the PC's key.
        await using Device impostor = await Device.StartAsync(Path.Combine(_root, "impostor"), "OMEN", ProtocolInfo.KindWindows);
        _phone.Node.Trust.Update(_pc.Node.Identity.Pin, d => d.Port = impostor.Node.Port);
        string f = MakeFile(_phone, "private.jpg", 1000);
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Failed, result.State);
        Assert.False(Directory.Exists(impostor.SaveFolder) && Directory.EnumerateFiles(impostor.SaveFolder, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task PairingTokenWorksOnce()
    {
        PairingInvite invite = _pc.Node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        await _phone.Node.PairAsync(invite, (_, _, _) => Task.FromResult<PairingDecision?>(new PairingDecision(true)), CancellationToken.None);
        await using Device second = await Device.StartAsync(Path.Combine(_root, "second"), "Second", ProtocolInfo.KindAndroid);
        var e = await Assert.ThrowsAsync<ClickDropException>(() =>
            second.Node.PairAsync(invite, (_, _, _) => Task.FromResult<PairingDecision?>(new PairingDecision(true)), CancellationToken.None));
        Assert.Equal(Reasons.BadToken, e.Code);
    }

    [Fact]
    public async Task RefusedCodeDoesNotPair()
    {
        PairingInvite invite = _pc.Node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        _pc.Host.PairingDecision = null; // the person at the PC says the digits don't match
        await Assert.ThrowsAsync<ClickDropException>(() =>
            _phone.Node.PairAsync(invite, (_, _, _) => Task.FromResult<PairingDecision?>(new PairingDecision(true)), CancellationToken.None));
        Assert.False(_pc.Node.Trust.IsTrusted(_phone.Node.Identity.Pin));
        Assert.False(_phone.Node.Trust.IsTrusted(_pc.Node.Identity.Pin));
    }

    [Fact]
    public async Task AsksWhenAutomaticReceivingIsOff()
    {
        await PairAsync(autoReceive: false);
        _pc.Host.Approve = false;
        string f = MakeFile(_phone, "a.txt", 10);
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Declined, result.State);
        Assert.Equal(1, _pc.Host.ApprovalRequests);

        _pc.Host.Approve = true;
        result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Done, result.State);
    }

    [Fact]
    public async Task PhoneBlocksAppInstallers()
    {
        await PairAsync();
        string apk = MakeFile(_pc, "update.apk", 5000);
        string photo = MakeFile(_pc, "ok.jpg", 5000);
        TransferSnapshot result = await _pc.Node.SendAsync(_phone.Node.Identity.Pin, new[] { OutgoingFile.FromPath(apk), OutgoingFile.FromPath(photo) });
        Assert.Equal(TransferState.PartlyDone, result.State);
        Assert.Equal(FileState.Skipped, result.Files[0].State);
        Assert.False(File.Exists(Path.Combine(_phone.SaveFolder, "update.apk")));
        Assert.True(File.Exists(Path.Combine(_phone.SaveFolder, "ok.jpg")));
    }

    [Fact]
    public async Task ProgramsLandInReview()
    {
        await PairAsync();
        string exe = Path.Combine(_phone.Folder, "game.exe");
        File.WriteAllBytes(exe, "MZ"u8.ToArray().Concat(new byte[4000]).ToArray());
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(exe) });
        Assert.Equal(TransferState.Done, result.State);
        Assert.True(result.Files[0].Held);
        Assert.False(File.Exists(Path.Combine(_pc.SaveFolder, "game.exe")));
        Assert.True(File.Exists(Path.Combine(_pc.SaveFolder, FolderReceiveStorage.ReviewFolderName, "game.exe")));
    }

    [Fact]
    public async Task FoldersKeepTheirShapeAndNeverMerge()
    {
        await PairAsync();
        string trip = Path.Combine(_phone.Folder, "Trip");
        Directory.CreateDirectory(Path.Combine(trip, "Day 1", "Raw"));
        File.WriteAllText(Path.Combine(trip, "notes.txt"), "top");
        File.WriteAllText(Path.Combine(trip, "Day 1", "a.txt"), "a");
        File.WriteAllText(Path.Combine(trip, "Day 1", "Raw", "b.txt"), "b");
        var files = OutgoingFile.FromFolder(trip);
        Assert.Equal(3, files.Count);

        TransferSnapshot first = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, files);
        Assert.Equal(TransferState.Done, first.State);
        Assert.Equal("b", File.ReadAllText(Path.Combine(_pc.SaveFolder, "Trip", "Day 1", "Raw", "b.txt")));
        Assert.Equal("top", File.ReadAllText(Path.Combine(_pc.SaveFolder, "Trip", "notes.txt")));

        TransferSnapshot second = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, OutgoingFile.FromFolder(trip));
        Assert.Equal(TransferState.Done, second.State);
        Assert.True(File.Exists(Path.Combine(_pc.SaveFolder, "Trip (1)", "Day 1", "a.txt")));
    }

    [Fact]
    public async Task AFolderNameCantEscapeTheSaveFolder()
    {
        await PairAsync();
        string f = MakeFile(_phone, "evil.txt", 10);
        var sneaky = new OutgoingFile("evil.txt", 10, () => File.OpenRead(f), folder: "../../..\\Windows/./C:");
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { sneaky });
        Assert.Equal(TransferState.Done, result.State);
        Assert.Equal(TransferState.Done, _pc.Node.Transfers().First(t => t.IsFinished).State);
        string got = _pc.Node.Transfers().First(t => t.IsFinished).Files[0].SavedPath!;
        Assert.StartsWith(Path.GetFullPath(_pc.SaveFolder) + Path.DirectorySeparatorChar, Path.GetFullPath(got));
        Assert.Equal(Path.Combine(_pc.SaveFolder, "Windows", "C_", "evil.txt"), got);
    }

    [Fact]
    public async Task SpeedLimitSlowsTransfersAndCanBeLifted()
    {
        await PairAsync();
        string f = MakeFile(_phone, "clip.bin", 4_000_000);
        _phone.Node.Throttle.BytesPerSecond = 2_000_000;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        TransferSnapshot slow = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        watch.Stop();
        Assert.Equal(TransferState.Done, slow.State);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1.5), $"took {watch.Elapsed}");

        _phone.Node.Throttle.BytesPerSecond = 0;
        watch.Restart();
        TransferSnapshot fast = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Done, fast.State);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task CancelLeavesNoPartialFile()
    {
        await PairAsync();
        string f = MakeFile(_phone, "huge.bin", 200_000_000);
        string id = _phone.Node.StartSend(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        await WaitUntil(() => _phone.Node.Transfers().First(t => t.Id == id).BytesDone > 0);
        _phone.Node.Cancel(id);
        await WaitUntil(() => _phone.Node.Transfers().First(t => t.Id == id).IsFinished);
        Assert.Equal(TransferState.Canceled, _phone.Node.Transfers().First(t => t.Id == id).State);
        await WaitUntil(() => _pc.Node.Transfers().Any(t => t.IsFinished));
        Assert.False(File.Exists(Path.Combine(_pc.SaveFolder, "huge.bin")));
        string staging = Path.Combine(_pc.SaveFolder, FolderReceiveStorage.StagingFolderName);
        Assert.True(!Directory.Exists(staging) || !Directory.EnumerateFiles(staging).Any());
    }

    [Fact]
    public async Task ForgottenDeviceCanNoLongerSend()
    {
        await PairAsync();
        _pc.Node.Trust.Remove(_phone.Node.Identity.Pin);
        string f = MakeFile(_phone, "after.txt", 10);
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Failed, result.State);
        Assert.Contains("doesn't trust", result.Error);
    }

    [Fact]
    public async Task PausedDeviceRefusesConnections()
    {
        await PairAsync();
        await _pc.Node.PauseAsync();
        string f = MakeFile(_phone, "x.txt", 10);
        TransferSnapshot result = await _phone.Node.SendAsync(_pc.Node.Identity.Pin, new[] { OutgoingFile.FromPath(f) });
        Assert.Equal(TransferState.Failed, result.State);
        Assert.False(await _phone.Node.PingAsync(_pc.Node.Identity.Pin, CancellationToken.None));
    }

    private static string MakeFile(Device d, string name, int size)
    {
        string path = Path.Combine(d.Folder, name);
        byte[] data = new byte[size];
        Random.Shared.NextBytes(data);
        if (name.EndsWith(".jpg") && size > 3) { data[0] = 0xFF; data[1] = 0xD8; data[2] = 0xFF; }
        if (name.EndsWith(".mp4") && size > 12) new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'m', (byte)'p', (byte)'4', (byte)'2' }.CopyTo(data, 0);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string Sha(string path)
    {
        using FileStream s = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }

    internal sealed class Device : IAsyncDisposable
    {
        public required ClickDropNode Node { get; init; }
        public required TestHost Host { get; init; }
        public required string Folder { get; init; }
        public required string SaveFolder { get; init; }
        public required DeviceIdentity Identity { get; init; }

        public static async Task<Device> StartAsync(string folder, string name, string kind, Func<string, bool>? isBlocked = null)
        {
            Directory.CreateDirectory(folder);
            string save = Path.Combine(folder, "received");
            var identity = DeviceIdentity.FromPkcs12(DeviceIdentity.CreatePkcs12(), X509KeyStorageFlags.Exportable);
            var host = new TestHost();
            var node = new ClickDropNode(
                new NodeOptions { DeviceName = name, Kind = kind, Port = 0, EnableDiscovery = false, IsBlocked = isBlocked, KeepFreeBytes = 0 },
                identity, new TrustStore(Path.Combine(folder, "devices.json")), new FolderReceiveStorage(save), host);
            await node.StartAsync();
            return new Device { Node = node, Host = host, Folder = folder, SaveFolder = save, Identity = identity };
        }

        public async ValueTask DisposeAsync()
        {
            await Node.DisposeAsync();
            Identity.Dispose();
        }
    }

    internal sealed class TestHost : INodeHost
    {
        public PairingDecision? PairingDecision { get; set; } = new(true);
        public string? LastPairingCode { get; private set; }
        public bool Approve { get; set; } = true;
        public int ApprovalRequests { get; private set; }

        public Task<PairingDecision?> ConfirmPairingAsync(PairingRequest request, CancellationToken ct)
        {
            LastPairingCode = request.Code;
            return Task.FromResult(PairingDecision);
        }

        public Task<bool> ApproveIncomingAsync(IncomingRequest request, CancellationToken ct)
        {
            ApprovalRequests++;
            return Task.FromResult(Approve);
        }
    }
}
