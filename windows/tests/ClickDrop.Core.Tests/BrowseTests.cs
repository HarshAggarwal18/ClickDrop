using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using Xunit;

namespace ClickDrop.Core.Tests;

using Device = NodeTests.Device;

public sealed class BrowseTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clickdrop-browse-" + Guid.NewGuid().ToString("N"));
    private Device _pc = null!;
    private Device _phone = null!;
    private bool _open;
    private string _shared = "";
    private int _gets;

    public async Task InitializeAsync()
    {
        _pc = await Device.StartAsync(Path.Combine(_root, "pc"), "OMEN", ProtocolInfo.KindWindows);
        _phone = await Device.StartAsync(Path.Combine(_root, "phone"), "Galaxy", ProtocolInfo.KindAndroid);
        PairingInvite invite = _pc.Node.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        _pc.Host.PairingDecision = new PairingDecision(false); // asks before receiving files
        await _phone.Node.PairAsync(invite, (_, _, _) => Task.FromResult<PairingDecision?>(new PairingDecision(false)), CancellationToken.None);
        for (int i = 0; i < 100 && !_pc.Node.Trust.IsTrusted(_phone.Node.Identity.Pin); i++) await Task.Delay(50);

        _shared = Path.Combine(_root, "phone-files", "Documents");
        Directory.CreateDirectory(Path.Combine(_shared, "Notes"));
        Directory.CreateDirectory(Path.Combine(_shared, ".ssh"));
        File.WriteAllText(Path.Combine(_shared, "Notes", "exam.txt"), "unit 4");
        File.WriteAllText(Path.Combine(_shared, ".ssh", "id_ed25519"), "secret");
        File.WriteAllText(Path.Combine(_shared, "vault.kdbx"), "passwords");
        File.WriteAllText(Path.Combine(_root, "phone-files", "outside.txt"), "not shared");
        string pcPin = _pc.Node.Identity.Pin;
        _phone.Node.BrowseSource = new FolderBrowseSource(pin => _open && pin == pcPin,
            () => new[] { new SharedRoot("Documents", "Documents", _shared) },
            (_, action, _) => { if (action == "get") Interlocked.Increment(ref _gets); });
    }

    public async Task DisposeAsync()
    {
        await _pc.DisposeAsync();
        await _phone.DisposeAsync();
        try { Directory.Delete(_root, true); } catch { }
    }

    private string PhonePin => _phone.Node.Identity.Pin;

    [Fact]
    public async Task NothingCanBeBrowsedUntilTurnedOnThere()
    {
        var e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.ListRemoteAsync(PhonePin, ""));
        Assert.Equal(Reasons.BrowseOff, e.Code);
        _phone.Node.BrowseSource = null;
        _open = true;
        e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.ListRemoteAsync(PhonePin, ""));
        Assert.Equal(Reasons.BrowseOff, e.Code);
    }

    [Fact]
    public async Task ListsOnlySafeItemsInsideTheSharedFolders()
    {
        _open = true;
        BrowseListing roots = await _pc.Node.ListRemoteAsync(PhonePin, "");
        Assert.Equal(new[] { "Documents" }, roots.Entries.Select(x => x.Name));
        BrowseListing docs = await _pc.Node.ListRemoteAsync(PhonePin, "Documents");
        Assert.Equal(new[] { "Notes" }, docs.Entries.Select(x => x.Name)); // .ssh and the password database are never shown
        Assert.True(docs.Entries[0].Dir);

        foreach (string sneaky in new[] { "Documents/..", "Documents/../outside.txt", "Documents/.ssh", "Documents/vault.kdbx", "Other", "Documents/C:\\Windows" })
        {
            var e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.ListRemoteAsync(PhonePin, sneaky));
            Assert.Equal(Reasons.NotFound, e.Code);
            e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.RequestFileAsync(PhonePin, sneaky));
            Assert.Equal(Reasons.NotFound, e.Code);
        }
    }

    [Fact]
    public async Task LinksOutOfTheSharedFolderAreNotFollowed()
    {
        _open = true;
        try { File.CreateSymbolicLink(Path.Combine(_shared, "escape.txt"), Path.Combine(_root, "phone-files", "outside.txt")); }
        catch (Exception) { return; } // creating links needs extra rights on some Windows machines
        BrowseListing docs = await _pc.Node.ListRemoteAsync(PhonePin, "Documents");
        Assert.DoesNotContain(docs.Entries, x => x.Name == "escape.txt");
        var e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.RequestFileAsync(PhonePin, "Documents/escape.txt"));
        Assert.Equal(Reasons.NotFound, e.Code);
    }

    [Fact]
    public async Task ARequestedFileArrivesVerifiedWithoutAskingAgain()
    {
        _open = true;
        string id = await _pc.Node.RequestFileAsync(PhonePin, "Documents/Notes/exam.txt");
        for (int i = 0; i < 200 && !_pc.Node.Transfers().Any(t => t.Direction == TransferDirection.Incoming && t.IsFinished); i++) await Task.Delay(25);
        TransferSnapshot got = _pc.Node.Transfers().Single(t => t.Direction == TransferDirection.Incoming);
        Assert.Equal(TransferState.Done, got.State);
        Assert.Equal("unit 4", File.ReadAllText(got.Files[0].SavedPath!));
        Assert.Equal(0, _pc.Host.ApprovalRequests);
        Assert.Equal(1, _gets);
        Assert.Equal(32, id.Length);
    }

    [Fact]
    public async Task TurningItOffStopsTheNextRequest()
    {
        _open = true;
        await _pc.Node.ListRemoteAsync(PhonePin, "Documents");
        _open = false; // the phone was locked
        var e = await Assert.ThrowsAsync<ClickDropException>(() => _pc.Node.ListRemoteAsync(PhonePin, "Documents"));
        Assert.Equal(Reasons.BrowseOff, e.Code);
    }
}
