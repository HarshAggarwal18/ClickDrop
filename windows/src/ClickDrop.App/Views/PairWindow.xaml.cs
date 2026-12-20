using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClickDrop.App.Services;
using ClickDrop.Core.Node;
using ClickDrop.Core.Security;
using ClickDrop.Core.Trust;
using QRCoder;

namespace ClickDrop.App.Views;

public partial class PairWindow : Window
{
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(2);

    private readonly AppController _app;
    private readonly DispatcherTimer _timer;
    private DateTimeOffset _expires;
    private TaskCompletionSource<PairingDecision?>? _pending;
    private bool _paired;
    private bool _retryOnButton;

    public PairWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick(), Dispatcher);
        Closed += (_, _) =>
        {
            _timer.Stop();
            _pending?.TrySetResult(null);
        };
        NewCode();
    }

    private void NewCode()
    {
        try
        {
            ShowInvite(_app.CreateInvite());
        }
        catch (Exception e)
        {
            Log.Error("Couldn't create a pairing code", e);
            ShowFailed("unreachable");
        }
    }

    private void ShowInvite(PairingInvite invite)
    {
        _expires = DateTimeOffset.UtcNow + InviteLifetime;
        QrImage.Source = RenderQr(invite.ToUri());
        ScanDetails.Text = $"{invite.Name} · ID {Format.ShortId(invite.Pin)}\n{string.Join(", ", invite.Hosts)} · port {invite.Port}";
        if (invite.Hosts.Count == 0)
            ScanDetails.Text = "This PC isn't connected to a local network. Connect to Wi-Fi or your phone's hotspot.";
        Show(ScanStep);
        Tick();
        _timer.Start();
    }

    private void Tick()
    {
        TimeSpan left = _expires - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            // A fresh one-time code replaces the expired one.
            NewCode();
            return;
        }
        Countdown.Text = $"New code in {(int)left.TotalMinutes}:{left.Seconds:00}";
    }

    private static ImageSource RenderQr(string text)
    {
        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8, new byte[] { 0x14, 0x14, 0x18, 0xFF }, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void Show(FrameworkElement step)
    {
        ScanStep.Visibility = step == ScanStep ? Visibility.Visible : Visibility.Collapsed;
        ConfirmStep.Visibility = step == ConfirmStep ? Visibility.Visible : Visibility.Collapsed;
        ResultStep.Visibility = step == ResultStep ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────────────────── called by the controller ─────────────────────────

    public void AskToConfirm(PairingRequest request, TaskCompletionSource<PairingDecision?> answer)
    {
        _timer.Stop();
        _pending?.TrySetResult(null);
        _pending = answer;
        ConfirmIntro.Text = $"“{request.PeerName}” wants to pair. Check that your phone shows the same six digits.";
        CodeText.Text = request.Code.Length == 6 ? request.Code[..3] + " " + request.Code[3..] : request.Code;
        AutoReceive.IsChecked = true;
        Show(ConfirmStep);
        Activate();
    }

    public void ShowPaired(TrustedDevice device)
    {
        _paired = true;
        _timer.Stop();
        ShowResult("\uE73E", true, $"Paired with {device.Name}",
            "Select files in File Explorer and press Ctrl + Alt + S, or drop them on ClickDrop. On the phone, use Share → ClickDrop.",
            busy: false, button: "Done");
    }

    public void ShowFailed(string reason)
    {
        if (_paired) return;
        _timer.Stop();
        _pending?.TrySetResult(null);
        _pending = null;
        _retryOnButton = true;
        ShowResult("\uE711", false, "Pairing didn't finish", Messages.Describe(reason) + " Nothing was shared, and nothing was saved.",
            busy: false, button: "Show a new code");
    }

    // ───────────────────────── buttons ─────────────────────────

    private void OnMatch(object sender, RoutedEventArgs e)
    {
        _pending?.TrySetResult(new PairingDecision(AutoReceive.IsChecked == true));
        _pending = null;
        ShowResult("\uE72E", true, "Confirm on your phone", "Tap “Codes match” on your phone to finish.", busy: true, button: null);
    }

    private void OnNoMatch(object sender, RoutedEventArgs e)
    {
        _pending?.TrySetResult(null);
        _pending = null;
        _retryOnButton = true;
        ShowResult("\uE711", false, "Not paired", "You said the codes didn't match, so the connection was refused and nothing was saved.",
            busy: false, button: "Show a new code");
    }

    private void OnResultButton(object sender, RoutedEventArgs e)
    {
        if (_retryOnButton && !_paired)
        {
            _retryOnButton = false;
            NewCode();
        }
        else
        {
            Close();
        }
    }

    private void ShowResult(string glyph, bool good, string title, string text, bool busy, string? button)
    {
        ResultGlyph.Text = glyph;
        if (good) ResultBadge.Background = (Brush)FindResource("BrandGradient");
        else ResultBadge.Background = (Brush)FindResource("DangerBrush");
        ResultTitle.Text = title;
        ResultText.Text = text;
        ResultProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ResultButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        if (button is not null) ResultButton.Content = button;
        Show(ResultStep);
    }
}
