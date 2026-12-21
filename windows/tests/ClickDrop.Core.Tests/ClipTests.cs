using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Trust;
using Xunit;

namespace ClickDrop.Core.Tests;

using Device = NodeTests.Device;

public sealed class ClipTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clickdrop-clip-" + Guid.NewGuid().ToString("N"));
    private Device _pc = null!;
    private Device _phone = null!;
    private readonly ConcurrentQueue<ClipItem> _atPc = new();
    private readonly ConcurrentQueue<ClipItem> _atPhone = new();

    public async Task InitializeAsync()
    {
        _pc = await Device.StartAsync(Path.Combine(_root, "pc"), "OMEN", ProtocolInfo.KindWindows);
        _phone = await Device.StartAsync(Path.Combine(_root, "phone"), "Galaxy", ProtocolInfo.KindAndroid);
        _pc.Node.ClipReceived += _atPc.Enqueue;
        _phone.Node.ClipReceived += _atPhone.Enqueue;
        PairingInvite invite = _pc.Node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        _pc.Host.PairingDecision = new PairingDecision(true);
        await _phone.Node.PairAsync(invite, (_, _, _) => Task.FromResult<PairingDecision?>(new PairingDecision(true)), CancellationToken.None);
        for (int i = 0; i < 100 && !_pc.Node.Trust.IsTrusted(_phone.Node.Identity.Pin); i++) await Task.Delay(50);
    }

    public async Task DisposeAsync()
    {
        await _pc.DisposeAsync();
        await _phone.DisposeAsync();
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task TextAndLinksTravelBothWaysButImagesAreRefused()
    {
        await _phone.Node.SendClipAsync(_pc.Node.Identity.Pin, ClipKind.Text, "héllo\nsecond line", null);
        await _phone.Node.SendClipAsync(_pc.Node.Identity.Pin, ClipKind.Text, " https://example.com/a?b=1 ", null);
        Assert.True(_atPc.TryDequeue(out ClipItem? text));
        Assert.Equal(ClipKind.Text, text!.Kind);
        Assert.Equal("héllo\nsecond line", text.Text);
        Assert.Equal("Galaxy", text.FromName);
        Assert.True(_atPc.TryDequeue(out ClipItem? link));
        Assert.Equal(ClipKind.Text, link!.Kind); // sent as text: the receiver doesn't upgrade it
        await _phone.Node.SendClipAsync(_pc.Node.Identity.Pin, ClipRules.KindOfText(" https://example.com/a?b=1 "), " https://example.com/a?b=1 ", null);
        Assert.True(_atPc.TryDequeue(out link));
        Assert.Equal(ClipKind.Link, link!.Kind);
        Assert.Equal("https://example.com/a?b=1", link.Text);

        byte[] png = new byte[300_000];
        new Random(4).NextBytes(png);
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        var refused = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.SendClipAsync(_phone.Node.Identity.Pin, ClipKind.Image, null, png));
        Assert.Equal(Reasons.BlockedType, refused.Code);
        Assert.False(_atPhone.TryDequeue(out _));
        await _pc.Node.SendClipAsync(_phone.Node.Identity.Pin, ClipKind.Text, "copied on the PC", null);
        Assert.True(_atPhone.TryDequeue(out ClipItem? fromPc));
        Assert.Equal("copied on the PC", fromPc!.Text);
    }

    [Fact]
    public void OnlyPlainWebAddressesCountAsLinks()
    {
        Assert.True(ClipRules.IsLink("https://example.com"));
        Assert.True(ClipRules.IsLink("http://192.168.1.5:8080/x"));
        Assert.False(ClipRules.IsLink("javascript:alert(1)"));
        Assert.False(ClipRules.IsLink("file:///C:/Windows/system32/calc.exe"));
        Assert.False(ClipRules.IsLink("https://user:pass@example.com"));
        Assert.False(ClipRules.IsLink("https://example.com\nrm -rf /"));
        Assert.False(ClipRules.IsLink("see https://example.com"));
    }

    [Fact]
    public async Task SomethingThatIsNotAnImageIsRefused()
    {
        byte[] exe = new byte[1000];
        exe[0] = (byte)'M';
        exe[1] = (byte)'Z';
        await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.SendClipAsync(_phone.Node.Identity.Pin, ClipKind.Image, null, exe));
    }

    [Fact]
    public async Task ADeviceWithClipboardTurnedOffIsRefused()
    {
        _pc.Node.Trust.Update(_phone.Node.Identity.Pin, d => d.Clipboard = false);
        var e = await Assert.ThrowsAsync<ClickDropException>(() => _phone.Node.SendClipAsync(_pc.Node.Identity.Pin, ClipKind.Text, "hi", null));
        Assert.Equal(Reasons.ClipboardOff, e.Code);
        Assert.True(_atPc.IsEmpty);
    }

    [Fact]
    public async Task ClipboardIsFastDuringABigTransfer()
    {
        string big = Path.Combine(_root, "big.bin");
        using (FileStream fs = File.Create(big)) fs.SetLength(400_000_000);
        string tid = _pc.Node.StartSend(_phone.Node.Identity.Pin, new[] { Transfer.OutgoingFile.FromPath(big) });
        for (int i = 0; i < 200 && _pc.Node.Transfers().First(t => t.Id == tid).BytesDone == 0; i++) await Task.Delay(20);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await _phone.Node.SendClipAsync(_pc.Node.Identity.Pin, ClipKind.Text, "while the video moves", null);
        watch.Stop();
        Assert.True(_atPc.TryDequeue(out ClipItem? item));
        Assert.Equal("while the video moves", item!.Text);
        Assert.True(watch.ElapsedMilliseconds < 3000, $"took {watch.ElapsedMilliseconds} ms");
        _pc.Node.Cancel(tid);
    }
}
