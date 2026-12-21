using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClickDrop.Core.Net;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Trust;

namespace ClickDrop.Core.Node;

public enum ClipKind
{
    Text,
    Link,
    Image,
}

/// <summary>Something copied on one device and shared with the other: text, a link or an image (PNG or JPEG).</summary>
public sealed record ClipItem(ClipKind Kind, string? Text, byte[]? Image, string? Mime, string FromPin, string FromName, DateTimeOffset ReceivedAt)
{
    public static string KindName(ClipKind k) => k switch { ClipKind.Link => "link", ClipKind.Image => "image", _ => "text" };
}

public static class ClipRules
{
    public const int MaxTextBytes = 1 << 20;
    public const int MaxImageBytes = 25 << 20;
    public const int MaxLinkLength = 2048;
    public const int MaxPerMinute = 30;

    /// <summary>A single web address (http or https) and nothing else.</summary>
    public static bool IsLink(string? text)
    {
        if (text is null) return false;
        string t = text.Trim();
        if (t.Length == 0 || t.Length > MaxLinkLength || t.IndexOfAny(new[] { '\n', '\r', ' ', '\t' }) >= 0) return false;
        return Uri.TryCreate(t, UriKind.Absolute, out Uri? u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) &&
               u.Host.Length > 0 && string.IsNullOrEmpty(u.UserInfo);
    }

    public static ClipKind KindOfText(string text) => IsLink(text) ? ClipKind.Link : ClipKind.Text;

    /// <summary>The image's real type from its first bytes; null when it's neither PNG nor JPEG.</summary>
    public static string? ImageMime(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "image/png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        return null;
    }
}

