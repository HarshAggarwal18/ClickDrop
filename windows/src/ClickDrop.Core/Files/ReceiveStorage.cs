using System;
using System.IO;
using System.Threading;

namespace ClickDrop.Core.Files;

public sealed record ReceivedFile(string Path, bool Held, string? HoldReason);

/// <summary>Where verified files end up. Each platform has its own (Windows folders, Android Inbox).</summary>
public interface IReceiveStorage
{
    /// <summary>Free space where incoming files are written.</summary>
    long AvailableBytes();

    /// <param name="folder">Safe relative folder ("Trip/Day 1") from <see cref="FileNames.SafeFolder"/>, or null.</param>
    IIncomingFile Create(string transferId, int index, string safeName, long expectedSize, string? folder = null);

    /// <summary>A name for a received folder that doesn't clash with one already there: "Trip", else "Trip (1)", …</summary>
    string UniqueFolderName(string safeName);
}

public interface IIncomingFile : IDisposable
{
    Stream Stream { get; }

    /// <summary>Called only after the size and SHA-256 matched. Moves the file into place.</summary>
    ReceivedFile Commit(ReadOnlySpan<byte> header);

    /// <summary>Deletes the partial file.</summary>
    void Abort();
}

/// <summary>
/// Saves into a folder. Files are written to a hidden staging folder inside it (same drive, so the final
/// move is instant), checked, then moved to the folder or, if held, to its Review subfolder.
/// </summary>
public sealed class FolderReceiveStorage : IReceiveStorage
{
    public const string StagingFolderName = ".clickdrop-incoming";
    public const string ReviewFolderName = "Review (held)";

    private readonly Func<string, ReadOnlySpan<byte>, FileVerdict> _classify;
    private readonly Action<string>? _markFromOtherDevice;
    private int _counter;

    public FolderReceiveStorage(string saveFolder, Func<string, ReadOnlySpan<byte>, FileVerdict>? classify = null,
        Action<string>? markFromOtherDevice = null)
    {
        SaveFolder = saveFolder;
        _classify = classify ?? ((name, header) => FileTypes.ClassifyForWindows(name, header));
        _markFromOtherDevice = markFromOtherDevice;
    }

    public string SaveFolder { get; }

    public string StagingFolder => Path.Combine(SaveFolder, StagingFolderName);

    public string ReviewFolder => Path.Combine(SaveFolder, ReviewFolderName);

    public long AvailableBytes()
    {
        try
        {
            Directory.CreateDirectory(SaveFolder);
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(SaveFolder))!).AvailableFreeSpace;
        }
        catch (Exception)
        {
            return long.MaxValue;
        }
    }

    /// <summary>Deletes partial files left by transfers that never finished.</summary>
    public void CleanUpAbandoned()
    {
        try
        {
            if (!Directory.Exists(StagingFolder)) return;
            foreach (string f in Directory.EnumerateFiles(StagingFolder, "*.part"))
            {
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception)
        {
            // Nothing to clean or no access; not worth failing over.
        }
    }

    public string UniqueFolderName(string safeName)
    {
        for (int n = 0; n < 10_000; n++)
        {
            string candidate = n == 0 ? safeName : $"{safeName} ({n})";
            string path = Path.Combine(SaveFolder, candidate);
            if (!Directory.Exists(path) && !File.Exists(path) && !Directory.Exists(Path.Combine(ReviewFolder, candidate))) return candidate;
        }
        return safeName + " " + Guid.NewGuid().ToString("N")[..6];
    }

    public IIncomingFile Create(string transferId, int index, string safeName, long expectedSize, string? folder = null)
    {
        DirectoryInfo staging = Directory.CreateDirectory(StagingFolder);
        try
        {
            if (OperatingSystem.IsWindows()) staging.Attributes |= FileAttributes.Hidden;
        }
        catch (IOException) { }

        string tid = new string(Array.FindAll(transferId.ToCharArray(), char.IsLetterOrDigit));
        if (tid.Length > 32) tid = tid[..32];
        string partPath = Path.Combine(StagingFolder, $"{tid}-{index}-{Interlocked.Increment(ref _counter)}.part");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 1 << 20,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (expectedSize > 0) options.PreallocationSize = expectedSize;
        var stream = new FileStream(partPath, options);
        return new IncomingFile(this, stream, partPath, safeName, folder);
    }

    /// <summary>The folder inside <paramref name="baseFolder"/>; refuses anything that would end up outside it.</summary>
    private static string Inside(string baseFolder, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return baseFolder;
        string full = Path.GetFullPath(Path.Combine(baseFolder, relative.Replace('/', Path.DirectorySeparatorChar)));
        string root = Path.GetFullPath(baseFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("A folder name tried to leave the save folder.");
        return full;
    }

    private sealed class IncomingFile : IIncomingFile
    {
        private readonly FolderReceiveStorage _owner;
        private readonly string _partPath;
        private readonly string _name;
        private readonly string? _folder;
        private bool _finished;

        public IncomingFile(FolderReceiveStorage owner, FileStream stream, string partPath, string name, string? folder)
        {
            _owner = owner;
            Stream = stream;
            _partPath = partPath;
            _name = name;
            _folder = folder;
        }

        public Stream Stream { get; }

        public ReceivedFile Commit(ReadOnlySpan<byte> header)
        {
            Stream.Flush();
            Stream.Dispose();
            FileVerdict verdict = _owner._classify(_name, header);
            try
            {
                _owner._markFromOtherDevice?.Invoke(_partPath);
            }
            catch (Exception)
            {
                // Mark of the Web can't be written on FAT/exFAT drives; the file is still checked and held as usual.
            }
            string folder = Inside(verdict.Hold ? _owner.ReviewFolder : _owner.SaveFolder, _folder);
            Directory.CreateDirectory(folder);
            string final = MoveUnique(_partPath, folder, _name);
            _finished = true;
            return new ReceivedFile(final, verdict.Hold, verdict.HoldReason);
        }

        public void Abort()
        {
            if (_finished) return;
            _finished = true;
            try { Stream.Dispose(); } catch { }
            try { File.Delete(_partPath); } catch { }
        }

        public void Dispose()
        {
            if (!_finished) Abort();
        }
    }

    /// <summary>Moves without ever replacing an existing file: "name.ext", then "name (1).ext", …</summary>
    public static string MoveUnique(string source, string folder, string name)
    {
        for (int n = 0; n < 10_000; n++)
        {
            string candidate = Path.Combine(folder, n == 0 ? name : FileNames.Numbered(name, n));
            if (File.Exists(candidate) || Directory.Exists(candidate)) continue;
            try
            {
                File.Move(source, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Someone created it in the meantime; try the next number.
            }
        }
        throw new IOException("Could not find a free file name.");
    }
}
