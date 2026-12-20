using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ClickDrop.App.Services;
using ClickDrop.Core.Node;
using ClickDrop.Core.Transfer;

namespace ClickDrop.App.Views;

/// <summary>
/// The small dark pill above the taskbar: progress, results and approvals. It never takes focus from the app
/// you're working in.
/// </summary>
public partial class Capsule : Window
{
    private const int GwlExStyle = -20, WsExNoActivate = 0x08000000, WsExToolWindow = 0x80;

    private readonly AppController _app;
    private readonly DispatcherTimer _hideTimer;
    private string? _transferId;
    private bool _approvalVisible;
    private bool _shown;
    private double _fraction;

    public Capsule(AppController app)
    {
        _app = app;
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _hideTimer.Tick += (_, _) => FadeOut();
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExNoActivate | WsExToolWindow);
        };
        BarTrack.SizeChanged += (_, _) => LayoutBar();
        SizeChanged += (_, _) => Place();
    }

    // ───────────────────────── content ─────────────────────────

    public void ShowTransfer(TransferItem item, int activeCount)
    {
        if (_approvalVisible) return;
        TransferSnapshot? s = item.Snapshot;
        if (s is null) return;
        // While several transfers run, follow the newest active one and don't let a finished one take over.
        if (_transferId is not null && _transferId != item.Id && s.IsFinished && _app.ActiveCount() > 0) return;
        _transferId = item.Id;

        bool outgoing = s.Direction == TransferDirection.Outgoing;
        string peer = s.PeerName;
        Buttons.Children.Clear();
        string more = activeCount > 1 ? $" · +{activeCount - 1} more" : "";

        switch (s.State)
        {
            case TransferState.Done:
                SetBadge(outgoing ? "\uE73E" : "\uE896", good: true);
                TitleText.Text = outgoing ? $"Sent to {peer}" : $"Received from {peer}";
                DetailText.Text = item.Title + " · " + item.Status;
                SetBar(null);
                if (item.CanShow) AddButton("Show", () => { if (item.FirstSavedPath is string p) Shell.ShowInFolder(p); FadeOut(); });
                if (item.CanReview) AddButton("Review", () => { _app.OpenReviewFolder(); FadeOut(); });
                Present(autoHide: TimeSpan.FromSeconds(item.CanReview ? 9 : 5));
                break;
            case TransferState.PartlyDone:
            case TransferState.Failed:
            case TransferState.Declined:
                SetBadge("\uE783", good: false);
                TitleText.Text = s.State == TransferState.PartlyDone ? "Some files didn't arrive" : outgoing ? $"Couldn't send to {peer}" : $"Couldn't receive from {peer}";
                DetailText.Text = item.Status;
                SetBar(null);
                if (item.CanRetry) AddButton("Try again", () => { _app.Retry(item); });
                Present(autoHide: TimeSpan.FromSeconds(9));
                break;
            case TransferState.Canceled:
                SetBadge("\uE711", good: false);
                TitleText.Text = "Canceled";
                DetailText.Text = item.Title;
                SetBar(null);
                Present(autoHide: TimeSpan.FromSeconds(3));
                break;
            default:
                SetBadge(outgoing ? "\uE898" : "\uE896", good: true);
                TitleText.Text = (outgoing ? $"Sending to {peer}" : $"Receiving from {peer}") + more;
                DetailText.Text = s.State == TransferState.Transferring ? item.Title + " · " + item.Status : item.Status;
                SetBar(s.State == TransferState.Transferring ? item.Progress / 100 : -1);
                AddButton("Cancel", () => _app.Cancel(item));
                Present(autoHide: null);
                break;
        }
    }

    public void ShowMessage(string title, string detail, bool isError)
    {
        if (_approvalVisible) return;
        _transferId = null;
        Buttons.Children.Clear();
        SetBadge(isError ? "\uE783" : "\uE946", good: !isError);
        TitleText.Text = title;
        DetailText.Text = detail;
        SetBar(null);
        Present(autoHide: TimeSpan.FromSeconds(isError ? 7 : 4));
    }

    public void ShowApproval(IncomingRequest request, Action<bool> decide, Task finished)
    {
        _approvalVisible = true;
        _transferId = null;
        Buttons.Children.Clear();
        SetBadge("\uE896", good: true);
        string first = request.Files.FirstOrDefault()?.Name ?? "Files";
        int n = request.Files.Count;
        TitleText.Text = $"{request.From.Name} wants to send {Format.FileCount(n)}";
        DetailText.Text = (n == 1 ? first : $"{first} and {n - 1} more") + " · " + Format.Bytes(request.TotalBytes)
            + (request.Burst ? "\nUnusually many transfers in the last minute, so ClickDrop is asking first." : "");
        SetBar(null);
        bool answered = false;
        void Answer(bool yes)
        {
            if (answered) return;
            answered = true;
            _approvalVisible = false;
            decide(yes);
            if (!yes) FadeOut();
        }
        AddButton("Decline", () => Answer(false));
        AddButton("Accept", () => Answer(true), primary: true);
        Present(autoHide: null);
        // The other device gave up or the request timed out.
        finished.ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (!answered)
            {
                answered = true;
                _approvalVisible = false;
                decide(false);
                FadeOut();
            }
        }), TaskScheduler.Default);
    }

    private void AddButton(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("PillButton") };
        if (primary) b.Background = (Brush)FindResource("BrandGradient");
        b.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        Buttons.Children.Add(b);
    }

    private void SetBadge(string glyph, bool good)
    {
        BadgeGlyph.Text = glyph;
        Badge.Background = good ? (Brush)FindResource("BrandGradient") : (Brush)FindResource("DangerBrush");
    }

    /// <summary>null hides the bar, a negative value pulses (waiting), 0..1 shows progress.</summary>
    private void SetBar(double? fraction)
    {
        BarFill.BeginAnimation(OpacityProperty, null);
        if (fraction is null)
        {
            BarTrack.Visibility = Visibility.Collapsed;
            return;
        }
        BarTrack.Visibility = Visibility.Visible;
        if (fraction < 0)
        {
            _fraction = 1;
            BarFill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 0.9, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
            });
        }
        else
        {
            _fraction = Math.Clamp(fraction.Value, 0, 1);
            BarFill.Opacity = 1;
        }
        LayoutBar();
    }

    private void LayoutBar() => BarFill.Width = Math.Max(0, BarTrack.ActualWidth * _fraction);

    // ───────────────────────── showing and hiding ─────────────────────────

    private void Present(TimeSpan? autoHide)
    {
        _hideTimer.Stop();
        if (!_shown)
        {
            _shown = true;
            Opacity = 0;
            Show();
            Place();
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        if (autoHide is TimeSpan t)
        {
            _hideTimer.Interval = t;
            _hideTimer.Start();
        }
    }

    private void FadeOut()
    {
        _hideTimer.Stop();
        if (!_shown || _approvalVisible) return;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) =>
        {
            if (Opacity > 0.01 && _shown) return;
            _shown = false;
            _transferId = null;
            Hide();
        };
        BeginAnimation(OpacityProperty, fade);
        _shown = false;
    }

    private void Place()
    {
        Rect area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 6;
    }

    private void OnBodyClick(object sender, MouseButtonEventArgs e)
    {
        if (_approvalVisible) return;
        _app.ShowMain();
        FadeOut();
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
