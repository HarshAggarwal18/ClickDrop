using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Transfer;

namespace ClickDrop.Core.Files;

/// <summary>A folder offered for browsing. <see cref="Id"/> is its unique display name and the first segment of every path under it.</summary>
public sealed record SharedRoot(string Id, string Name, string Path);

/// <summary>
/// Read-only browsing of folders on this PC. Every path is checked segment by segment: it must stay inside a
/// shared root, may not pass through a link or junction, and hidden, system and secret-looking items
/// (keys, password databases, app data) are never listed or sent.
/// </summary>
public sealed class FolderBrowseSource : IBrowseSource
{
    public const int MaxEntries = 2000;

    private static readonly HashSet<string> DeniedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "Application Data", "Local Settings", ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".git-credentials",
        ".npmrc", ".pypirc", ".netrc", "$Recycle.Bin", "System Volume Information", "Windows", "Program Files", "Program Files (x86)",
        "ProgramData", "Recovery", "Config.Msi", "PerfLogs", "pagefile.sys", "hiberfil.sys", "swapfile.sys", "NTUSER.DAT",
        ".clickdrop-incoming", "ClickDrop",
    };

    private static readonly HashSet<string> DeniedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".kdbx", ".kdb", ".pfx", ".p12", ".pem", ".key", ".ppk", ".ovpn", ".gpg", ".asc", ".jks", ".keystore", ".wallet", ".rdp",
    };

    private readonly Func<string, bool> _isOpenTo;
    private readonly Func<IReadOnlyList<SharedRoot>> _roots;
    private readonly Action<string, string, string>? _record;

    /// <param name="record">Called for every listing and file sent: (peer pin, "list" or "get", path).</param>
    public FolderBrowseSource(Func<string, bool> isOpenTo, Func<IReadOnlyList<SharedRoot>> roots, Action<string, string, string>? record = null)
    {
        _isOpenTo = isOpenTo;
        _roots = roots;
        _record = record;
    }

    public bool IsOpenTo(string peerPin) => _isOpenTo(peerPin);

    public BrowseListing List(string peerPin, string path)
    {
        Guard(peerPin);
        _record?.Invoke(peerPin, "list", path);
        if (path.Trim('/').Length == 0)
            return new BrowseListing(_roots().Select(r => new BrowseEntry { Name = r.Id, Dir = true, Size = -1, Modified = 0 }).ToList(), false);

        string full = Resolve(path, out _);
        var dir = new DirectoryInfo(full);
        if (!dir.Exists) throw NotFound();
        var entries = new List<BrowseEntry>();
        bool more = false;
        foreach (FileSystemInfo item in dir.EnumerateFileSystemInfos().OrderBy(i => i is FileInfo).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!Allowed(item)) continue;
            if (entries.Count == MaxEntries) { more = true; break; }
            entries.Add(new BrowseEntry
            {
                Name = item.Name, Dir = item is DirectoryInfo, Size = item is FileInfo fi ? fi.Length : -1,
                Modified = new DateTimeOffset(item.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
            });
        }
        return new BrowseListing(entries, more);
    }

    public OutgoingFile Open(string peerPin, string path)
    {
        Guard(peerPin);
        string full = Resolve(path, out _);
        if (!File.Exists(full)) throw NotFound();
        _record?.Invoke(peerPin, "get", path);
        return OutgoingFile.FromPath(full);
    }

    private void Guard(string peerPin)
    {
        if (!_isOpenTo(peerPin)) throw new ClickDropException(Reasons.BrowseOff, Messages.Describe(Reasons.BrowseOff));
    }

    /// <summary>Turns "rootId/a/b" into a full path inside that root, checking every step on the way.</summary>
    public string Resolve(string path, out SharedRoot root)
    {
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw NotFound();
        string id = parts[0];
        root = _roots().FirstOrDefault(r => r.Id == id) ?? throw NotFound();
        string current = Path.GetFullPath(root.Path);
        string rootFull = current.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (string segment in parts.Skip(1))
        {
            if (segment is "." or ".." || segment.IndexOfAny(new[] { '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || segment.Trim().Length == 0)
                throw NotFound();
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (!info.Exists || !Allowed(info)) throw NotFound();
        }
        string full = Path.GetFullPath(current);
        if (!(full + Path.DirectorySeparatorChar).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) throw NotFound();
        return full;
    }

    /// <summary>Never offered: links and junctions, hidden and system items, app data and secret-looking files.</summary>
    public static bool Allowed(FileSystemInfo item)
    {
        try
        {
            FileAttributes a = item.Attributes;
            if ((a & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
        }
        catch (Exception)
        {
            return false;
        }
        if (item.Name.StartsWith('.') || DeniedNames.Contains(item.Name)) return false;
        return item is not FileInfo || !DeniedExtensions.Contains(Path.GetExtension(item.Name));
    }

    private static ClickDropException NotFound() => new(Reasons.NotFound, Messages.Describe(Reasons.NotFound));
}
