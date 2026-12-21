using System;
using System.Threading.Tasks;
using System.Windows;
using ClickDrop.App.Services;

namespace ClickDrop.App.Views;

/// <summary>Sets the browsing password, or checks it before browsing is switched on. The text never leaves this window.</summary>
public partial class PasswordWindow : Window
{
    private readonly BrowsePassword _password;
    private readonly bool _setting;

    /// <summary>True when the user chose "Forgot password" (the caller then asks Windows Hello and resets).</summary>
    public bool Forgot { get; private set; }

    private PasswordWindow(Window owner, BrowsePassword password, bool setting, string title, string detail, string ok)
    {
        _password = password;
        _setting = setting;
        InitializeComponent();
        Owner = owner;
        TitleText.Text = title;
        DetailText.Text = detail;
        OkButton.Content = ok;
        RepeatPanel.Visibility = setting ? Visibility.Visible : Visibility.Collapsed;
        ForgotButton.Visibility = setting ? Visibility.Collapsed : Visibility.Visible;
        FirstLabel.Text = setting ? "New password" : "Password";
        if (!setting) ShowLockout();
        Loaded += (_, _) => First.Focus();
    }

    /// <summary>Asks for a new password twice and saves its hash. True when saved.</summary>
    public static bool SetNew(Window owner, BrowsePassword password) =>
        new PasswordWindow(owner, password, true, "Choose a browsing password",
            $"You'll type it each time you let your phone browse this PC. Use at least {BrowsePassword.MinLength} characters, and not your Windows password. ClickDrop keeps only a scrambled, one-way fingerprint of it.",
            "Save").ShowDialog() == true;

    /// <summary>Checks the password. Returns true when right; <see cref="Forgot"/> is set if the user asked to reset.</summary>
    public static (bool Ok, bool Forgot) Check(Window owner, BrowsePassword password, string deviceName)
    {
        var w = new PasswordWindow(owner, password, false, "Let your phone browse this PC",
            $"{deviceName} will be able to see and copy files in your shared folders until it switches off. It can't change, delete or open anything here.",
            "Continue");
        bool ok = w.ShowDialog() == true;
        return (ok, w.Forgot);
    }

    private void ShowLockout()
    {
        if (_password.LockedUntil is { } until)
        {
            StatusText.Text = $"Too many wrong tries. Try again after {until.ToLocalTime():t}.";
            First.IsEnabled = false;
        }
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (_setting)
        {
            string? weak = First.Password.Length == 0 ? null : BrowsePassword.Weakness(First.Password);
            bool match = First.Password == Repeat.Password;
            StatusText.Text = weak ?? (Repeat.Password.Length > 0 && !match ? "The two don't match yet." : "");
            OkButton.IsEnabled = weak is null && First.Password.Length > 0 && match;
        }
        else
        {
            OkButton.IsEnabled = First.Password.Length > 0 && First.IsEnabled;
        }
    }

    private async void OnOk(object sender, RoutedEventArgs e)
    {
        OkButton.IsEnabled = false;
        string text = First.Password;
        if (_setting)
        {
            try { await Task.Run(() => _password.Set(text)); }
            catch (Exception ex) { StatusText.Text = ex.Message; OkButton.IsEnabled = true; return; }
            DialogResult = true;
            return;
        }
        StatusText.Text = "Checking…";
        PasswordCheck result = await Task.Run(() => _password.Check(text));
        switch (result)
        {
            case PasswordCheck.Ok:
                DialogResult = true;
                return;
            case PasswordCheck.LockedOut:
                First.Clear();
                ShowLockout();
                return;
            default:
                First.Clear();
                int left = _password.TriesLeft;
                StatusText.Text = $"That's not it. {left} {(left == 1 ? "try" : "tries")} left before a 15-minute wait.";
                First.Focus();
                return;
        }
    }

    private void OnForgot(object sender, RoutedEventArgs e)
    {
        Forgot = true;
        DialogResult = false;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
