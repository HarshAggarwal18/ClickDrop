using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;

namespace ClickDrop.App.Services;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; }
        return unit == 0 ? $"{bytes} B" : value.ToString(value < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static string Speed(double bytesPerSecond) => Bytes((long)bytesPerSecond) + "/s";

    public static string Duration(double seconds)
    {
        if (seconds < 1) return "under a second";
        if (seconds < 60) return $"{Math.Ceiling(seconds):0} s";
        if (seconds < 3600) return $"{(int)(seconds / 60)} min {(int)(seconds % 60):00} s";
        return $"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60):00} min";
    }

    public static string Ago(DateTimeOffset? when)
    {
        if (when is null) return "never";
        TimeSpan d = DateTimeOffset.UtcNow - when.Value;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        return when.Value.LocalDateTime.ToString("d MMM", CultureInfo.CurrentCulture);
    }

    public static string FileCount(int count) => count == 1 ? "1 file" : $"{count} files";

    public static string Minutes(TimeSpan t) => t.TotalMinutes <= 1 ? "1 minute" : $"{(int)t.TotalMinutes} minutes";

    /// <summary>Groups a device ID for reading aloud: "1a2b 3c4d 5e6f 7a8b".</summary>
    public static string ShortId(string pin)
    {
        string s = pin.Length >= 16 ? pin[..16] : pin;
        return string.Join(" ", Enumerable.Range(0, s.Length / 4).Select(i => s.Substring(i * 4, 4)));
    }
}

/// <summary>One row in Recent transfers.</summary>
public sealed class TransferItem : Observable
{
    private string _title = "", _subtitle = "", _glyph = "", _status = "";
    private string _kind = "other", _kindGlyph = "\uE7C3", _peer = "", _detail = "", _badge = "", _tone = "";
    private double _progress;
    private bool _active, _indeterminate, _canCancel, _canRetry, _canShow, _canReview, _failed;

    public TransferItem(string id, bool fromHistory = false)
    {
        Id = id;
        FromHistory = fromHistory;
    }

    /// <summary>A row on the History page: shows the date, and offers no cancel or retry (the files may be gone).</summary>
    public bool FromHistory { get; }

    public string Id { get; }

    public TransferSnapshot? Snapshot { get; private set; }

    public string Title { get => _title; private set => Set(ref _title, value); }

    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

    /// <summary>Segoe Fluent Icons glyph: arrow up (sent) or down (received).</summary>
    public string Glyph { get => _glyph; private set => Set(ref _glyph, value); }

    public string Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>photo, video, doc or other: picks the tile color in the list.</summary>
    public string Kind { get => _kind; private set => Set(ref _kind, value); }

    public string KindGlyph { get => _kindGlyph; private set => Set(ref _kindGlyph, value); }

    /// <summary>"to Galaxy S24" or "from Galaxy S24".</summary>
    public string Peer { get => _peer; private set => Set(ref _peer, value); }

    /// <summary>The second line: size and time when finished, the reason when it failed.</summary>
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    /// <summary>Short result on the right: Verified, Held for review, Failed…</summary>
    public string Badge { get => _badge; private set => Set(ref _badge, value); }

    /// <summary>ok, warn, bad or muted.</summary>
    public string Tone { get => _tone; private set => Set(ref _tone, value); }

    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public bool IsActive { get => _active; private set => Set(ref _active, value); }

