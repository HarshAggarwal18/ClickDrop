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

    /// <summary>True while an Accept/Decline request is showing; other messages wait their turn.</summary>
    public bool IsAsking => _approvalVisible;

    /// <summary>A copied item or link that arrived while a request was showing; shown once it's answered.</summary>
    private Action? _afterAsking;

    private void ShowWaiting()
    {
        Action? next = _afterAsking;
        _afterAsking = null;
        next?.Invoke();
    }
    private bool _shown;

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

        int held = item.HeldCount;
        string what = $"{item.Title} {item.Peer}";
        switch (s.State)
        {
            case TransferState.Done:
                SetLook(held > 0 ? Mood.Review : Mood.Hero, verified: held == 0);
                TitleText.Text = held > 0
                    ? $"Received · {held} held for review"
                    : outgoing ? "Delivered and verified" : "Received and verified";
                DetailText.Text = s.TotalBytes > 0 ? $"{what} · {Format.Bytes(s.TotalBytes)}" : what;
                SetRing(null);
                if (item.CanShow) AddButton("Show in folder", () => { if (item.FirstSavedPath is string p) Shell.ShowInFolder(p); FadeOut(); });
                if (item.CanReview) AddButton("Review", () => { _app.OpenReviewFolder(); FadeOut(); });
                Present(autoHide: TimeSpan.FromSeconds(item.CanReview ? 9 : 5));
                break;
            case TransferState.PartlyDone:
            case TransferState.Failed:
            case TransferState.Declined:
                SetLook(s.State == TransferState.Failed ? Mood.Offline : Mood.Guard, verified: false);
                TitleText.Text = s.State == TransferState.PartlyDone ? "Some files didn't arrive" : outgoing ? $"Couldn't send to {peer}" : $"Couldn't receive from {peer}";
                DetailText.Text = item.Status;
                SetRing(null);
                if (item.CanRetry) AddButton("Try again", () => { _app.Retry(item); });
                Present(autoHide: TimeSpan.FromSeconds(9));
                break;
            case TransferState.Canceled:
                SetLook(Mood.Sleep, verified: false);
                TitleText.Text = "Canceled";
                DetailText.Text = what;
                SetRing(null);
                Present(autoHide: TimeSpan.FromSeconds(3));
                break;
            default:
                SetLook(Mood.Fly, verified: false);
                bool moving = s.State == TransferState.Transferring;
                string percent = moving ? $" · {item.Progress:0}%" : "";
                TitleText.Text = (outgoing ? $"Sending to {peer}" : $"Receiving from {peer}") + percent + more;
                DetailText.Text = moving ? item.Title + "\n" + item.Status : item.Status;
                SetRing(moving ? item.Progress / 100 : -1);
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
        SetLook(isError ? Mood.Offline : Mood.Hero, verified: false);
        TitleText.Text = title;
        DetailText.Text = detail;
        SetRing(null);
        Present(autoHide: TimeSpan.FromSeconds(isError ? 7 : 4));
    }

    public void ShowApproval(IncomingRequest request, Action<bool> decide, Task finished)
    {
        _approvalVisible = true;
        _transferId = null;
        Buttons.Children.Clear();
        SetLook(Mood.Review, verified: false);
        Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x5C, 0xFF, 0xB0, 0x1F));
        string first = request.Files.FirstOrDefault()?.Name ?? "Files";
        int n = request.Files.Count;
        TitleText.Text = $"{Format.FileCount(n)} from {request.From.Name}";
        DetailText.Text = (n == 1 ? first : $"{first} and {n - 1} more") + " · " + Format.Bytes(request.TotalBytes)
            + (request.Burst ? "\nThat's more than usual in a minute, so ClickDrop is asking first." : "");
        SetRing(null);
        bool answered = false;
        void Answer(bool yes)
        {
            if (answered) return;
            answered = true;
            _approvalVisible = false;
            decide(yes);
            if (!yes) FadeOut();
            ShowWaiting();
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
                ShowWaiting();
            }
        }), TaskScheduler.Default);
    }

    /// <summary>A short message with buttons, for copied items and links. Each button closes the capsule after its action.</summary>
    public void ShowActions(Mood mood, string title, string detail, TimeSpan? autoHide, params (string Text, Action Click, bool Primary)[] buttons)
    {
        if (_approvalVisible)
        {
            _afterAsking = () => ShowActions(mood, title, detail, autoHide, buttons);
            return;
        }
        _transferId = null;
        Buttons.Children.Clear();
        SetLook(mood, verified: false);
        TitleText.Text = title;
        DetailText.Text = detail;
        SetRing(null);
        foreach ((string text, Action click, bool primary) in buttons)
            AddButton(text, () => { FadeOut(); click(); }, primary);
        Present(autoHide);
    }

    private void AddButton(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource("PillButton") };
        if (primary)
        {
            b.Background = (Brush)FindResource("AmberBrush");
            b.Foreground = (Brush)FindResource("InkBrush");
            b.FontWeight = FontWeights.SemiBold;
        }
        b.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        Buttons.Children.Add(b);
    }

    private void SetLook(Mood mood, bool verified)
    {
        Zippy.Show(Avatar, mood);
        TitleGlyph.Visibility = verified ? Visibility.Visible : Visibility.Collapsed;
        Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>null hides the ring, a negative value spins (waiting), 0..1 shows progress.</summary>
    private void SetRing(double? fraction)
    {
        Spin.BeginAnimation(RotateTransform.AngleProperty, null);
        Spin.Angle = 0;
        if (fraction is null)
        {
            Ring.Visibility = RingTrack.Visibility = Visibility.Collapsed;
            return;
        }
        Ring.Visibility = RingTrack.Visibility = Visibility.Visible;
        if (fraction < 0)
        {
            Ring.Data = Arc(0.22);
            if (SystemParameters.ClientAreaAnimation)
                Spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            Ring.Data = Arc(Math.Clamp(fraction.Value, 0, 1));
        }
    }

    /// <summary>A clockwise arc from twelve o'clock around the 52 px avatar.</summary>
    private static Geometry Arc(double fraction)
    {
        const double c = 26, r = 24.5;
        if (fraction >= 0.999) return new EllipseGeometry(new Point(c, c), r, r);
        if (fraction <= 0.001) return Geometry.Empty;
        double angle = fraction * 2 * Math.PI;
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        return geometry;
    }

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

    /// <summary>Closes whatever is showing, unless it's an Accept/Decline request.</summary>
    public void Dismiss() => FadeOut();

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
