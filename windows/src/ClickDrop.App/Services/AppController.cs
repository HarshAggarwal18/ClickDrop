using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ClickDrop.App.Views;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;
using Microsoft.Win32;

namespace ClickDrop.App.Services;

/// <summary>Lets the save folder change without restarting the engine.</summary>
public sealed class SwitchableStorage : IReceiveStorage
{
    private volatile FolderReceiveStorage _current;

    public SwitchableStorage(FolderReceiveStorage initial)
    {
        _current = initial;
    }

    public FolderReceiveStorage Current { get => _current; set => _current = value; }

    public long AvailableBytes() => _current.AvailableBytes();

    public IIncomingFile Create(string transferId, int index, string safeName, long expectedSize, string? folder = null) =>
        _current.Create(transferId, index, safeName, expectedSize, folder);

    public string UniqueFolderName(string safeName) => _current.UniqueFolderName(safeName);
}

public enum Reachability
{
    Unknown,
    Checking,
    Reachable,
    Unreachable,
}

/// <summary>Owns the engine and connects it to the tray, shortcuts and windows. Lives on the UI thread.</summary>
public sealed class AppController : INodeHost, IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Dictionary<string, TransferItem> _transferIndex = new();
    private readonly Queue<(IncomingRequest Request, TaskCompletionSource<bool> Answer)> _approvals = new();
    private readonly DispatcherTimer _presenceTimer;
    private HotkeyManager? _hotkeys;
    private TrayIcon? _tray;
    private MainWindow? _main;
    private PairWindow? _pair;
    private Capsule? _capsule;
    private bool _showingApproval;
    private int _pinging;

    public AppController(Dispatcher ui)
    {
        _ui = ui;
        Settings = Settings.Load();
        if (Settings.ShortcutScheme < 2)
        {
            // 1.1 moved every shortcut to Ctrl+Shift; older choices give way once.
            Settings.Shortcuts.Clear();
            Settings.ShortcutScheme = 2;
            Settings.Save();
        }
        Identity = IdentityStore.LoadOrCreate();
        Trust = new TrustStore(Path.Combine(AppPaths.Config, "devices.json"));
        Storage = new SwitchableStorage(MakeStorage(Settings.SaveFolder));
        Node = new ClickDropNode(new NodeOptions { DeviceName = Settings.DeviceName, Kind = ProtocolInfo.KindWindows },
            Identity, Trust, Storage, this);
        Node.TransferChanged += s => _ui.BeginInvoke(() => OnTransferChanged(s));
        Node.Paired += d => _ui.BeginInvoke(() => OnPaired(d));
        Node.PairingFailed += reason => _ui.BeginInvoke(() => _pair?.ShowFailed(reason));
        Node.ClipReceived += c => _ui.BeginInvoke(() => OnClip(c));
        Trust.Changed += () => _ui.BeginInvoke(RefreshDevices);
        BrowsePassword = new BrowsePassword(Path.Combine(AppPaths.Local, "browse-lock.bin"));
        Sharing = new BrowseSharing(() => Settings);
        Sharing.Changed += why => _ui.BeginInvoke(() =>
        {
            if (why is not null) Capsule().ShowMessage("File browsing is off", why, isError: false);
            BrowseChanged?.Invoke();
        });
        Node.BrowseSource = Sharing.Source;
        // Each reachability check wakes the phone's Wi-Fi and processor, so it runs often only while you're looking.
        _presenceTimer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => MaybeCheckReachable(), _ui);
        _gamingTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => UpdateGaming(), _ui);
        if (Settings.Gaming == GamingMode.Automatic) _gamingTimer.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        // Checked hourly whether a day has passed; the first check waits a few minutes after start.
        _updateTimer = new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.Background, (_, _) => _ = DailyUpdateCheckAsync(), _ui);
        _updateTimer.Start();
        DispatcherTimer first = new(TimeSpan.FromMinutes(3), DispatcherPriority.Background, (t, args) =>
        {
            ((DispatcherTimer)t!).Stop();
            if (Installer.IsInstalledCopy) Updater.Clear(); // the download that installed this version
            _ = DailyUpdateCheckAsync();
        }, _ui);
        first.Start();
        UpdateGaming();
        RefreshDevices();
    }

    /// <summary>Runs "Check connection" for one device (network, same subnet, Windows network type, an encrypted ping).</summary>
    public async Task<ClickDrop.Core.Net.ConnectionReport> CheckConnectionAsync(TrustedDevice device)
    {
        bool? isPublic = await Task.Run(NetworkKind.AnyPublic);
        var report = await ClickDrop.Core.Net.ConnectionCheck.RunAsync(Node, device, isPublic, CancellationToken.None);
        if (device.Pin == Target()?.Pin)
        {
            TargetReachability = report.Reachable ? Reachability.Reachable : Reachability.Unreachable;
            StateChanged?.Invoke();
        }
        Log.Info($"Connection check for {device.Name}: {(report.Reachable ? "reachable" : "not reachable")}");
        return report;
    }

    // ───────────────────────── file browsing ─────────────────────────

    /// <summary>The password that switches browsing of this PC on (stored only as an encrypted slow hash).</summary>
    public BrowsePassword BrowsePassword { get; }

    /// <summary>Whether a phone may browse this PC right now (in memory only: always off after a restart).</summary>
    public BrowseSharing Sharing { get; }

    public event Action? BrowseChanged;

    /// <summary>
    /// Asks for Windows Hello when it's set up. Returns null when verified (or not set up), else why it stopped.
    /// </summary>
    public async Task<string?> VerifyPersonAsync(System.Windows.Window owner, string message)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        HelloResult r = await WindowsHello.VerifyAsync(hwnd, message);
        return r switch
        {
            HelloResult.Verified or HelloResult.NotAvailable => null,
            HelloResult.Canceled => "Windows Hello was canceled, so nothing changed.",
            _ => "Windows Hello couldn't confirm it's you, so nothing changed.",
        };
    }

    public void SetBrowseScope(string scope)
    {
        Settings.BrowseScope = scope == "user" ? "user" : "chosen";
        SaveSettings();
        BrowseChanged?.Invoke();
    }

    public void SetBrowseMinutes(int minutes)
    {
        Settings.BrowseMinutes = Math.Clamp(minutes, 1, 240);
        SaveSettings();
        BrowseChanged?.Invoke();
    }

    public void AddBrowseFolder(string folder)
    {
        string full = Path.GetFullPath(folder);
        if (!Settings.BrowseFolders.Contains(full, StringComparer.OrdinalIgnoreCase)) Settings.BrowseFolders.Add(full);
        SaveSettings();
        BrowseChanged?.Invoke();
    }

    public void RemoveBrowseFolder(string folder)
    {
        Settings.BrowseFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        SaveSettings();
        BrowseChanged?.Invoke();
    }

    /// <summary>Lists a folder on the phone (the phone must have browsing switched on for this PC).</summary>
    public Task<BrowseListing> ListPhoneAsync(string pin, string path) => Node.ListRemoteAsync(pin, path);

    /// <summary>Asks the phone for a copy of one file; it arrives in the save folder like any transfer.</summary>
    public Task<string> DownloadFromPhoneAsync(string pin, string path) => Node.RequestFileAsync(pin, path);

    // ───────────────────────── gaming mode ─────────────────────────

    private readonly DispatcherTimer _gamingTimer;

    /// <summary>True while gaming mode is in effect: progress and copied-item pop-ups stay hidden and the speed cap applies.</summary>
    public bool IsGaming { get; private set; }

    public void SetGaming(GamingMode mode, int speedMB)
    {
        Settings.Gaming = mode;
        Settings.GamingSpeedMB = speedMB;
        Settings.Save();
        // Watching for full-screen games costs a little; only do it in Automatic mode.
        if (mode == GamingMode.Automatic) _gamingTimer.Start(); else _gamingTimer.Stop();
        UpdateGaming();
    }

    private void UpdateGaming()
    {
        bool gaming = Settings.Gaming switch
        {
            GamingMode.On => true,
            GamingMode.Automatic => FullScreen.IsActive(),
            _ => false,
        };
        Node.Throttle.BytesPerSecond = gaming ? Settings.GamingSpeedMB * 1_000_000L : 0;
        if (gaming == IsGaming) return;
        IsGaming = gaming;
        if (gaming && _capsule is { IsAsking: false }) _capsule.Dismiss();
        Log.Info(gaming ? "Gaming mode on" : "Gaming mode off");
        StateChanged?.Invoke();
    }

    public Settings Settings { get; }

    public DeviceIdentity Identity { get; }

    public TrustStore Trust { get; }

    public SwitchableStorage Storage { get; }

    public ClickDropNode Node { get; }

    public ObservableCollection<TransferItem> TransferItems { get; } = new();

    /// <summary>Finished transfers kept across restarts (History page).</summary>
    public TransferHistory History { get; } = new();

    public ObservableCollection<DeviceItem> Devices { get; } = new();

    /// <summary>Shortcuts that couldn't be registered because Windows or another app holds them.</summary>
    public HashSet<ShortcutAction> ShortcutClashes { get; } = new();

    public event Action? ShortcutsChanged;

    public string? StartError { get; private set; }

    public Reachability TargetReachability { get; private set; } = Reachability.Unknown;

    public event Action? StateChanged;

    public bool IsPaused => Node.IsPaused;

    // ───────────────────────── startup ─────────────────────────

    public async Task StartAsync()
    {
        try
        {
            Storage.Current.CleanUpAbandoned();
        }
        catch (Exception e)
        {
            Log.Error("Cleanup of partial files failed", e);
        }

        try
        {
            await Node.StartAsync();
            Log.Info($"Listening on port {Node.Port}");
        }
        catch (SocketException e)
        {
            StartError = $"Port {ProtocolInfo.DefaultPort} is in use by another program, so this PC can't receive. Close it and restart ClickDrop.";
            Log.Error("Couldn't start listening", e);
        }

        _hotkeys = new HotkeyManager();
        RegisterShortcuts();
        RefreshIntegration();

        _tray = new TrayIcon(this);
        _presenceTimer.Start();
        _ = CheckReachableAsync();
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _presenceTimer.Stop();
        _gamingTimer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _updateTimer.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Sharing.Dispose();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        try { Node.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }

    private static FolderReceiveStorage MakeStorage(string folder) =>
        new(folder, markFromOtherDevice: path =>
        {
            try { MarkOfTheWeb.Apply(path); }
            catch (Exception e) { Log.Error("Couldn't mark a received file", e); }
        });

    // ───────────────────────── devices ─────────────────────────

    /// <summary>Where the send shortcut and drops go: the chosen device, else the one seen most recently.</summary>
    public TrustedDevice? Target()
    {
        IReadOnlyList<TrustedDevice> all = Trust.All();
        if (Settings.PreferredDevice is string pin && all.FirstOrDefault(d => d.Pin == pin) is TrustedDevice chosen) return chosen;
        return all.OrderByDescending(d => d.LastSeen ?? d.PairedAt).FirstOrDefault();
    }

    public void SetTarget(string pin)
    {
        Settings.PreferredDevice = pin;
        SaveSettings();
        TargetReachability = Reachability.Unknown;
        StateChanged?.Invoke();
        _ = CheckReachableAsync();
    }

    private void RefreshDevices()
    {
        IReadOnlyList<TrustedDevice> all = Trust.All().OrderByDescending(d => d.PairedAt).ToList();
        foreach (DeviceItem gone in Devices.Where(i => all.All(d => d.Pin != i.Pin)).ToList()) Devices.Remove(gone);
        foreach (TrustedDevice d in all)
        {
            DeviceItem? item = Devices.FirstOrDefault(i => i.Pin == d.Pin);
            if (item is null)
            {
                item = new DeviceItem(d);
                item.AutoReceiveChanged += (i, on) => Trust.Update(i.Pin, x => x.AutoReceive = on);
                item.ClipboardChanged += (i, on) => SetClipboardAllowed(i.Pin, on);
                Devices.Add(item);
            }
            else
            {
                item.Refresh(d);
            }
        }
        StateChanged?.Invoke();
    }

    public void ForgetDevice(string pin)
    {
        if (Trust.Remove(pin))
        {
            foreach (TransferSnapshot s in Node.Transfers().Where(s => s.PeerPin == pin && !s.IsFinished)) Node.Cancel(s.Id);
            if (Settings.PreferredDevice == pin) { Settings.PreferredDevice = null; SaveSettings(); }
            if (Sharing.OpenPin == pin) Sharing.TurnOff();
            Log.Info("Removed a paired device");
            TargetReachability = Reachability.Unknown;
            _ = CheckReachableAsync();
        }
    }

    private readonly DispatcherTimer _updateTimer;
    private readonly Updater _updater = new();

    /// <summary>The newest release when it's newer than this copy, else null.</summary>
    public async Task<Updater.Release?> CheckForUpdateAsync()
    {
        Updater.Release latest = await _updater.LatestAsync();
        Settings.LastUpdateCheck = DateTimeOffset.UtcNow;
        Settings.Save();
        return Updater.IsNewer(latest.Version, Installer.Version) ? latest : null;
    }

    /// <summary>Downloads and checks the update, then hands over: the new exe closes this one and replaces the installed copy.</summary>
    public async Task InstallUpdateAsync(Updater.Release release, IProgress<double>? progress)
    {
        string exe = await _updater.DownloadAsync(release, progress);
        Log.Info($"Update {release.Version} downloaded and checked; handing over");
        Updater.HandOver(exe);
    }

    private async Task DailyUpdateCheckAsync()
    {
        if (!Settings.AutoUpdate || _sessionLocked || _suspended) return;
        if (DateTimeOffset.UtcNow - Settings.LastUpdateCheck < TimeSpan.FromHours(24)) return;
        try
        {
            Updater.Release? update = await CheckForUpdateAsync();
            if (update is null || update.Version == Settings.AnnouncedVersion) return;
            Settings.AnnouncedVersion = update.Version;
            Settings.Save();
            Capsule().ShowMessage($"ClickDrop {update.Version} is out", "Open ClickDrop › Settings › Updates to install it.", isError: false);
        }
        catch (Exception e)
        {
            Log.Info("Update check failed: " + e.Message);
        }
    }

    private bool _sessionLocked;
    private bool _suspended;
    private DateTimeOffset _lastPresenceCheck = DateTimeOffset.MinValue;

    /// <summary>How often the phone is checked: every 30 s with ClickDrop's window open, else every 10 min (15 on battery), never while locked or asleep.</summary>
    public TimeSpan PresenceInterval =>
        _main is not null ? TimeSpan.FromSeconds(30)
        : System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline
            ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(10);

    private void MaybeCheckReachable()
    {
        if (_sessionLocked || _suspended) return;
        if (DateTimeOffset.UtcNow - _lastPresenceCheck < PresenceInterval - TimeSpan.FromSeconds(1)) return;
        _ = CheckReachableAsync();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e) => _ui.BeginInvoke(() =>
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) _sessionLocked = true;
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _sessionLocked = false;
            _ = CheckReachableAsync();
        }
    });

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => _ui.BeginInvoke(() =>
    {
        if (e.Mode == PowerModes.Suspend) _suspended = true;
        else if (e.Mode == PowerModes.Resume)
        {
            _suspended = false;
            _ = CheckReachableAsync();
        }
    });

    public async Task CheckReachableAsync()
    {
        _lastPresenceCheck = DateTimeOffset.UtcNow;
        TrustedDevice? target = Target();
        if (target is null || Node.IsPaused || Interlocked.Exchange(ref _pinging, 1) == 1) return;
        try
        {
            if (TargetReachability != Reachability.Reachable)
            {
                TargetReachability = Reachability.Checking;
                StateChanged?.Invoke();
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            bool ok = await Task.Run(() => Node.PingAsync(target.Pin, cts.Token));
            TargetReachability = ok ? Reachability.Reachable : Reachability.Unreachable;
        }
        catch (Exception)
        {
            TargetReachability = Reachability.Unreachable;
        }
        finally
        {
            Interlocked.Exchange(ref _pinging, 0);
        }
        StateChanged?.Invoke();
    }

    // ───────────────────────── sending ─────────────────────────

    public void SendFromExplorer()
    {
        // Ctrl+Shift+S is Save As in most apps: outside File Explorer, hand the keys back to the app.
        if (!ExplorerSelection.InFront() && !ExplorerSelection.NothingInFront() && ShortcutFor(ShortcutAction.Send) is Shortcut own)
        {
            _hotkeys?.PassThrough((int)ShortcutAction.Send, own);
            return;
        }
        ExplorerResult selection = ExplorerSelection.Get();
        if (selection.Files.Count > 0) SendFiles(selection.Files);
        if (selection.Problem is not null) Capsule().ShowMessage(selection.Files.Count > 0 ? "Some files were skipped" : "Nothing to send", selection.Problem, isError: selection.Files.Count == 0);
    }

    public void SendFiles(IReadOnlyList<string> paths)
    {
        TrustedDevice? target = Target();
        if (target is null)
        {
            Capsule().ShowMessage("No phone paired yet", "Pair your phone first: it only takes a scan.", isError: true);
            ShowPairing();
            return;
        }
        if (Node.IsPaused)
        {
            Capsule().ShowMessage("ClickDrop is paused", $"{ResumeHint()}, then send again.", isError: true);
            return;
        }

        var files = new List<OutgoingFile>();
        var skipped = new List<string>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(path)) files.AddRange(OutgoingFile.FromFolder(path));
                else files.Add(OutgoingFile.FromPath(path));
            }
            catch (Exception)
            {
                skipped.Add(Path.GetFileName(path));
            }
        }
        if (files.Count == 0)
        {
            Capsule().ShowMessage("Nothing to send", skipped.Count > 0
                ? "Those items aren't on this PC or can't be read. Empty folders have nothing to send."
                : "Select one or more files first.", isError: true);
            return;
        }
        try
        {
            Node.StartSend(target.Pin, files);
            if (skipped.Count > 0)
                Log.Info($"Skipped {skipped.Count} item(s) that couldn't be sent");
        }
        catch (ClickDropException e)
        {
            Capsule().ShowMessage("Couldn't send", e.Message, isError: true);
        }
    }

    public void PickAndSend()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Send to your phone", CheckFileExists = true };
        if (dialog.ShowDialog() == true) SendFiles(dialog.FileNames);
    }

    public void Retry(TransferItem item)
    {
        string? id = Node.Retry(item.Id);
        if (id is not null) Remove(item);
    }

    public void Cancel(TransferItem item) => Node.Cancel(item.Id);

    public void Remove(TransferItem item)
    {
        Node.Forget(item.Id);
        _transferIndex.Remove(item.Id);
        TransferItems.Remove(item);
        StateChanged?.Invoke();
    }

    public void ClearFinished()
    {
        foreach (TransferItem item in TransferItems.Where(t => !t.IsActive).ToList()) Remove(item);
    }

    internal void OnTransferChanged(TransferSnapshot s)
    {
        if (!_transferIndex.TryGetValue(s.Id, out TransferItem? item))
        {
            item = new TransferItem(s.Id);
            _transferIndex[s.Id] = item;
            TransferItems.Insert(0, item);
            while (TransferItems.Count > 50)
            {
                TransferItem last = TransferItems[^1];
                if (last.IsActive) break;
                Remove(last);
            }
        }
        item.Update(s);
        if (s.IsFinished && Settings.KeepHistory) History.Add(s);
        if (s.State is TransferState.Transferring or TransferState.Done) MarkReachable();
        // In a game only failures surface; progress and "done" wait in the window and the tray.
        if (!IsGaming || s.State is TransferState.Failed or TransferState.PartlyDone) Capsule().ShowTransfer(item, ActiveCount());
        if (s.IsFinished) StateChanged?.Invoke();
    }

    private void MarkReachable()
    {
        if (TargetReachability == Reachability.Reachable) return;
        TargetReachability = Reachability.Reachable;
        StateChanged?.Invoke();
    }

    public int ActiveCount() => TransferItems.Count(t => t.IsActive);

    // ───────────────────────── receiving ─────────────────────────

    public string SaveFolder => Storage.Current.SaveFolder;

    public void ChangeSaveFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Storage.Current = MakeStorage(folder);
        Settings.SaveFolder = folder;
        SaveSettings();
        StateChanged?.Invoke();
    }

    public void OpenReceivedFolder() => Shell.OpenFolder(SaveFolder);

    public void OpenReviewFolder() => Shell.OpenFolder(Storage.Current.ReviewFolder);

    public Task<bool> ApproveIncomingAsync(IncomingRequest request, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => answer.TrySetResult(false));
        _ui.BeginInvoke(() =>
        {
            _approvals.Enqueue((request, answer));
            ShowNextApproval();
        });
        return answer.Task;
    }

    private void ShowNextApproval()
    {
        while (!_showingApproval && _approvals.Count > 0)
        {
            (IncomingRequest request, TaskCompletionSource<bool> answer) = _approvals.Dequeue();
            if (answer.Task.IsCompleted) continue;
            _showingApproval = true;
            Capsule().ShowApproval(request, accepted =>
            {
                answer.TrySetResult(accepted);
                _showingApproval = false;
                ShowNextApproval();
            }, answer.Task);
        }
    }

    // ───────────────────────── pairing ─────────────────────────

    public void ShowPairing()
    {
        if (Node.IsPaused)
        {
            Capsule().ShowMessage("ClickDrop is paused", $"{ResumeHint()} before pairing.", isError: true);
            return;
        }
        if (_pair is null)
        {
            _pair = new PairWindow(this);
            _pair.Closed += (_, _) =>
            {
                Node.CancelInvite();
                _pair = null;
            };
            _pair.Show();
        }
        _pair.Activate();
    }

    public PairingInvite CreateInvite() => Node.CreateInvite(TimeSpan.FromMinutes(2));

    public Task<PairingDecision?> ConfirmPairingAsync(PairingRequest request, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<PairingDecision?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => answer.TrySetResult(null));
        _ui.BeginInvoke(() =>
        {
            if (_pair is null) answer.TrySetResult(null);
            else _pair.AskToConfirm(request, answer);
        });
        return answer.Task;
    }

    private void OnPaired(TrustedDevice device)
    {
        Log.Info("Paired a new device");
        Settings.PreferredDevice = device.Pin;
        SaveSettings();
        TargetReachability = Reachability.Reachable;
        _pair?.ShowPaired(device);
        RefreshDevices();
    }

    // ───────────────────────── pause, windows, settings ─────────────────────────

    public async Task TogglePauseAsync()
    {
        if (Node.IsPaused)
        {
            try
            {
                await Node.ResumeAsync();
                StartError = null;
                Capsule().ShowMessage("ClickDrop is on", "Connections are allowed again.", isError: false);
            }
            catch (SocketException e)
            {
                Log.Error("Couldn't resume listening", e);
                Capsule().ShowMessage("Couldn't resume", "Another program is using ClickDrop's port.", isError: true);
            }
            _ = CheckReachableAsync();
        }
        else
        {
            await Node.PauseAsync();
            _pair?.Close();
            TargetReachability = Reachability.Unknown;
            Capsule().ShowMessage("ClickDrop paused", $"All connections closed. Nothing can be sent or received until you resume: {ResumeHint().ToLowerInvariant()}.", isError: false);
        }
        _tray?.Refresh();
        StateChanged?.Invoke();
    }

    public void ShowMain()
    {
        if (_main is null)
        {
            _main = new MainWindow(this);
            _main.Closed += (_, _) => _main = null;
            _main.Show();
            if (DateTimeOffset.UtcNow - _lastPresenceCheck > TimeSpan.FromSeconds(30)) _ = CheckReachableAsync();
        }
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _ = CheckReachableAsync();
    }

    public Capsule Capsule() => _capsule ??= new Capsule(this);

    public void Rename(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        if (name.Length > 40) name = name[..40];
        Settings.DeviceName = name;
        Node.Options.DeviceName = name;
        SaveSettings();
    }

    /// <summary>Points the sign-in and Send to entries at this copy (after an update or a move to the installed folder).</summary>
    private void RefreshIntegration()
    {
        try
        {
            if (Settings.StartAtSignIn) Integration.SetStartAtSignIn(true);
            if (Settings.SendToMenu) Integration.SetSendToMenu(true);
        }
        catch (Exception e)
        {
            Log.Error("Couldn't refresh the sign-in and Send to entries", e);
        }
    }

    public void SetStartAtSignIn(bool enabled)
    {
        try
        {
            Integration.SetStartAtSignIn(enabled);
            Settings.StartAtSignIn = enabled;
            SaveSettings();
        }
        catch (Exception e)
        {
            Log.Error("Couldn't change the startup setting", e);
        }
    }

    public void SetSendToMenu(bool enabled)
    {
        try
        {
            Integration.SetSendToMenu(enabled);
            Settings.SendToMenu = enabled;
            SaveSettings();
        }
        catch (Exception e)
        {
            Log.Error("Couldn't change the Send to menu", e);
        }
    }

    // ───────────────────────── copy here, paste there ─────────────────────────

    /// <summary>The latest item shared from a phone. Only this one is ever pasted, and only until it expires.</summary>
    public ClipItem? LatestClip { get; private set; }

    /// <summary>Earlier text and links, newest first, when history is on. Kept in memory only.</summary>
    public ObservableCollection<ClipItem> ClipHistory { get; } = new();

    public event Action? ClipChanged;

    public TimeSpan ClipLifetime => TimeSpan.FromMinutes(Math.Clamp(Settings.ClipMinutes, 1, 60));

    public bool IsExpired(ClipItem c) => DateTimeOffset.UtcNow - c.ReceivedAt > ClipLifetime;

    public void OnClip(ClipItem c)
    {
        LatestClip = c;
        // Only ever text you chose to send from the phone, so it goes straight onto the clipboard like a normal copy.
        bool onClipboard = Settings.PhoneToClipboard && c.Text is not null && ClipboardBridge.Write(c);
        if (Settings.ClipHistory && c.Kind != ClipKind.Image)
        {
            ClipHistory.Insert(0, c);
            while (ClipHistory.Count > 20) ClipHistory.RemoveAt(ClipHistory.Count - 1);
        }
        ClipChanged?.Invoke();
        string paste = onClipboard ? "On your clipboard: press Ctrl+V to paste."
            : ShortcutFor(ShortcutAction.PasteFromPhone) is Shortcut s ? $"Press {s} to paste it." : "Press Copy, then paste as usual.";
        if (IsGaming) return; // still pasteable with the shortcut, and shown on Home
        switch (c.Kind)
        {
            case ClipKind.Link:
                if (onClipboard)
                    Capsule().ShowActions(Mood.Hero, $"Link from {c.FromName}", ClipText.DescribeLink(c.Text!) + "\nOn your clipboard. Open it?", TimeSpan.FromSeconds(25),
                        ("Open", () => OpenLink(c.Text!), true));
                else
                    Capsule().ShowActions(Mood.Hero, $"Link from {c.FromName}", ClipText.DescribeLink(c.Text!) + "\nOpen it?", TimeSpan.FromSeconds(25),
                        ("Copy", () => CopyClip(c), false), ("Open", () => OpenLink(c.Text!), true));
                break;
            default:
                if (onClipboard) Capsule().ShowActions(Mood.Hero, $"Text from {c.FromName}", ClipText.Preview(c.Text!) + "\n" + paste, TimeSpan.FromSeconds(6));
                else Capsule().ShowActions(Mood.Hero, $"Text from {c.FromName}", ClipText.Preview(c.Text!) + "\n" + paste, TimeSpan.FromSeconds(10),
                    ("Copy", () => CopyClip(c), false));
                break;
        }
    }

    public void SetPhoneToClipboard(bool on) { Settings.PhoneToClipboard = on; SaveSettings(); ClipChanged?.Invoke(); }

    public void CopyClip(ClipItem c)
    {
        if (!ClipboardBridge.Write(c)) Capsule().ShowMessage("Couldn't copy", "Another app is using the clipboard. Try again.", isError: true);
    }

    public void OpenLink(string url)
    {
        if (!ClipRules.IsLink(url)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("Couldn't open a link", e); }
    }

    public void PasteFromPhone()
    {
        ClipItem? c = LatestClip;
        if (c is null)
        {
            Capsule().ShowMessage("Nothing to paste yet",
                "On your phone, copy something, then tap the ClickDrop tile or Share → ClickDrop.", isError: true);
            return;
        }
        if (IsExpired(c))
        {
            Capsule().ShowMessage("That item has expired",
                $"{c.FromName} shared it {Format.Ago(c.ReceivedAt)}; copied items last {Format.Minutes(ClipLifetime)}. Share it again from your phone.", isError: true);
            return;
        }
        if (c.Kind != ClipKind.Image && ClipboardBridge.LineCount(c.Text!) > 1 && ClipboardBridge.ForegroundCommandRunner() is string runner)
        {
            int lines = ClipboardBridge.LineCount(c.Text!);
            Capsule().ShowActions(Mood.Review, $"Paste {lines} lines into {runner}?",
                "Each line can run as a command. Check it first: " + ClipText.Preview(c.Text!), TimeSpan.FromSeconds(20),
                ("Cancel", () => { }, false), ("Paste", () => Paste(c), true));
            return;
        }
        Paste(c);
    }

    private void Paste(ClipItem c)
    {
        // Your own clipboard stays yours: put your text back after pasting, so a plain Ctrl+V still pastes what you copied.
        string? yours = ClipboardBridge.ReadPlainText();
        if (!ClipboardBridge.Write(c))
        {
            Capsule().ShowMessage("Couldn't paste", "Another app is using the clipboard. Try again.", isError: true);
            return;
        }
        uint ours = ClipboardBridge.LastWritten;
        Task.Run(ClipboardBridge.PasteIntoForeground).ContinueWith(_ => _ui.BeginInvoke(async () =>
        {
            await Task.Delay(700); // let the app read the clipboard first
            if (yours is not null && ClipboardBridge.Sequence == ours) ClipboardBridge.WriteText(yours);
        }));
    }

    public async Task SendClipboardAsync(bool copySelection = false)
    {
        await SendClipboardCoreAsync(copySelection);
    }

    private async Task SendClipboardCoreAsync(bool copySelection)
    {
        if (copySelection)
        {
            // The shortcut sends what's selected now, not whatever was copied earlier.
            if (ClipboardBridge.ForegroundCommandRunner() is not null)
            {
                // In a terminal Ctrl+C stops the running command, so let the terminal's own Ctrl+Shift+C copy instead.
                uint before = ClipboardBridge.Sequence;
                if (ShortcutFor(ShortcutAction.SendClipboard) is Shortcut own) _hotkeys?.PassThrough((int)ShortcutAction.SendClipboard, own);
                await Task.Run(() => ClipboardBridge.WaitForChange(before, TimeSpan.FromMilliseconds(500)));
            }
            else
            {
                await Task.Run(() => ClipboardBridge.CopySelection(TimeSpan.FromMilliseconds(600)));
            }
        }
        TrustedDevice? target = Target();
        if (target is null)
        {
            Capsule().ShowMessage("No phone paired yet", "Pair your phone first: it only takes a scan.", isError: true);
            ShowPairing();
            return;
        }
        if (Node.IsPaused)
        {
            Capsule().ShowMessage("ClickDrop is paused", $"{ResumeHint()}, then send again.", isError: true);
            return;
        }
        PcClip? clip = ClipboardBridge.Read();
        if (clip is null)
        {
            Capsule().ShowMessage("Nothing to send", "Select some text or a link, then press the shortcut again.", isError: true);
            return;
        }
        if (clip.Sensitive)
        {
            Capsule().ShowMessage("Not sent: marked private",
                "The app you copied from marked this as private (usually a password manager), so ClickDrop didn't send it.", isError: true);
            return;
        }
        if (clip.Text is not string t)
        {
            // Copy and paste is text only. Files and pictures go as files, which are checked and can be held for review.
            string how = ShortcutFor(ShortcutAction.Send) is Shortcut s ? $"select them in File Explorer and press {s}" : "use Send files";
            Capsule().ShowMessage("Text and links only", $"ClickDrop's copy and paste carries text and links. To send files or pictures, {how}.", isError: true);
            return;
        }
        Capsule().ShowActions(Mood.Fly, $"Sending to {target.Name}…", ClipText.Preview(t), null);
        try
        {
            await Node.SendClipAsync(target.Pin, clip.Kind, t, null);
            Capsule().ShowMessage($"Sent to {target.Name}", "It's on your phone's clipboard, ready to paste.", isError: false);
        }
        catch (ClickDropException e)
        {
            Capsule().ShowMessage("Couldn't send", e.Message, isError: true);
        }
        catch (ArgumentException e)
        {
            Capsule().ShowMessage("Couldn't send", e.Message, isError: true);
        }
    }

    public void SetClipHistory(bool on)
    {
        Settings.ClipHistory = on;
        if (!on) ClipHistory.Clear();
        SaveSettings();
        ClipChanged?.Invoke();
    }

    public void SetClipMinutes(int minutes)
    {
        Settings.ClipMinutes = minutes;
        SaveSettings();
        ClipChanged?.Invoke();
    }

    public void ClearClips()
    {
        LatestClip = null;
        ClipHistory.Clear();
        ClipChanged?.Invoke();
    }

    public void SetClipboardAllowed(string pin, bool allowed) => Trust.Update(pin, d => d.Clipboard = allowed);

    // ───────────────────────── shortcuts ─────────────────────────

    private bool _shortcutsSuspended;

    /// <summary>The shortcut chosen for an action, or null when it's turned off.</summary>
    public Shortcut? ShortcutFor(ShortcutAction a)
    {
        if (!Settings.Shortcuts.TryGetValue(ShortcutInfo.SettingName(a), out string? text)) return ShortcutInfo.Default(a);
        return text == "off" ? null : Shortcut.Parse(text) ?? ShortcutInfo.Default(a);
    }

    public string ResumeHint() =>
        ShortcutFor(ShortcutAction.Pause) is Shortcut s ? $"Press {s} to resume" : "Resume from the ClickDrop icon near the clock";

    private Action ActionFor(ShortcutAction a) => a switch
    {
        ShortcutAction.Send => SendFromExplorer,
        ShortcutAction.Pause => () => _ = TogglePauseAsync(),
        ShortcutAction.PasteFromPhone => PasteFromPhone,
        ShortcutAction.SendClipboard => () => _ = SendClipboardAsync(copySelection: true),
        _ => OpenReceivedFolder,
    };

    private void RegisterShortcuts()
    {
        if (_hotkeys is null) return;
        ShortcutClashes.Clear();
        foreach (ShortcutAction a in ShortcutInfo.All)
        {
            if (ShortcutFor(a) is not Shortcut s) { _hotkeys.Unregister((int)a); continue; }
            if (!_hotkeys.Register((int)a, s, ActionFor(a)))
            {
                ShortcutClashes.Add(a);
                Log.Error($"Shortcut {s} is already used by Windows or another app");
            }
        }
        ShortcutsChanged?.Invoke();
    }

    /// <summary>Lets go of every shortcut while a new one is being recorded, so the keys reach the recorder.</summary>
    public void SuspendShortcuts()
    {
        _shortcutsSuspended = true;
        foreach (ShortcutAction a in ShortcutInfo.All) _hotkeys?.Unregister((int)a);
    }

    public void ResumeShortcuts()
    {
        _shortcutsSuspended = false;
        RegisterShortcuts();
    }

    /// <summary>Why a combination can't be used for an action right now, or null if it can.</summary>
    public string? ShortcutProblem(ShortcutAction a, Shortcut s)
    {
        if (s.Problem() is string p) return p;
        foreach (ShortcutAction other in ShortcutInfo.All)
            if (other != a && ShortcutFor(other) == s) return $"ClickDrop already uses {s} for “{ShortcutInfo.Title(other)}”.";
        bool ours = !_shortcutsSuspended && ShortcutFor(a) == s && !ShortcutClashes.Contains(a);
        if (!ours && _hotkeys is not null && !_hotkeys.IsFree(s)) return $"Windows or another app already uses {s}. Try different keys.";
        return null;
    }

    /// <summary>Saves a new shortcut (null turns it off). Returns why it couldn't, or null when done.</summary>
    public string? SetShortcut(ShortcutAction a, Shortcut? s)
    {
        if (s is Shortcut chosen && ShortcutProblem(a, chosen) is string problem) return problem;
        Settings.Shortcuts[ShortcutInfo.SettingName(a)] = s?.ToString() ?? "off";
        if (s == ShortcutInfo.Default(a)) Settings.Shortcuts.Remove(ShortcutInfo.SettingName(a));
        SaveSettings();
        if (!_shortcutsSuspended) RegisterShortcuts();
        else ShortcutsChanged?.Invoke();
        Log.Info($"Shortcut for {ShortcutInfo.SettingName(a)} set to {s?.ToString() ?? "off"}");
        return null;
    }

    /// <summary>The first combination nobody else uses, for "Pick a free one".</summary>
    public Shortcut? FindFreeShortcut(ShortcutAction a) =>
        ShortcutInfo.Candidates(a).Cast<Shortcut?>().FirstOrDefault(c => ShortcutProblem(a, c!.Value) is null);

    public void ChangeShortcut(ShortcutAction a, Window owner)
    {
        var dialog = new ShortcutWindow(this, a) { Owner = owner };
        dialog.ShowDialog();
    }

    public void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception e) { Log.Error("Couldn't save settings", e); }
    }

    /// <summary>Handles arguments from the command line or a second launch ("Send to", "--show").</summary>
    public void HandleArgs(IReadOnlyList<string> args)
    {
        if (args.Contains("--quit"))
        {
            // A newer ClickDrop is taking over.
            Quit();
            return;
        }
        var files = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (files.Count > 0) SendFiles(files);
        else if (args.Contains("--pair")) ShowPairing();
        else if (!args.Contains("--background")) ShowMain();
    }

    public void Quit()
    {
        Dispose();
        Application.Current.Shutdown();
    }
}
