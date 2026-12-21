using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ClickDrop.Core.Files;
using Microsoft.Win32;
using Windows.Security.Credentials.UI;

namespace ClickDrop.App.Services;

public enum PasswordCheck { Ok, Wrong, LockedOut, NotSet }

/// <summary>
/// The password that switches file browsing on. The password itself is never stored: only a salted,
/// deliberately slow one-way hash (PBKDF2-HMAC-SHA256, 600,000 rounds), and that record is itself encrypted
/// with Windows DPAPI for this Windows account, so a copied file is useless on another PC or account.
/// Five wrong tries lock it for 15 minutes.
/// Limit: a program already running as you could ask DPAPI too, or watch you type. That is why
/// browsing also asks for Windows Hello, switches itself off, and is never on after a restart.
/// </summary>
public sealed class BrowsePassword
{
    public const int MinLength = 8;
    private const int Iterations = 600_000;
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClickDrop browse password v1");
    private readonly string _path;
    private readonly object _lock = new();

    private sealed class Record
    {
        [JsonPropertyName("salt")] public string Salt { get; set; } = "";
        [JsonPropertyName("hash")] public string Hash { get; set; } = "";
        [JsonPropertyName("rounds")] public int Rounds { get; set; } = Iterations;
        [JsonPropertyName("failures")] public int Failures { get; set; }
        [JsonPropertyName("lockedUntil")] public long LockedUntil { get; set; }
    }

    public BrowsePassword(string path) => _path = path;

    public bool IsSet => Read() is not null;

    /// <summary>When a lockout ends, if one is running.</summary>
    public DateTimeOffset? LockedUntil
    {
        get
        {
            Record? r = Read();
            if (r is null || r.LockedUntil == 0) return null;
            var until = DateTimeOffset.FromUnixTimeMilliseconds(r.LockedUntil);
            return until > DateTimeOffset.UtcNow ? until : null;
        }
    }

    public int TriesLeft => Math.Max(0, MaxFailures - (Read()?.Failures ?? 0));

    public static string? Weakness(string password)
    {
        if (password.Length < MinLength) return $"Use at least {MinLength} characters.";
        if (password.Distinct().Count() < 4) return "Use a less repetitive password.";
        return null;
    }

    /// <summary>Sets the first password, or replaces it (the caller checks the old one first).</summary>
    public void Set(string password)
    {
        if (Weakness(password) is string w) throw new ArgumentException(w);
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        lock (_lock) Write(new Record { Salt = Convert.ToBase64String(salt), Hash = Convert.ToBase64String(hash) });
    }

    /// <summary>Slow on purpose (about half a second); call it off the UI thread.</summary>
    public PasswordCheck Check(string password)
    {
        lock (_lock)
        {
            Record? r = Read();
            if (r is null) return PasswordCheck.NotSet;
            if (r.LockedUntil > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return PasswordCheck.LockedOut;
            byte[] expected = Convert.FromBase64String(r.Hash);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(r.Salt), r.Rounds, HashAlgorithmName.SHA256, expected.Length);
            if (CryptographicOperations.FixedTimeEquals(expected, actual))
            {
                r.Failures = 0;
                r.LockedUntil = 0;
                Write(r);
                return PasswordCheck.Ok;
            }
            r.Failures++;
            if (r.Failures >= MaxFailures)
            {
                r.Failures = 0;
                r.LockedUntil = DateTimeOffset.UtcNow.Add(Lockout).ToUnixTimeMilliseconds();
                Write(r);
                return PasswordCheck.LockedOut;
            }
            Write(r);
            return PasswordCheck.Wrong;
        }
    }

    /// <summary>Forgets the password (after Windows Hello). Browsing stays off until a new one is set.</summary>
    public void Forget()
    {
        lock (_lock) { try { File.Delete(_path); } catch (IOException) { } }
    }

    private Record? Read()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            Record? r = JsonSerializer.Deserialize<Record>(plain);
            return r is { Salt.Length: > 0, Hash.Length: > 0 } ? r : null;
        }
        catch (Exception e)
        {
            Log.Error("Browse password record unreadable", e);
            return null;
        }
    }

    private void Write(Record r)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        byte[] data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(r), Entropy, DataProtectionScope.CurrentUser);
        string tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, _path, true);
    }
}

public enum HelloResult { Verified, NotAvailable, Canceled, Failed }

/// <summary>Windows Hello (face, fingerprint or PIN) as a second check.</summary>
public static class WindowsHello
{
    public static async Task<bool> IsAvailableAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception) { return false; }
    }

    public static async Task<HelloResult> VerifyAsync(IntPtr window, string message)
    {
        try
        {
            if (!await IsAvailableAsync()) return HelloResult.NotAvailable;
            UserConsentVerificationResult r = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, message);
            return r switch
            {
                UserConsentVerificationResult.Verified => HelloResult.Verified,
                UserConsentVerificationResult.Canceled => HelloResult.Canceled,
                UserConsentVerificationResult.DeviceNotPresent or UserConsentVerificationResult.NotConfiguredForUser
                    or UserConsentVerificationResult.DisabledByPolicy => HelloResult.NotAvailable,
                _ => HelloResult.Failed,
            };
        }
        catch (Exception e)
        {
            Log.Error("Windows Hello failed", e);
            return HelloResult.Failed;
        }
    }
}

public sealed record BrowseLogEntry(DateTimeOffset When, string Device, string Action, string Path);

/// <summary>
/// Whether a paired phone may browse this PC right now. Off by default and after every start (kept in memory
/// only). Switches itself off when the time is up, when Windows locks, sleeps or signs out, and when the phone
/// pulls an unusual amount (more than 200 files or 20 GB in one session, or over 300 requests a minute).
/// </summary>
public sealed class BrowseSharing : IDisposable
{
    public const int MaxFiles = 200;
    public const long MaxBytes = 20L << 30;
    public const int MaxRequestsPerMinute = 300;

