using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Net;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;

namespace ClickDrop.Core.Node;

public sealed record BrowseListing(IReadOnlyList<BrowseEntry> Entries, bool More);

/// <summary>
/// What this device lets a paired device browse. Read-only by design: it can only list folders and send a copy
/// of a file through the normal, verified transfer. There is no way to write, rename, delete or run anything.
/// </summary>
public interface IBrowseSource
{
    /// <summary>True only while the user has switched browsing on, on this device, for this peer, and the device is unlocked.</summary>
    bool IsOpenTo(string peerPin);

    /// <summary>"" lists the shared roots. Throws <see cref="ClickDropException"/> (not-found, browse-off, too-many).</summary>
    BrowseListing List(string peerPin, string path);

    /// <summary>A shared file to send. Throws <see cref="ClickDropException"/> like <see cref="List"/>.</summary>
    OutgoingFile Open(string peerPin, string path);
}

public sealed partial class ClickDropNode
{
    /// <summary>Null (the default) means nothing on this device can be browsed.</summary>
    public IBrowseSource? BrowseSource { get; set; }

    /// <summary>Files this device asked for while browsing: "peerPin/requestId" → when.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _requested = new();

    /// <summary>Lists a folder on a paired device that has browsing switched on for this one.</summary>
    public async Task<BrowseListing> ListRemoteAsync(string peerPin, string path, CancellationToken ct = default)
    {
        Message reply = await BrowseRequestAsync(peerPin, new Message { T = MessageType.List, Path = path }, MessageType.Listing, ct).ConfigureAwait(false);
        return new BrowseListing(reply.Entries ?? new List<BrowseEntry>(), reply.More == true);
    }

    /// <summary>
    /// Asks a browsed device for a copy of one file. It arrives as an ordinary transfer (checked, verified,
    /// held for review when unusual) without asking for approval, because this device asked for it.
    /// Returns the transfer's id.
    /// </summary>
    public async Task<string> RequestFileAsync(string peerPin, string path, CancellationToken ct = default)
    {
        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        string key = peerPin + "/" + id;
        foreach (var old in _requested) if (DateTimeOffset.UtcNow - old.Value > TimeSpan.FromMinutes(2)) _requested.TryRemove(old.Key, out _);
        _requested[key] = DateTimeOffset.UtcNow;
        try
        {
            await BrowseRequestAsync(peerPin, new Message { T = MessageType.Get, Path = path, Tid = id }, MessageType.GetOk, ct).ConfigureAwait(false);
            return id;
        }
        catch
        {
            _requested.TryRemove(key, out _);
            throw;
        }
    }

    private async Task<Message> BrowseRequestAsync(string peerPin, Message request, string expected, CancellationToken ct)
    {
        TrustedDevice peer = _trust.Find(peerPin) ?? throw new ClickDropException("not-paired", Messages.Describe("not-paired"));
        if (IsPaused) throw new ClickDropException("paused", Messages.Describe("paused"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        SecureChannel channel = await ConnectToPeerAsync(peer, cts.Token).ConfigureAwait(false)
            ?? throw new ClickDropException("unreachable", Messages.Describe("unreachable"));
        await using (channel)
        {
            using CancellationTokenRegistration reg = cts.Token.Register(channel.Abort);
            try
            {
                await channel.Frames.WriteMessageAsync(Hello(ProtocolInfo.PurposeBrowse), cts.Token).ConfigureAwait(false);
                await channel.Frames.ExpectAsync(MessageType.Hello, cts.Token).ConfigureAwait(false);
                await channel.Frames.WriteMessageAsync(request, cts.Token).ConfigureAwait(false);
                return await channel.Frames.ExpectAsync(expected, cts.Token).ConfigureAwait(false);
            }
            catch (RemoteErrorException e)
            {
                throw new ClickDropException(e.Code, Messages.Describe(e.Code));
            }
            catch (Exception e) when (e is not ClickDropException && !ct.IsCancellationRequested)
            {
                throw new ClickDropException("unreachable", Messages.Describe("unreachable"));
            }
        }
    }

    private async Task ServeBrowseAsync(SecureChannel channel, TrustedDevice peer, CancellationToken runToken)
    {
        FrameStream f = channel.Frames;
        Message request = await WithTimeout(t => f.ReadMessageAsync(t), TimeSpan.FromSeconds(10), runToken).ConfigureAwait(false);
        IBrowseSource? source = BrowseSource;
        if (source is null || !source.IsOpenTo(peer.Pin))
        {
            await TrySend(f, Message.Fail(Reasons.BrowseOff)).ConfigureAwait(false);
            return;
        }
        string path = request.Path ?? "";
        if (path.Length > 4096)
        {
            await TrySend(f, Message.Fail(Reasons.NotFound)).ConfigureAwait(false);
            return;
        }
        try
        {
            switch (request.T)
            {
                case MessageType.List:
                    BrowseListing listing = source.List(peer.Pin, path);
                    await f.WriteMessageAsync(new Message { T = MessageType.Listing, Entries = new List<BrowseEntry>(listing.Entries), More = listing.More ? true : null },
                        runToken).ConfigureAwait(false);
                    break;
                case MessageType.Get when request.Tid is { Length: 32 } id && IsHex(id):
                    OutgoingFile file = source.Open(peer.Pin, path);
                    StartSend(peer.Pin, new[] { file }, id);
                    await f.WriteMessageAsync(new Message { T = MessageType.GetOk, Tid = id }, runToken).ConfigureAwait(false);
                    break;
                default:
                    await TrySend(f, Message.Fail(Reasons.Protocol)).ConfigureAwait(false);
                    break;
            }
        }
        catch (ClickDropException e)
        {
            await TrySend(f, Message.Fail(e.Code)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await TrySend(f, Message.Fail(Reasons.NotFound)).ConfigureAwait(false);
        }
    }

    private static bool IsHex(string s)
    {
        foreach (char c in s) if (!char.IsAsciiHexDigitLower(c)) return false;
        return true;
    }
}
