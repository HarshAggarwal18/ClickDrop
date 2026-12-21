using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ClickDrop.Core.Transfer;

public enum TransferDirection
{
    Outgoing,
    Incoming,
}

public enum TransferState
{
    Connecting,
    WaitingForApproval,
    Transferring,
    Done,
    PartlyDone,
    Failed,
    Canceled,
    Declined,
}

public enum FileState
{
    Pending,
    Transferring,
    Done,
    Failed,
    Skipped,
}

/// <summary>A file this device wants to send.</summary>
public sealed class OutgoingFile
{
    public OutgoingFile(string name, long size, Func<Stream> open, string? localPath = null, string? mime = null, string? folder = null)
    {
        Name = name;
        Size = size;
        Open = open;
        LocalPath = localPath;
        Mime = mime;
        Folder = folder;
    }

    /// <summary>For a file inside a sent folder: its folder, relative and split by "/", starting with the sent folder's name.</summary>
    public string? Folder { get; }

    public string Name { get; }

    /// <summary>Size in bytes, or -1 when unknown.</summary>
    public long Size { get; }

    public Func<Stream> Open { get; }

    public string? LocalPath { get; }

    public string? Mime { get; }

    public static OutgoingFile FromPath(string path, string? folder = null)
    {
        var info = new FileInfo(path);
        return new OutgoingFile(info.Name, info.Length,
            () => new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                BufferSize = 0,
                Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
            }),
            localPath: path, folder: folder);
    }

    /// <summary>
    /// Every file in a folder and its subfolders, keeping where each sits. Links and junctions are not followed,
    /// so a folder can't pull in files from elsewhere on the disk. Hidden and system files are left out.
    /// </summary>
    public static List<OutgoingFile> FromFolder(string folder, int maxFiles = 5000)
    {
        var list = new List<OutgoingFile>();
        string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string top = Path.GetFileName(root);
        if (top.Length == 0) throw new ArgumentException("A whole drive can't be sent. Choose a folder.");
        var pending = new Stack<(string Path, string Rel)>();
        pending.Push((root, top));
        while (pending.Count > 0)
        {
            var (dir, rel) = pending.Pop();
            var info = new DirectoryInfo(dir);
            foreach (FileSystemInfo entry in info.EnumerateFileSystemInfos())
            {
                FileAttributes a = entry.Attributes;
                if ((a & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (entry is DirectoryInfo sub) pending.Push((sub.FullName, rel + "/" + sub.Name));
                else
                {
                    list.Add(FromPath(entry.FullName, rel));
                    if (list.Count > maxFiles) throw new InvalidOperationException($"This folder has more than {maxFiles} files. Send smaller folders.");
                }
            }
        }
        return list;
    }
}

public sealed record FileSnapshot(
    string Name, long Size, long BytesDone, FileState State, string? Reason,
    string? SavedPath, bool Held, string? HoldReason, string? Sha256);

public sealed record TransferSnapshot(
    string Id, TransferDirection Direction, string PeerPin, string PeerName, DateTimeOffset Started,
    TransferState State, string? Error, long TotalBytes, long BytesDone, double BytesPerSecond,
    IReadOnlyList<FileSnapshot> Files)
{
    public bool IsFinished => State is TransferState.Done or TransferState.PartlyDone or TransferState.Failed
        or TransferState.Canceled or TransferState.Declined;

    /// <summary>Seconds left at the current speed, or null when unknown.</summary>
    public double? SecondsLeft => BytesPerSecond > 1 && TotalBytes > 0 && BytesDone <= TotalBytes
        ? (TotalBytes - BytesDone) / BytesPerSecond
        : null;
}

/// <summary>Mutable state of one transfer, shared between the worker and the UI through snapshots.</summary>
public sealed class TransferJob
{
    private readonly object _lock = new();
    private readonly List<FileSnapshot> _files;
    private readonly CancellationTokenSource _cts = new();
    private TransferState _state = TransferState.Connecting;
    private string? _error;
    private long _bytesDone;
    private double _speed;
    private long _speedWindowBytes;
    private DateTimeOffset _speedWindowStart = DateTimeOffset.UtcNow;

    public TransferJob(string id, TransferDirection direction, string peerPin, string peerName,
        IReadOnlyList<(string Name, long Size)> files, IReadOnlyList<OutgoingFile>? sources = null)
    {
        Id = id;
        Direction = direction;
        PeerPin = peerPin;
        PeerName = peerName;
        Sources = sources;
        _files = files.Select(f => new FileSnapshot(f.Name, f.Size, 0, FileState.Pending, null, null, false, null, null)).ToList();
    }

    public string Id { get; }

    public TransferDirection Direction { get; }

    public string PeerPin { get; }

    public string PeerName { get; }

    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;

    /// <summary>What was sent, so a failed send can be retried.</summary>
    public IReadOnlyList<OutgoingFile>? Sources { get; }

    public CancellationToken Token => _cts.Token;

    public bool IsCanceled => _cts.IsCancellationRequested;

    public void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void SetState(TransferState state, string? error = null)
    {
        lock (_lock)
        {
            _state = state;
            if (error is not null) _error = error;
        }
    }

    public void SetFiles(Func<int, FileSnapshot, FileSnapshot> change)
    {
        lock (_lock)
        {
            for (int i = 0; i < _files.Count; i++) _files[i] = change(i, _files[i]);
        }
    }

    public void SetFile(int index, Func<FileSnapshot, FileSnapshot> change)
    {
        lock (_lock) _files[index] = change(_files[index]);
    }

    public void AddBytes(int index, long count)
    {
        lock (_lock)
        {
            _bytesDone += count;
            _files[index] = _files[index] with { BytesDone = _files[index].BytesDone + count };
            _speedWindowBytes += count;
            var now = DateTimeOffset.UtcNow;
            double seconds = (now - _speedWindowStart).TotalSeconds;
            if (seconds >= 0.5)
            {
                double current = _speedWindowBytes / seconds;
                _speed = _speed <= 0 ? current : (_speed * 0.6) + (current * 0.4);
                _speedWindowBytes = 0;
                _speedWindowStart = now;
            }
        }
    }

    public TransferSnapshot Snapshot()
    {
        lock (_lock)
        {
            long total = _files.Where(f => f.State != FileState.Skipped && f.Size > 0).Sum(f => f.Size);
            return new TransferSnapshot(Id, Direction, PeerPin, PeerName, Started, _state, _error,
                total, _bytesDone, _state == TransferState.Transferring ? _speed : 0, _files.ToList());
        }
    }
}
