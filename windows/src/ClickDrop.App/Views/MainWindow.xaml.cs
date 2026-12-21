using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClickDrop.App.Services;
using ClickDrop.Core.Node;
using ClickDrop.Core.Trust;

namespace ClickDrop.App.Views;

public partial class MainWindow : Window
{
    private readonly AppController _app;
    private bool _updatingPicker;
    private readonly System.Windows.Threading.DispatcherTimer _clipTimer;

    public MainWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        TransferList.ItemsSource = _app.TransferItems;
        DeviceList.ItemsSource = _app.Devices;
        NameBox.Text = _app.Settings.DeviceName;
        ThisId.Text = Format.ShortId(_app.Identity.Pin);
        StartupSwitch.IsChecked = _app.Settings.StartAtSignIn;
        SendToSwitch.IsChecked = _app.Settings.SendToMenu;
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        VersionText.Text = $"ClickDrop {version} · works on your local network only";
        BuildShortcuts();
        Zippy.Float(HeroMascot);
        foreach (int m in new[] { 1, 2, 5, 10 }) ClipMinutesPicker.Items.Add(new ComboBoxItem { Content = m == 1 ? "1 minute" : $"{m} minutes", Tag = m });
        ClipMinutesPicker.SelectedItem = ClipMinutesPicker.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == _app.Settings.ClipMinutes)
                                         ?? ClipMinutesPicker.Items[1];
        ClipHistorySwitch.IsChecked = _app.Settings.ClipHistory;
        PhoneToClipboardSwitch.IsChecked = _app.Settings.PhoneToClipboard;
        KeepHistorySwitch.IsChecked = _app.Settings.KeepHistory;
        AutoUpdateSwitch.IsChecked = _app.Settings.AutoUpdate;
        UpdateTitle.Text = $"ClickDrop {version}";
        BuildGaming();
        FilesPage.Attach(_app);
        _app.BrowseChanged += RefreshSharingBanner;
        RefreshSharingBanner();
        RefreshClip();
        _clipTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(15), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => RefreshClip(), Dispatcher);

        _app.StateChanged += Refresh;
        _app.ShortcutsChanged += BuildShortcuts;
        _app.ClipChanged += RefreshClip;
        _app.TransferItems.CollectionChanged += (_, _) => RefreshTransfers();
        _app.Devices.CollectionChanged += (_, _) => Refresh();
        Action historyChanged = () => Dispatcher.BeginInvoke(RefreshHistory);
        _app.History.Changed += historyChanged;
        Closed += (_, _) =>
        {
            _app.History.Changed -= historyChanged;
            _app.StateChanged -= Refresh;
            _app.ShortcutsChanged -= BuildShortcuts;
            _app.ClipChanged -= RefreshClip;
            _clipTimer.Stop();
        };

        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => SetDropHighlight(false);
        Drop += OnDrop;
        Refresh();
    }

    public void SelectTab(int index)
    {
        (index switch { 1 => TabDevices, 2 => TabSettings, 3 => TabHistory, 4 => TabFiles, _ => TabHome }).IsChecked = true;
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (HomePage is null) return;
        HomePage.Visibility = sender == TabHome ? Visibility.Visible : Visibility.Collapsed;
        DevicesPage.Visibility = sender == TabDevices ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == TabSettings ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = sender == TabHistory ? Visibility.Visible : Visibility.Collapsed;
        FilesPage.Visibility = sender == TabFiles ? Visibility.Visible : Visibility.Collapsed;
        if (sender == TabHistory) RefreshHistory();
        if (sender == TabFiles) FilesPage.Shown(); else FilesPage.Hidden();
    }

    // ───────────── File browsing ─────────────

    private void RefreshSharingBanner()
    {
        BrowseSharing s = _app.Sharing;
        if (!s.IsOn) { SharingBanner.Visibility = Visibility.Collapsed; return; }
        string who = s.OpenPin is string pin ? _app.Trust.Find(pin)?.Name ?? "Your phone" : "Your phone";
        string until = s.Until is { } u ? u.ToLocalTime().ToString("t") : "";
        SharingText.Text = $"{who} can browse your shared folders on this PC until {until}. Read-only; every file it opens is listed on the Files page.";
        SharingBanner.Visibility = Visibility.Visible;
    }

    private void OnStopSharing(object sender, RoutedEventArgs e) => _app.Sharing.TurnOff();

    // ───────────── Gaming ─────────────

    private static readonly (string Text, GamingMode Mode)[] GamingChoices =
    {
        ("Off", GamingMode.Off), ("In full-screen games", GamingMode.Automatic), ("Always on", GamingMode.On),
    };

    private static readonly int[] SpeedChoices = { 0, 5, 10, 25, 50 };
    private bool _buildingGaming;

    private void BuildGaming()
    {
        _buildingGaming = true;
        GamingPicker.ItemsSource = GamingChoices.Select(c => c.Text).ToList();
        GamingPicker.SelectedIndex = Math.Max(0, Array.FindIndex(GamingChoices, c => c.Mode == _app.Settings.Gaming));
        SpeedPicker.ItemsSource = SpeedChoices.Select(v => v == 0 ? "No limit" : $"{v} MB/s").ToList();
        SpeedPicker.SelectedIndex = Math.Max(0, Array.IndexOf(SpeedChoices, _app.Settings.GamingSpeedMB));
        _buildingGaming = false;
        RefreshGaming();
    }

    private void RefreshGaming()
    {
        GamingStateText.Text = _app.Settings.Gaming switch
        {
            GamingMode.Off => "Pop-ups show as usual.",
            GamingMode.On => "On now: no progress pop-ups" + (_app.Settings.GamingSpeedMB > 0 ? $", up to {_app.Settings.GamingSpeedMB} MB/s." : "."),
            _ => _app.IsGaming ? "On now: a full-screen game or app is running." : "Turns on by itself while a full-screen game or app runs.",
        };
        SpeedPicker.IsEnabled = _app.Settings.Gaming != GamingMode.Off;
    }

    private void OnGamingPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingGaming || GamingPicker.SelectedIndex < 0 || SpeedPicker.SelectedIndex < 0) return;
        _app.SetGaming(GamingChoices[GamingPicker.SelectedIndex].Mode, SpeedChoices[SpeedPicker.SelectedIndex]);
        RefreshGaming();
    }

    // ───────────── History ─────────────

    private int _historyShown = 100;

    private void RefreshHistory()
    {
        if (HistoryPage.Visibility != Visibility.Visible) return;
        string query = HistorySearch.Text;
        HistoryHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var all = _app.History.Items;
        var matches = all.Where(s => TransferHistory.Matches(s, query)).ToList();
        var rows = matches.Take(_historyShown).Select(s =>
        {
            var item = new TransferItem(s.Id, fromHistory: true);
            item.Update(s);
            return item;
        }).ToList();
        HistoryList.ItemsSource = rows;
        HistoryMore.Visibility = matches.Count > rows.Count ? Visibility.Visible : Visibility.Collapsed;
        ClearHistoryButton.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoHistory.Text = !_app.Settings.KeepHistory ? "History is off. Turn it on in Settings › Privacy and security."
            : all.Count == 0 ? "Nothing yet. Finished transfers show up here."
            : matches.Count == 0 ? "Nothing matches that search." : "";
        NoHistory.Visibility = NoHistory.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHistorySearch(object sender, TextChangedEventArgs e)
    {
        _historyShown = 100;
        RefreshHistory();
    }

    private void OnHistoryMore(object sender, RoutedEventArgs e)
    {
        _historyShown += 200;
        RefreshHistory();
    }

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Clear the list of past transfers? Files you received stay where they are.", "Clear history",
                MessageBoxButton.OKCancel, MessageBoxImage.None) != MessageBoxResult.OK) return;
        _app.History.Clear();
    }

    private void OnAutoUpdateToggled(object sender, RoutedEventArgs e)
    {
        _app.Settings.AutoUpdate = AutoUpdateSwitch.IsChecked == true;
        _app.Settings.Save();
    }

    private Updater.Release? _pendingUpdate;

    /// <summary>First press checks; when a newer version is out, the button becomes "Update to X" and installs it in place.</summary>
    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            if (_pendingUpdate is null)
            {
                UpdateStatus.Text = "Checking…";
                _pendingUpdate = await _app.CheckForUpdateAsync();
                UpdateStatus.Text = _pendingUpdate is null ? "You have the latest version."
                    : $"ClickDrop {_pendingUpdate.Version} is out. It installs over this copy and keeps your pairing.";
                UpdateButton.Content = _pendingUpdate is null ? "Check for updates" : $"Update to {_pendingUpdate.Version}";
            }
            else
            {
                var progress = new Progress<double>(p => UpdateStatus.Text = $"Downloading… {p:P0}");
                await _app.InstallUpdateAsync(_pendingUpdate, progress);
                UpdateStatus.Text = "Checked. ClickDrop restarts on the new version in a moment…";
                return;
            }
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = ex is System.Net.Http.HttpRequestException or System.Threading.Tasks.TaskCanceledException
                ? "Couldn't reach GitHub. Check your internet connection." : ex.Message;
        }
        UpdateButton.IsEnabled = true;
    }

    private void OnKeepHistoryToggled(object sender, RoutedEventArgs e)
    {
        _app.Settings.KeepHistory = KeepHistorySwitch.IsChecked == true;
        _app.Settings.Save();
        if (!_app.Settings.KeepHistory) _app.History.Clear();
    }

    private void Refresh()
    {
        TrustedDevice? target = _app.Target();
        IReadOnlyList<TrustedDevice> all = _app.Trust.All();
        bool paired = target is not null;
        bool paused = _app.IsPaused;
        NoDevices.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        SendButton.Visibility = paired && !paused ? Visibility.Visible : Visibility.Collapsed;
        PairButton.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
        ResumeButton.Visibility = paired && paused ? Visibility.Visible : Visibility.Collapsed;
        ReceivedButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        DropHint.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        DropTitle.Text = paired ? "Drop files here" : "Pair a phone, then drop files here";

        if (target is null)
        {
            SetHero(Mood.Wave, null, "Pair your phone.",
                "Scan one code with ClickDrop on your phone. After that, files just arrive: no prompts, no account, no cloud.");
            SetStatus("MutedDotBrush", "No phone yet", "Pair to start", halo: false);
        }
        else if (paused)
        {
            SetHero(Mood.Sleep, ("\uE769", "BrandTextBrush", "Paused"), "ClickDrop is paused.",
                "Nothing can connect, send or receive. Resume when you want files to move again.");
            SetStatus("WarningBrush", target.Name, "Paused", halo: false);
        }
        else
        {
            string name = target.Name;
            switch (_app.TargetReachability)
            {
                case Reachability.Reachable:
                    SetHero(Mood.Hero, ("\uEA18", "VerifiedTextBrush", "Paired and verified"), $"{name} is ready.",
                        "Files you send land in its ClickDrop inbox, unopened. Photos and videos keep their original quality.");
                    SetStatus("TealBrush", name, "Connected · encrypted", halo: true);
                    break;
                case Reachability.Unreachable:
                    SetHero(Mood.Offline, ("\uE7BA", "BrandTextBrush", "Not on this network right now"), $"Can't reach {name}.",
                        "Open ClickDrop on the phone and check that both are on the same Wi-Fi, cable network or hotspot.");
                    SetStatus("WarningBrush", name, "Not reachable", halo: false);
                    break;
                case Reachability.Checking:
                    SetHero(Mood.Search, ("\uE721", "SubtleTextBrush", "Looking for it on your network…"), $"{name} is paired.",
                        "Files you send land in its ClickDrop inbox, unopened.");
                    SetStatus("MutedDotBrush", name, "Looking for it…", halo: false);
                    break;
                default:
                    SetHero(Mood.Hero, ("\uEA18", "VerifiedTextBrush", "Paired and verified"), $"{name} is ready.",
                        "Files you send land in its ClickDrop inbox, unopened. Photos and videos keep their original quality.");
                    SetStatus("MutedDotBrush", name, "Last seen " + Format.Ago(target.LastSeen), halo: false);
                    break;
            }

            _updatingPicker = true;
            TargetRow.Visibility = all.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            TargetPicker.ItemsSource = all;
            TargetPicker.SelectedItem = all.FirstOrDefault(d => d.Pin == target.Pin);
            _updatingPicker = false;
        }

        if (!paused && _app.StartError is string error)
        {
            ShowBanner(error, null);
            SetStatus("DangerBrush", target?.Name ?? "ClickDrop", "Can't receive right now", halo: false);
        }
        else
        {
            Banner.Visibility = Visibility.Collapsed;
        }
        PauseButton.Content = paused ? "Resume" : "Pause";

        FolderText.Text = PathText.Friendly(_app.SaveFolder);
        FolderText.ToolTip = _app.SaveFolder;
        RefreshTransfers();
    }

    private void SetHero(Mood mood, (string Glyph, string Brush, string Text)? eyebrow, string title, string text)
    {
        Zippy.Show(HeroMascot, mood);
        HeroTitle.Text = title;
        HeroText.Text = text;
        Eyebrow.Visibility = eyebrow is null ? Visibility.Collapsed : Visibility.Visible;
        if (eyebrow is not (string glyph, string brush, string label)) return;
        EyebrowGlyph.Text = glyph;
        EyebrowText.Text = label;
        EyebrowGlyph.SetResourceReference(TextBlock.ForegroundProperty, brush);
        EyebrowText.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private void SetStatus(string brush, string name, string text, bool halo)
    {
        StatusDot.SetResourceReference(Shape.FillProperty, brush);
        StatusHalo.SetResourceReference(Shape.FillProperty, brush);
        StatusHalo.Visibility = halo ? Visibility.Visible : Visibility.Hidden;
        StatusName.Text = name;
        StatusText.Text = _app.IsGaming ? text + " · gaming mode" : text;
        RefreshGaming();
    }

    private void RefreshTransfers()
    {
        bool any = _app.TransferItems.Count > 0;
        NoTransfers.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = _app.TransferItems.Any(t => !t.IsActive) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowBanner(string text, string? button)
    {
        Banner.Visibility = Visibility.Visible;
        BannerText.Text = text;
        BannerButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        if (button is not null) BannerButton.Content = button;
    }

    // ───────────────────────── clipboard ─────────────────────────

    /// <summary>The latest item from the phone, its age, and (with history on) earlier text and links.</summary>
    private void RefreshClip()
    {
        ClipButtons.Children.Clear();
        ClipHistoryList.Children.Clear();
        string? paste = _app.ShortcutFor(ShortcutAction.PasteFromPhone)?.ToString();
        string? send = _app.ShortcutFor(ShortcutAction.SendClipboard)?.ToString();
        SendClipButton.ToolTip = send is null ? null : $"Shortcut: {send}";
        ClipItem? c = _app.LatestClip;
        if (c is null)
        {
            ClipGlyph.Text = "\uE77F";
            ClipTitle.Text = "Nothing shared from your phone yet";
            ClipDetail.Text = "On the phone, select text and tap Send to PC in the menu, or copy it and tap Send copied in the ClickDrop notification." +
                              (paste is null ? "" : $" Then press {paste} here to paste it.");
            return;
        }
        bool expired = _app.IsExpired(c);
        ClipGlyph.Text = c.Kind switch { ClipKind.Link => "\uE71B", ClipKind.Image => "\uEB9F", _ => "\uE8C8" };
        ClipTitle.Text = c.Kind switch
        {
            ClipKind.Link => ClipText.DescribeLink(c.Text!),
            ClipKind.Image => $"Image · {Format.Bytes(c.Image!.Length)}",
            _ => ClipText.Preview(c.Text!, 120),
        };
        ClipDetail.Text = $"From {c.FromName} · {Format.Ago(c.ReceivedAt)} · " +
                          (expired ? "expired, share it again to paste" : paste is null ? "ready to paste" : $"press {paste} to paste");
        ClipDetail.SetResourceReference(TextBlock.ForegroundProperty, expired ? "SubtleTextBrush" : "VerifiedTextBrush");
        ClipButtons.Children.Add(RowButton("Copy", () => _app.CopyClip(c)));
        if (c.Kind == ClipKind.Link) ClipButtons.Children.Add(RowButton("Open", () => _app.OpenLink(c.Text!)));
        ClipButtons.Children.Add(RowButton("Clear", _app.ClearClips));

        foreach (ClipItem old in _app.ClipHistory.Where(h => !ReferenceEquals(h, c)).Take(5))
        {
            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = (old.Kind == ClipKind.Link ? ClipText.DescribeLink(old.Text!) : ClipText.Preview(old.Text!, 80)) + "  ·  " + Format.Ago(old.ReceivedAt),
                Style = (Style)FindResource("Secondary"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            Button copy = RowButton("Copy", () => _app.CopyClip(old));
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            ClipHistoryList.Children.Add(row);
        }
    }

    private Button RowButton(string text, Action click)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("RowButton"), Margin = new Thickness(6, 0, 0, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private void OnSendClipboard(object sender, RoutedEventArgs e) => _ = _app.SendClipboardAsync();

    private void OnClipMinutesPicked(object sender, SelectionChangedEventArgs e)
    {
        if (ClipMinutesPicker.SelectedItem is ComboBoxItem { Tag: int m } && m != _app.Settings.ClipMinutes) _app.SetClipMinutes(m);
    }

    private void OnClipHistoryToggled(object sender, RoutedEventArgs e) => _app.SetClipHistory(ClipHistorySwitch.IsChecked == true);
    private void OnPhoneToClipboardToggled(object sender, RoutedEventArgs e) => _app.SetPhoneToClipboard(PhoneToClipboardSwitch.IsChecked == true);

    private void BuildShortcuts()
    {
        ShortcutList.Children.Clear();
        foreach (ShortcutAction a in ShortcutInfo.All) AddShortcut(a);
        Keycaps(DropKeys, _app.ShortcutFor(ShortcutAction.Send));
        bool sendOn = _app.ShortcutFor(ShortcutAction.Send) is not null;
        DropHintText.Text = sendOn ? "Or select files in File Explorer and press" : "Or right-click files → Send to → ClickDrop";
    }

    private void Keycaps(Panel panel, Shortcut? s)
    {
        panel.Children.Clear();
        if (s is not Shortcut shortcut) return;
        foreach (string key in shortcut.Parts())
        {
            panel.Children.Add(new Border
            {
                Style = (Style)FindResource("Keycap"),
                Child = new TextBlock { Text = key, Style = (Style)FindResource("KeycapText") },
            });
        }
    }

    private void AddShortcut(ShortcutAction a)
    {
        Shortcut? current = _app.ShortcutFor(a);
        bool clash = _app.ShortcutClashes.Contains(a);
        if (ShortcutList.Children.Count > 0) ShortcutList.Children.Add(new Border { Style = (Style)FindResource("Divider") });
        var row = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = ShortcutInfo.Title(a), Style = (Style)FindResource("RowTitle"), TextWrapping = TextWrapping.Wrap });
        if (clash)
        {
            var warn = new TextBlock
            {
                Text = "Another app already uses these keys. Choose Change to pick others.",
                Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
            };
            warn.SetResourceReference(TextBlock.ForegroundProperty, "DangerTextBrush");
            text.Children.Add(warn);
        }
        row.Children.Add(text);

        var caps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = clash ? 0.45 : 1 };
        if (current is null) caps.Children.Add(new TextBlock { Text = "Off", Style = (Style)FindResource("Secondary"), VerticalAlignment = VerticalAlignment.Center });
        else Keycaps(caps, current);
        Grid.SetColumn(caps, 1);
        row.Children.Add(caps);

        var change = new Button { Content = "Change", Style = (Style)FindResource("RowButton"), Margin = new Thickness(10, 0, 0, 0) };
        AutomationProperties.SetName(change, "Change shortcut for " + ShortcutInfo.Title(a));
        change.Click += (_, _) => _app.ChangeShortcut(a, this);
        Grid.SetColumn(change, 2);
        row.Children.Add(change);
        ShortcutList.Children.Add(row);
    }

    // ───────────────────────── home ─────────────────────────

    private void OnSendFiles(object sender, RoutedEventArgs e) => _app.PickAndSend();

    private void OnOpenReceived(object sender, RoutedEventArgs e) => _app.OpenReceivedFolder();

    private void OnOpenReview(object sender, RoutedEventArgs e) => _app.OpenReviewFolder();

    private void OnPair(object sender, RoutedEventArgs e) => _app.ShowPairing();

    private void OnClear(object sender, RoutedEventArgs e) => _app.ClearFinished();

    private void OnBannerButton(object sender, RoutedEventArgs e) => _ = _app.TogglePauseAsync();

    private void OnTargetPicked(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingPicker && TargetPicker.SelectedItem is TrustedDevice d) _app.SetTarget(d.Pin);
    }

    private static TransferItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as TransferItem;

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is TransferItem t) _app.Cancel(t);
    }

    private void OnRetry(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is TransferItem t) _app.Retry(t);
    }

    private void OnShow(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.FirstSavedPath is string path) Shell.ShowInFolder(path);
    }

    private void OnReview(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.FirstHeldPath is string path) Shell.ShowInFolder(path);
        else _app.OpenReviewFolder();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        SetDropHighlight(files);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            TabHome.IsChecked = true;
            _app.SendFiles(paths);
        }
    }

    private void SetDropHighlight(bool on)
    {
        DropBorder.SetResourceReference(Shape.StrokeProperty, on ? "AmberBrush" : "StrokeBrush");
        DropBorder.SetResourceReference(Shape.FillProperty, on ? "DropHighlightBrush" : "DropZoneBrush");
        DropBorder.StrokeThickness = on ? 2 : 1.5;
        string? name = _app.Target()?.Name;
        DropTitle.Text = on && name is not null ? $"Release to send to {name}" : name is null ? "Pair a phone, then drop files here" : "Drop files here";
    }

    // ───────────────────────── devices ─────────────────────────

    private async void OnCheckConnection(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceItem item || _app.Trust.Find(item.Pin) is not TrustedDevice device) return;
        CheckPanel.Visibility = Visibility.Visible;
        CheckTitle.Text = $"Checking the connection to {device.Name}…";
        CheckSteps.Children.Clear();
        CheckSummary.Text = "";
        ClickDrop.Core.Net.ConnectionReport report = await _app.CheckConnectionAsync(device);
        CheckTitle.Text = report.Reachable ? $"{device.Name} is reachable" : $"Can't reach {device.Name}";
        foreach (var step in report.Steps)
        {
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = new TextBlock
            {
                Text = step.Result switch { ClickDrop.Core.Net.CheckResult.Ok => "\uE73E", ClickDrop.Core.Net.CheckResult.Warning => "\uE7BA", _ => "\uE711" },
                FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, Margin = new Thickness(0, 2, 12, 0),
            };
            mark.SetResourceReference(TextBlock.ForegroundProperty, step.Result switch
            {
                ClickDrop.Core.Net.CheckResult.Ok => "VerifiedTextBrush", ClickDrop.Core.Net.CheckResult.Warning => "BrandTextBrush", _ => "DangerTextBrush",
            });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = step.Title, FontWeight = FontWeights.Medium });
            var detail = new TextBlock { Text = step.Detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            detail.SetResourceReference(StyleProperty, "Caption");
            text.Children.Add(detail);
            Grid.SetColumn(text, 1);
            row.Children.Add(mark);
            row.Children.Add(text);
            CheckSteps.Children.Add(row);
        }
        CheckSummary.Text = report.Summary;
    }

    private void OnCloseCheck(object sender, RoutedEventArgs e) => CheckPanel.Visibility = Visibility.Collapsed;

    private void OnForget(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceItem d) return;
        MessageBoxResult answer = MessageBox.Show(this,
            $"Remove {d.Name}?\n\nIt won't be able to connect, send or receive until you pair again. Transfers in progress with it stop.",
            "Remove device", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK) _app.ForgetDevice(d.Pin);
    }

    // ───────────────────────── settings ─────────────────────────

    private void OnNameChanged(object sender, RoutedEventArgs e)
    {
        _app.Rename(NameBox.Text);
        NameBox.Text = _app.Settings.DeviceName;
    }

    private void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Keyboard.ClearFocus();
    }

    private void OnChangeFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Save files from your phone to", InitialDirectory = _app.SaveFolder };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _app.ChangeSaveFolder(dialog.FolderName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "That folder can't be used: " + ex.Message, "ClickDrop", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e) => _app.SetStartAtSignIn(StartupSwitch.IsChecked == true);

    private void OnSendToToggled(object sender, RoutedEventArgs e) => _app.SetSendToMenu(SendToSwitch.IsChecked == true);

    private void OnPause(object sender, RoutedEventArgs e) => _ = _app.TogglePauseAsync();

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.Local);
        Shell.ShowInFolder(File.Exists(Log.FilePath) ? Log.FilePath : AppPaths.Local);
    }
}