    private readonly object _lock = new();
    private readonly Func<Settings> _settings;
    private readonly Queue<DateTimeOffset> _recent = new();
    private readonly List<BrowseLogEntry> _log = new();
    private System.Threading.Timer? _timer;
    private string? _pin;
    private string _deviceName = "";
    private int _files;
    private long _bytes;

    public FolderBrowseSource Source { get; }

    /// <summary>Raised on any change, with a reason when it switched itself off.</summary>
    public event Action<string?>? Changed;

    public BrowseSharing(Func<Settings> settings)
    {
        _settings = settings;
        Source = new FolderBrowseSource(IsOpenTo, Roots, Record);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;
    }

    public string? OpenPin { get { lock (_lock) return _pin; } }
    public DateTimeOffset? Until { get; private set; }
    public bool IsOn => OpenPin is not null;

    public IReadOnlyList<BrowseLogEntry> Log { get { lock (_lock) return _log.ToList(); } }

    public bool IsOpenTo(string pin)
    {
        lock (_lock)
        {
            if (_pin is null || pin != _pin) return false;
            if (Until is { } u && DateTimeOffset.UtcNow >= u) { TurnOffLocked(); return false; }
            return true;
        }
    }

    /// <summary>Only after the password (and Windows Hello, when set up) were checked.</summary>
    public void TurnOn(string pin, string deviceName)
    {
        int minutes = Math.Clamp(_settings().BrowseMinutes, 1, 240);
        lock (_lock)
        {
            _pin = pin;
            _deviceName = deviceName;
            _files = 0;
            _bytes = 0;
            _recent.Clear();
            Until = DateTimeOffset.UtcNow.AddMinutes(minutes);
            _timer?.Dispose();
            _timer = new System.Threading.Timer(_ => TurnOff("Time's up: browsing switched itself off."), null, TimeSpan.FromMinutes(minutes), System.Threading.Timeout.InfiniteTimeSpan);
            _log.Add(new BrowseLogEntry(DateTimeOffset.Now, deviceName, "on", $"for {minutes} min"));
        }
        Changed?.Invoke(null);
    }

    public void TurnOff(string? why = null)
    {
        bool was;
        lock (_lock)
        {
            was = _pin is not null;
            TurnOffLocked();
        }
        if (was) Changed?.Invoke(why);
    }

    private void TurnOffLocked()
    {
        if (_pin is not null) _log.Add(new BrowseLogEntry(DateTimeOffset.Now, _deviceName, "off", ""));
        _pin = null;
        Until = null;
        _timer?.Dispose();
        _timer = null;
    }

    public void ClearLog() { lock (_lock) _log.Clear(); Changed?.Invoke(null); }

    /// <summary>The folders a phone sees at the top. Missing folders are left out.</summary>
    public IReadOnlyList<SharedRoot> Roots()
    {
        Settings s = _settings();
        var paths = new List<(string Name, string Path)>();
        if (s.BrowseScope == "user")
        {
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                         Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic })
                paths.Add((Path.GetFileName(Environment.GetFolderPath(f).TrimEnd('\\')), Environment.GetFolderPath(f)));
            paths.Add(("Downloads", AppPaths.Downloads()));
            string system = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    if (string.Equals(d.RootDirectory.FullName, system, StringComparison.OrdinalIgnoreCase)) continue;
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Drive" : d.VolumeLabel;
                    paths.Add(($"{label} ({d.Name.TrimEnd('\\')})", d.RootDirectory.FullName));
                }
                catch (IOException) { }
            }
        }
        foreach (string p in s.BrowseFolders) paths.Add((Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p, p));

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<SharedRoot>();
        foreach ((string name, string path) in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) || !seenPaths.Add(Path.GetFullPath(path))) continue;
            string clean = new string(name.Where(c => c != '/' && c != '\\' && !char.IsControl(c)).ToArray()).Trim();
            if (clean.Length == 0 || clean == "." || clean == "..") clean = "Folder";
            string id = clean;
            for (int i = 2; !used.Add(id); i++) id = $"{clean} ({i})";
            roots.Add(new SharedRoot(id, clean, Path.GetFullPath(path)));
        }
        return roots;
    }

    private void Record(string pin, string action, string path)
    {
        string? stop = null;
        lock (_lock)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            _recent.Enqueue(now);
            while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromMinutes(1)) _recent.Dequeue();
            if (action == "get")
            {
                _files++;
                try { _bytes += new FileInfo(Source.Resolve(path, out _)).Length; } catch (Exception) { }
            }
            _log.Add(new BrowseLogEntry(DateTimeOffset.Now, _deviceName, action, path.Length == 0 ? "/" : path));
            if (_log.Count > 2000) _log.RemoveRange(0, _log.Count - 2000);
            if (_files > MaxFiles || _bytes > MaxBytes) stop = $"Browsing switched itself off: {_deviceName} asked for more than {MaxFiles} files or 20 GB. If that wasn't you, remove the device in Devices.";
            else if (_recent.Count > MaxRequestsPerMinute) stop = $"Browsing switched itself off: {_deviceName} made an unusual number of requests. If that wasn't you, remove the device in Devices.";
        }
        if (stop is not null)
        {
            TurnOff(stop);
            throw new ClickDrop.Core.Node.ClickDropException(ClickDrop.Core.Protocol.Reasons.BrowseOff, stop);
        }
        Changed?.Invoke(null);
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteDisconnect)
            TurnOff("This PC was locked, so browsing switched off.");
    }

    private void OnPowerMode(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) TurnOff("This PC went to sleep, so browsing switched off.");
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        TurnOff();
    }
}