public sealed partial class ClickDropNode
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _clipTimes = new();

    /// <summary>Raised on a background thread when a paired device shares text, a link or an image.</summary>
    public event Action<ClipItem>? ClipReceived;

    /// <summary>
    /// Sends one copied item on its own connection, so it isn't stuck behind a large file transfer.
    /// Throws <see cref="ClickDropException"/> with a code from <see cref="Reasons"/> when it can't be delivered.
    /// </summary>
    public async Task SendClipAsync(string peerPin, ClipKind kind, string? text, byte[]? image, CancellationToken ct = default)
    {
        TrustedDevice peer = _trust.Find(peerPin) ?? throw new ClickDropException("not-paired", Messages.Describe("not-paired"));
        if (IsPaused) throw new ClickDropException("paused", Messages.Describe("paused"));
        byte[] payload;
        string? mime = null;
        if (kind == ClipKind.Image)
        {
            payload = image ?? throw new ArgumentNullException(nameof(image));
            mime = ClipRules.ImageMime(payload) ?? throw new ArgumentException("Only PNG and JPEG images can be shared.");
            if (payload.Length > ClipRules.MaxImageBytes) throw new ClickDropException(Reasons.TooLarge, "This image is too large to share as a copy. Send it as a file.");
        }
        else
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentException("Nothing to share.");
            if (kind == ClipKind.Link && !ClipRules.IsLink(text)) kind = ClipKind.Text;
            payload = Encoding.UTF8.GetBytes(kind == ClipKind.Link ? text.Trim() : text);
            if (payload.Length > ClipRules.MaxTextBytes) throw new ClickDropException(Reasons.TooLarge, "This text is too long to share as a copy. Send it as a file.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        SecureChannel? channel = await ConnectToPeerAsync(peer, cts.Token).ConfigureAwait(false);
        if (channel is null) throw new ClickDropException("unreachable", Messages.Describe("unreachable"));
        await using (channel)
        {
            using CancellationTokenRegistration reg = cts.Token.Register(channel.Abort);
            FrameStream f = channel.Frames;
            try
            {
                await f.WriteMessageAsync(Hello(ProtocolInfo.PurposeClip), cts.Token).ConfigureAwait(false);
                await f.ExpectAsync(MessageType.Hello, cts.Token).ConfigureAwait(false);
                await f.WriteMessageAsync(new Message
                {
                    T = MessageType.Clip, Kind = ClipItem.KindName(kind), Size = payload.Length, Mime = mime,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(payload)),
                }, cts.Token).ConfigureAwait(false);
                byte[] buffer = new byte[FrameStream.HeaderSize + ProtocolInfo.SendChunk];
                for (int offset = 0; offset < payload.Length; offset += ProtocolInfo.SendChunk)
                {
                    int n = Math.Min(ProtocolInfo.SendChunk, payload.Length - offset);
                    Array.Copy(payload, offset, buffer, FrameStream.HeaderSize, n);
                    await f.WriteDataFrameAsync(buffer, n, cts.Token).ConfigureAwait(false);
                }
                await f.WriteEndOfFileAsync(cts.Token).ConfigureAwait(false);
                await f.ExpectAsync(MessageType.ClipOk, cts.Token).ConfigureAwait(false);
                _trust.RecordAddress(peer.Pin, channel.Remote.Address.ToString(), channel.Remote.Port);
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

    private async Task ReceiveClipAsync(SecureChannel channel, TrustedDevice peer, CancellationToken runToken)
    {
        FrameStream f = channel.Frames;
        if (!peer.Clipboard)
        {
            await TrySend(f, Message.Fail(Reasons.ClipboardOff)).ConfigureAwait(false);
            return;
        }
        if (IsClipBurst(peer.Pin))
        {
            await TrySend(f, Message.Fail(Reasons.TooMany)).ConfigureAwait(false);
            return;
        }
        Message clip = await WithTimeout(t => f.ExpectAsync(MessageType.Clip, t), TimeSpan.FromSeconds(10), runToken).ConfigureAwait(false);
        ClipKind kind = clip.Kind switch
        {
            "text" => ClipKind.Text,
            "link" => ClipKind.Link,
            "image" => ClipKind.Image,
            _ => throw new ProtocolException("Unknown clip kind"),
        };
        long limit = kind == ClipKind.Image ? ClipRules.MaxImageBytes : ClipRules.MaxTextBytes;
        if (clip.Size is not long size || size <= 0 || size > limit)
        {
            await TrySend(f, Message.Fail(Reasons.TooLarge)).ConfigureAwait(false);
            return;
        }

        byte[] data = new byte[size];
        int received = 0;
        while (true)
        {
            var (type, length) = await WithTimeout(t => f.ReadHeaderAsync(t), _options.IdleTimeout, runToken).ConfigureAwait(false);
            if (type == FrameType.EndOfFile) break;
            if (type != FrameType.Data || received + length > size) throw new ProtocolException("Bad clip data");
            await WithTimeout(t => f.ReadPayloadAsync(data.AsMemory(received, length), t).AsTask(), _options.IdleTimeout, runToken).ConfigureAwait(false);
            received += length;
        }
        if (received != size || !string.Equals(clip.Sha256, Convert.ToHexStringLower(SHA256.HashData(data)), StringComparison.Ordinal))
        {
            await TrySend(f, Message.Fail(Reasons.HashMismatch)).ConfigureAwait(false);
            return;
        }

        ClipItem item;
        if (kind == ClipKind.Image)
        {
            string? mime = ClipRules.ImageMime(data);
            if (mime is null)
            {
                await TrySend(f, Message.Fail(Reasons.BlockedType)).ConfigureAwait(false);
                return;
            }
            item = new ClipItem(kind, null, data, mime, peer.Pin, peer.Name, DateTimeOffset.UtcNow);
        }
        else
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(data); }
            catch (DecoderFallbackException) { throw new ProtocolException("Clip text isn't UTF-8"); }
            if (kind == ClipKind.Link && !ClipRules.IsLink(text)) kind = ClipKind.Text;
            item = new ClipItem(kind, kind == ClipKind.Link ? text.Trim() : text, null, null, peer.Pin, peer.Name, DateTimeOffset.UtcNow);
        }
        await f.WriteMessageAsync(Message.Of(MessageType.ClipOk), runToken).ConfigureAwait(false);
        try { ClipReceived?.Invoke(item); }
        catch (Exception) { }
    }

    private bool IsClipBurst(string pin)
    {
        Queue<DateTimeOffset> q = _clipTimes.GetOrAdd(pin, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            while (q.Count > 0 && now - q.Peek() > TimeSpan.FromMinutes(1)) q.Dequeue();
            q.Enqueue(now);
            return q.Count > ClipRules.MaxPerMinute;
        }
    }
}