    public bool IsIndeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value); }

    public bool CanCancel { get => _canCancel; private set => Set(ref _canCancel, value); }

    public bool CanRetry { get => _canRetry; private set => Set(ref _canRetry, value); }

    public bool CanShow { get => _canShow; private set => Set(ref _canShow, value); }

    public bool CanReview { get => _canReview; private set => Set(ref _canReview, value); }

    public bool IsFailed { get => _failed; private set => Set(ref _failed, value); }

    public string? FirstSavedPath => Snapshot?.Files.FirstOrDefault(f => f.SavedPath is not null && !f.Held)?.SavedPath;

    public string? FirstHeldPath => Snapshot?.Files.FirstOrDefault(f => f.SavedPath is not null && f.Held)?.SavedPath;

    public int HeldCount => Snapshot?.Files.Count(f => f.Held) ?? 0;

    public void Update(TransferSnapshot s)
    {
        Snapshot = s;
        bool outgoing = s.Direction == TransferDirection.Outgoing;
        Glyph = outgoing ? "\uE898" : "\uE896";
        int count = s.Files.Count;
        string first = s.Files.Count > 0 ? s.Files[0].Name : "Files";
        FileCategory[] categories = s.Files.Select(f => FileTypes.CategoryOf(f.Name)).Distinct().ToArray();
        FileCategory? only = categories.Length == 1 ? categories[0] : null;
        Title = count <= 1 ? first : only is FileCategory c && Plural(c) is string noun ? $"{count} {noun}" : $"{first} and {count - 1} more";
        (Kind, KindGlyph) = only switch
        {
            FileCategory.Image => ("photo", "\uEB9F"),
            FileCategory.Video => ("video", "\uE714"),
            FileCategory.Document => ("doc", "\uE8A5"),
            FileCategory.Audio => ("other", "\uE8D6"),
            FileCategory.Archive => ("other", "\uF012"),
            _ => ("other", "\uE7C3"),
        };
        Peer = (outgoing ? "to " : "from ") + s.PeerName;
        string peer = s.PeerName;
        string total = s.TotalBytes >= 0 ? Format.Bytes(s.TotalBytes) : "";
        int held = s.Files.Count(f => f.Held);
        int failedFiles = s.Files.Count(f => f.State is FileState.Failed or FileState.Skipped);

        IsActive = !s.IsFinished;
        IsIndeterminate = s.State is TransferState.Connecting or TransferState.WaitingForApproval;
        Progress = s.TotalBytes > 0 ? Math.Min(100, 100.0 * s.BytesDone / s.TotalBytes) : (s.State == TransferState.Done ? 100 : 0);
        CanCancel = !s.IsFinished && !FromHistory;
        CanRetry = !FromHistory && outgoing && s.State is TransferState.Failed or TransferState.Canceled or TransferState.PartlyDone or TransferState.Declined;
        CanShow = !outgoing && s.Files.Any(f => f.SavedPath is not null && !f.Held);
        CanReview = !outgoing && held > 0;
        IsFailed = s.State is TransferState.Failed or TransferState.Declined;

        string direction = outgoing ? $"To {peer}" : $"From {peer}";
        switch (s.State)
        {
            case TransferState.Connecting:
                Status = outgoing ? "Connecting…" : "Starting…";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {total}";
                break;
            case TransferState.WaitingForApproval:
                Status = outgoing ? "Waiting for the phone to accept" : "Waiting for you to accept";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {total}";
                break;
            case TransferState.Transferring:
                string eta = s.SecondsLeft is double left ? $" · {Format.Duration(left)} left" : "";
                Status = $"{Format.Bytes(s.BytesDone)} of {total} · {Format.Speed(s.BytesPerSecond)}{eta}";
                Subtitle = $"{direction} · {Format.FileCount(count)}";
                break;
            case TransferState.Done:
                Status = outgoing
                    ? "Sent and verified"
                    : held > 0 ? $"Received · {held} held for review" : "Received and verified";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {total} · {s.Started.LocalDateTime:t}";
                break;
            case TransferState.PartlyDone:
                Status = $"{count - failedFiles} of {count} files arrived" + (FirstReason(s) is string r ? $" · {r}" : "");
                Subtitle = $"{direction} · {s.Started.LocalDateTime:t}";
                break;
            case TransferState.Canceled:
                Status = "Canceled";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {s.Started.LocalDateTime:t}";
                break;
            case TransferState.Declined:
                Status = Describe(s.Error) ?? "Declined";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {s.Started.LocalDateTime:t}";
                break;
            default:
                Status = Describe(s.Error) ?? "Failed";
                Subtitle = $"{direction} · {Format.FileCount(count)} · {s.Started.LocalDateTime:t}";
                break;
        }

        DateTime local = s.Started.LocalDateTime;
        string when = FromHistory && local.Date != DateTime.Today
            ? local.ToString("d MMM", CultureInfo.CurrentCulture) + ", " + local.ToString("t", CultureInfo.CurrentCulture)
            : local.ToString("t", CultureInfo.CurrentCulture);
        (Badge, Tone, Detail) = s.State switch
        {
            TransferState.Done when held > 0 => (held == count ? "Held for review" : $"{held} held for review", "warn",
                $"{total} · {when} · waiting in Review, unopened"),
            TransferState.Done => ("Verified", "ok", $"{total} · {when}" + (count > 1 ? $" · {Format.FileCount(count)}" : "")),
            TransferState.PartlyDone => (outgoing ? "Partly sent" : "Partly received", "warn", Status),
            TransferState.Canceled => ("Canceled", "muted", $"{Format.FileCount(count)} · {when}"),
            TransferState.Declined => ("Declined", "bad", Status),
            TransferState.Failed => (outgoing ? "Not sent" : "Not received", "bad", Status),
            _ => ("", "", Status),
        };
    }

    private static string? Plural(FileCategory c) => c switch
    {
        FileCategory.Image => "photos",
        FileCategory.Video => "videos",
        FileCategory.Document => "documents",
        FileCategory.Audio => "audio files",
        _ => null,
    };

    private static string? FirstReason(TransferSnapshot s) =>
        s.Files.Select(f => f.Reason).FirstOrDefault(r => r is not null) is string code ? Messages.Describe(code) : null;

    private static string? Describe(string? error) => error is null ? null : Messages.Describe(error);
}

