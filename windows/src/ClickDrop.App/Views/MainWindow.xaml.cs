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
using ClickDrop.Core.Trust;

namespace ClickDrop.App.Views;

public partial class MainWindow : Window
{
    private readonly AppController _app;
    private bool _updatingPicker;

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

        _app.StateChanged += Refresh;
        _app.ShortcutsChanged += BuildShortcuts;
        _app.TransferItems.CollectionChanged += (_, _) => RefreshTransfers();
        _app.Devices.CollectionChanged += (_, _) => Refresh();
        Closed += (_, _) =>
        {
            _app.StateChanged -= Refresh;
            _app.ShortcutsChanged -= BuildShortcuts;
        };

        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => SetDropHighlight(false);
        Drop += OnDrop;
        Refresh();
    }

    public void SelectTab(int index)
    {
        (index switch { 1 => TabDevices, 2 => TabSettings, _ => TabHome }).IsChecked = true;
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (HomePage is null) return;
        HomePage.Visibility = sender == TabHome ? Visibility.Visible : Visibility.Collapsed;
        DevicesPage.Visibility = sender == TabDevices ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == TabSettings ? Visibility.Visible : Visibility.Collapsed;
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
        StatusText.Text = text;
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
