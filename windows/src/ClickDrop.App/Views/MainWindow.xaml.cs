using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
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
        ThisId.Text = "This PC's ID: " + Format.ShortId(_app.Identity.Pin);
        StartupSwitch.IsChecked = _app.Settings.StartAtSignIn;
        SendToSwitch.IsChecked = _app.Settings.SendToMenu;
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        VersionText.Text = $"ClickDrop {version} · works on your local network only";
        BuildShortcuts();

        _app.StateChanged += Refresh;
        _app.TransferItems.CollectionChanged += (_, _) => RefreshTransfers();
        _app.Devices.CollectionChanged += (_, _) => Refresh();
        Closed += (_, _) => _app.StateChanged -= Refresh;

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
        DeviceCard.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        EmptyCard.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
        NoDevices.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (target is not null)
        {
            DeviceName.Text = target.Name;
            (Brush dot, string text) = _app.TargetReachability switch
            {
                Reachability.Reachable => ((Brush)FindResource("SuccessBrush"), "Reachable · encrypted"),
                Reachability.Unreachable => ((Brush)FindResource("WarningBrush"), "Not reachable · open ClickDrop on the phone, same Wi-Fi"),
                Reachability.Checking => ((Brush)FindResource("MutedDotBrush"), "Looking for it…"),
                _ => ((Brush)FindResource("MutedDotBrush"), _app.IsPaused ? "Paused" : "Last seen " + Format.Ago(target.LastSeen)),
            };
            ReachDot.Fill = dot;
            ReachText.Text = text;

            _updatingPicker = true;
            TargetPicker.Visibility = all.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            TargetPicker.ItemsSource = all;
            TargetPicker.SelectedItem = all.FirstOrDefault(d => d.Pin == target.Pin);
            _updatingPicker = false;
        }

        if (_app.IsPaused)
        {
            ShowBanner("ClickDrop is paused. Nothing can connect until you resume.", "Resume");
            StatusDot.Fill = (Brush)FindResource("WarningBrush");
            StatusText.Text = "Paused";
            PauseButton.Content = "Resume connections";
        }
        else if (_app.StartError is string error)
        {
            ShowBanner(error, null);
            StatusDot.Fill = (Brush)FindResource("DangerBrush");
            StatusText.Text = "Can't receive";
            PauseButton.Content = "Pause all connections";
        }
        else
        {
            Banner.Visibility = Visibility.Collapsed;
            StatusDot.Fill = (Brush)FindResource("SuccessBrush");
            StatusText.Text = "On";
            PauseButton.Content = "Pause all connections";
        }

        FolderText.Text = PathText.Friendly(_app.SaveFolder);
        FolderText.ToolTip = _app.SaveFolder;
        RefreshTransfers();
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
        AddShortcut("Ctrl + Alt + S", "Send files selected in File Explorer", AppController.HotkeySend);
        AddShortcut("Ctrl + Alt + X", "Pause or resume all connections", AppController.HotkeyPause);
        AddShortcut("Ctrl + Alt + R", "Open received files", AppController.HotkeyReceived);
        ShortcutList.Children.Add(new TextBlock
        {
            Text = "Your usual Ctrl + C and Ctrl + V aren't changed. Changing these shortcuts is coming in the next version.",
            Style = (Style)FindResource("Secondary"),
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        });
    }

    private void AddShortcut(string keys, string what, int id)
    {
        bool ok = !_app.HotkeyStatus.TryGetValue(id, out bool registered) || registered;
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var keyChip = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = keys, FontSize = 12, FontWeight = FontWeights.SemiBold },
        };
        keyChip.SetResourceReference(Border.BackgroundProperty, "SoftFillBrush");
        row.Children.Add(keyChip);
        var label = new TextBlock
        {
            Text = ok ? what : what + " — used by another app",
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        if (!ok) label.Foreground = (Brush)FindResource("DangerBrush");
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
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
        if (on) DropBorder.Stroke = (Brush)FindResource("BrandBrush");
        else DropBorder.SetResourceReference(Shape.StrokeProperty, "HairlineBrush");
        DropTitle.Text = on ? "Release to send" : "Drop files here to send";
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