/// <summary>One row in Devices.</summary>
public sealed class DeviceItem : Observable
{
    private bool _autoReceive;
    private string _subtitle = "";

    public DeviceItem(TrustedDevice device)
    {
        Pin = device.Pin;
        Name = device.Name;
        Kind = device.Kind;
        IdText = "ID " + Format.ShortId(device.Pin);
        Refresh(device);
    }

    public string Pin { get; }

    public string Name { get; }

    public string Kind { get; }

    public string Glyph => Kind == "android" ? "\uE8EA" : "\uE7F8";

    public string IdText { get; }

    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

    /// <summary>Two-way bound to the switch. The controller saves the change.</summary>
    public bool AutoReceive
    {
        get => _autoReceive;
        set
        {
            if (_autoReceive == value) return;
            Set(ref _autoReceive, value);
            AutoReceiveChanged?.Invoke(this, value);
        }
    }

    public event Action<DeviceItem, bool>? AutoReceiveChanged;

    private bool _clipboard;

    /// <summary>Accept copied text, links and images from this device. Two-way bound to the switch.</summary>
    public bool Clipboard
    {
        get => _clipboard;
        set
        {
            if (_clipboard == value) return;
            Set(ref _clipboard, value);
            ClipboardChanged?.Invoke(this, value);
        }
    }

    public event Action<DeviceItem, bool>? ClipboardChanged;

    public void Refresh(TrustedDevice device)
    {
        _autoReceive = device.AutoReceive;
        _clipboard = device.Clipboard;
        Subtitle = $"Paired {device.PairedAt.LocalDateTime:d MMM yyyy} · Last seen {Format.Ago(device.LastSeen)}";
    }
}

public static class PathText
{
    /// <summary>Shortens long folder paths for display: C:\Users\me\Downloads\ClickDrop → ~\Downloads\ClickDrop.</summary>
    public static string Friendly(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            return "~" + path[home.Length..];
        return path;
    }

    public static bool IsInside(string path, string folder)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>How copied text and links are shown: short, on one or two lines, with a link's real address visible.</summary>
public static class ClipText
{
    public static string Preview(string text, int max = 90)
    {
        string flat = string.Join(" ", text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length <= max ? $"“{flat}”" : $"“{flat[..max].TrimEnd()}…”";
    }

    /// <summary>The site in plain letters (look-alike characters shown as their xn-- form), then the rest of the address.</summary>
    public static string DescribeLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? u)) return url;
        string host = u.IdnHost;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        string rest = u.PathAndQuery == "/" ? "" : u.PathAndQuery;
        if (rest.Length > 60) rest = rest[..60] + "…";
        return (u.Scheme == "http" ? "Not secure · " : "") + host + rest;
    }
}
