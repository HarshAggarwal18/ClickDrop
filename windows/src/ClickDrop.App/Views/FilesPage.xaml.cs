using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClickDrop.App.Services;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Trust;

namespace ClickDrop.App.Views;

/// <summary>Browse the phone's shared folders, and let the phone browse this PC (password + Windows Hello).</summary>
public partial class FilesPage : UserControl
{
    public sealed record Entry(string Name, string Path, bool IsDir, string Glyph, Brush Tint, Brush Ink, string Detail)
    {
        public string Action => "Download";
        public Visibility ActionVisibility => IsDir ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ChevronVisibility => IsDir ? Visibility.Visible : Visibility.Collapsed;
        public Cursor Cursor => IsDir ? Cursors.Hand : Cursors.Arrow;
    }

    public sealed record LogRow(string Time, string Text);

    private static readonly int[] MinuteChoices = { 5, 15, 30, 60 };
    private AppController _app = null!;
    private string _path = "";
    private string? _phonePin;
    private bool _loading;
    private readonly System.Windows.Threading.DispatcherTimer _tick;

    public FilesPage()
    {
        InitializeComponent();
        _tick = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(20), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => RefreshSharing(), Dispatcher);
    }

    public void Attach(AppController app)
    {
        _app = app;
        ScopePicker.Items.Add(new ComboBoxItem { Content = "Only folders you choose", Tag = "chosen" });
        ScopePicker.Items.Add(new ComboBoxItem { Content = "Your folders and other drives", Tag = "user" });
        ScopePicker.SelectedIndex = app.Settings.BrowseScope == "user" ? 1 : 0;
        foreach (int m in MinuteChoices) MinutesPicker.Items.Add(new ComboBoxItem { Content = m == 60 ? "1 hour" : $"{m} minutes", Tag = m });
        MinutesPicker.SelectedItem = MinutesPicker.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == app.Settings.BrowseMinutes)
                                     ?? MinutesPicker.Items[1];
        app.BrowseChanged += RefreshSharing;
        RefreshSharing();
    }

    /// <summary>Called when the page is shown.</summary>
    public void Shown()
    {
        RefreshSharing();
        _tick.Start();
        TrustedDevice? phone = _app.Target();
        if (phone?.Pin != _phonePin) { _phonePin = phone?.Pin; _path = ""; }
        _ = LoadAsync();
    }

    public void Hidden() => _tick.Stop();

    // ───────────── browsing the phone ─────────────

    private async System.Threading.Tasks.Task LoadAsync()
    {
        TrustedDevice? phone = _phonePin is null ? null : _app.Trust.Find(_phonePin);
        PhoneLabel.Text = phone is null ? "Your phone" : phone.Name;
        UpButton.IsEnabled = _path.Length > 0;
        Crumbs.Text = (phone?.Name ?? "Phone") + string.Concat(_path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => "  ›  " + p));
        if (phone is null)
        {
            ShowPhoneMessage("No phone paired yet", "Pair your phone on the Devices page first.", false);
            return;
        }
        if (_loading) return;
        _loading = true;
        PhoneConnect.IsEnabled = false;
        try
        {
            BrowseListing listing = await _app.ListPhoneAsync(phone.Pin, _path);
            var rows = listing.Entries.Select(e => MakeEntry(e, _path.Length == 0 ? e.Name : _path + "/" + e.Name)).ToList();
            EntryList.ItemsSource = rows;
            MoreNote.Visibility = listing.More ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0)
                ShowPhoneMessage(_path.Length == 0 ? "Nothing shared yet" : "This folder is empty",
                    _path.Length == 0 ? "On your phone, open ClickDrop → Settings → Let this PC browse, and add a folder." : "", false, keepList: true);
            else PhoneMessage.Visibility = Visibility.Collapsed;
        }
        catch (ClickDropException e)
        {
            EntryList.ItemsSource = null;
            MoreNote.Visibility = Visibility.Collapsed;
            if (e.Code == Reasons.BrowseOff)
                ShowPhoneMessage("Browsing is off on your phone",
                    $"On {phone.Name}, open ClickDrop → Settings → Let this PC browse, and turn it on. It asks for your phone's PIN or fingerprint, and switches itself off when the phone locks.", true);
            else if (e.Code == Reasons.NotFound && _path.Length > 0)
            {
                _path = "";
                _loading = false;
                await LoadAsync();
                return;
            }
            else ShowPhoneMessage("Couldn't reach your phone", e.Message, true);
        }
        finally
        {
            _loading = false;
            PhoneConnect.IsEnabled = true;
        }
    }

    private void ShowPhoneMessage(string title, string text, bool retry, bool keepList = false)
    {
        if (!keepList) EntryList.ItemsSource = null;
        PhoneMessage.Visibility = Visibility.Visible;
        PhoneMessageTitle.Text = title;
        PhoneMessageText.Text = text;
        PhoneMessageText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PhoneConnect.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        PhoneConnect.Content = "Try again";
    }

    private Entry MakeEntry(BrowseEntry e, string path)
    {
        string kind = e.Dir ? "folder" : FileTypes.CategoryOf(e.Name) switch
        {
            FileCategory.Image => "Photo",
            FileCategory.Video => "Video",
            FileCategory.Document => "Doc",
            _ => "Neutral",
        };
        string glyph = e.Dir ? "\uE8B7" : kind switch { "Photo" => "\uEB9F", "Video" => "\uE714", "Doc" => "\uE8A5", _ => "\uE7C3" };
        string tintKey = e.Dir ? "SoftFillBrush" : kind + "TintBrush";
        string inkKey = e.Dir ? "BrandTextBrush" : kind + "InkBrush";
        string when = e.Modified > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(e.Modified).ToLocalTime().ToString("d MMM yyyy") : "";
        string detail = e.Dir ? (_path.Length == 0 ? "Shared folder" : "Folder")
            : string.Join(" · ", new[] { e.Size >= 0 ? Format.Bytes(e.Size) : "", when }.Where(s => s.Length > 0));
        return new Entry(e.Name, path, e.Dir, glyph, (Brush)FindResource(tintKey), (Brush)FindResource(inkKey), detail);
    }

    private void OnEntryClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Entry { IsDir: true } entry)
        {
            _path = entry.Path;
            _ = LoadAsync();
        }
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        int cut = _path.LastIndexOf('/');
        _path = cut < 0 ? "" : _path[..cut];
        _ = LoadAsync();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private async void OnDownload(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Entry entry || _phonePin is null) return;
        var button = (Button)sender;
        button.IsEnabled = false;
        button.Content = "Asking…";
        try
        {
            await _app.DownloadFromPhoneAsync(_phonePin, entry.Path);
            button.Content = "Coming";
        }
        catch (ClickDropException ex)
        {
            button.Content = "Download";
            button.IsEnabled = true;
            _app.Capsule().ShowMessage("Couldn't download", ex.Message, isError: true);
        }
    }

    // ───────────── letting the phone browse this PC ─────────────

    private void RefreshSharing()
    {
        if (_app is null) return;
        BrowseSharing s = _app.Sharing;
        TrustedDevice? phone = _app.Target();
        IReadOnlyList<SharedRoot> roots = s.Roots();
        if (s.IsOn)
        {
            string who = s.OpenPin is string pin ? _app.Trust.Find(pin)?.Name ?? "Your phone" : "Your phone";
            int left = s.Until is { } u ? Math.Max(1, (int)Math.Ceiling((u - DateTimeOffset.UtcNow).TotalMinutes)) : 0;
            ShareTitle.Text = $"On for {who}";
            ShareDetail.Text = $"Switches off in {left} min, or when this PC locks.";
            ShareDot.Fill = (Brush)FindResource("SuccessBrush");
            ShareButton.Content = "Turn off";
            ShareButton.Style = (Style)FindResource("SecondaryButton");
            ShareButton.IsEnabled = true;
        }
        else
        {
            ShareTitle.Text = "Off";
            ShareDetail.Text = phone is null ? "Pair a phone first."
                : roots.Count == 0 ? "Add a folder below (or choose “Your folders and other drives”), then turn it on."
                : $"Turn on to let {phone.Name} look through {roots.Count} shared {(roots.Count == 1 ? "place" : "places")}.";
            ShareDot.Fill = (Brush)FindResource("MutedDotBrush");
            ShareButton.Content = "Turn on…";
            ShareButton.Style = (Style)FindResource("PrimaryButton");
            ShareButton.IsEnabled = phone is not null && roots.Count > 0;
        }
        ScopeDetail.Text = _app.Settings.BrowseScope == "user"
            ? "Desktop, Documents, Downloads, Pictures, Videos, Music, other drives (not the Windows drive), plus the folders below."
            : "Only the folders below.";
        FolderList.ItemsSource = _app.Settings.BrowseFolders.ToList();
        NoFolders.Visibility = _app.Settings.BrowseFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool set = _app.BrowsePassword.IsSet;
        PasswordDetail.Text = set ? "Set. Stored only as a scrambled one-way fingerprint, encrypted for your Windows account."
            : "Not set yet. You'll choose one the first time you turn browsing on.";
        PasswordButton.Content = set ? "Change…" : "Set…";

        var log = s.Log.Reverse().Take(40).Select(l => new LogRow(l.When.ToString("t"), l.Action switch
        {
            "on" => $"Turned on for {l.Device} ({l.Path})",
            "off" => "Turned off",
            "list" => $"{l.Device} opened {l.Path}",
            "get" => $"{l.Device} copied {l.Path}",
            _ => l.Path,
        })).ToList();
        LogList.ItemsSource = log;
        NoLog.Visibility = log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearLogButton.Visibility = log.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnShareButton(object sender, RoutedEventArgs e)
    {
        if (_app.Sharing.IsOn)
        {
            _app.Sharing.TurnOff();
            return;
        }
        TrustedDevice? phone = _app.Target();
        Window owner = Window.GetWindow(this)!;
        if (phone is null) return;
        if (!_app.BrowsePassword.IsSet && !PasswordWindow.SetNew(owner, _app.BrowsePassword)) return;
        var (ok, forgot) = PasswordWindow.Check(owner, _app.BrowsePassword, phone.Name);
        if (forgot)
        {
            await ForgetPasswordAsync(owner);
            return;
        }
        if (!ok) return;
        bool hello = await WindowsHello.IsAvailableAsync();
        if (await _app.VerifyPersonAsync(owner, $"Let {phone.Name} browse this PC") is string stop)
        {
            _app.Capsule().ShowMessage("Browsing stayed off", stop, isError: true);
            return;
        }
        _app.Sharing.TurnOn(phone.Pin, phone.Name);
        if (!hello)
            _app.Capsule().ShowMessage("Browsing is on",
                "Windows Hello isn't set up on this PC, so only your password protected this. Set up a Windows Hello PIN in Windows Settings → Accounts for a second check.", isError: false);
    }

    private async System.Threading.Tasks.Task ForgetPasswordAsync(Window owner)
    {
        if (await _app.VerifyPersonAsync(owner, "Reset the ClickDrop browsing password") is string stop)
        {
            _app.Capsule().ShowMessage("Password kept", stop, isError: true);
            return;
        }
        _app.Sharing.TurnOff();
        _app.BrowsePassword.Forget();
        PasswordWindow.SetNew(owner, _app.BrowsePassword);
        RefreshSharing();
    }

    private async void OnPasswordButton(object sender, RoutedEventArgs e)
    {
        Window owner = Window.GetWindow(this)!;
        if (_app.BrowsePassword.IsSet)
        {
            var (ok, forgot) = PasswordWindow.Check(owner, _app.BrowsePassword, "Your phone");
            if (forgot) { await ForgetPasswordAsync(owner); return; }
            if (!ok) return;
        }
        PasswordWindow.SetNew(owner, _app.BrowsePassword);
        RefreshSharing();
    }

    private void OnScopePicked(object sender, SelectionChangedEventArgs e)
    {
        if (_app is null || ScopePicker.SelectedItem is not ComboBoxItem { Tag: string scope } || scope == _app.Settings.BrowseScope) return;
        _app.SetBrowseScope(scope);
    }

    private void OnMinutesPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_app is null || MinutesPicker.SelectedItem is not ComboBoxItem { Tag: int m }) return;
        _app.SetBrowseMinutes(m);
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder your phone can browse" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        string folder = dialog.FolderName;
        string system = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        bool risky = string.Equals(folder.TrimEnd('\\') + "\\", system, StringComparison.OrdinalIgnoreCase)
                     || folder.StartsWith(windows, StringComparison.OrdinalIgnoreCase)
                     || folder.Contains("\\AppData", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(folder.TrimEnd('\\'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase);
        if (risky)
        {
            _app.Capsule().ShowMessage("Choose a smaller folder",
                "The Windows drive, your whole user folder, Windows and app data can't be shared. Pick a folder such as Documents or a project folder.", isError: true);
            return;
        }
        _app.AddBrowseFolder(folder);
    }

    private void OnRemoveFolder(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string folder) _app.RemoveBrowseFolder(folder);
    }

    private void OnClearLog(object sender, RoutedEventArgs e) => _app.Sharing.ClearLog();
}
