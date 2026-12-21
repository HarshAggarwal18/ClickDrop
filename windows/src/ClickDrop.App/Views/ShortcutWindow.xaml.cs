using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClickDrop.App.Services;

namespace ClickDrop.App.Views;

/// <summary>Records a new key combination for one action. ClickDrop's own shortcuts are paused while it's open.</summary>
public partial class ShortcutWindow : Window
{
    private readonly AppController _app;
    private readonly ShortcutAction _action;
    private Shortcut? _candidate;
    private bool _candidateOk;

    public ShortcutWindow(AppController app, ShortcutAction action)
    {
        InitializeComponent();
        _app = app;
        _action = action;
        ActionText.Text = $"For “{ShortcutInfo.Title(action)}”. " +
                          (app.ShortcutFor(action) is Shortcut now ? $"Now {now}." : "Now turned off.");
        DefaultButton.Content = $"Use default ({ShortcutInfo.Default(action)})";
        OffButton.Visibility = app.ShortcutFor(action) is null ? Visibility.Collapsed : Visibility.Visible;
        _app.SuspendShortcuts();
        Closed += (_, _) => _app.ResumeShortcuts();
        PreviewKeyDown += OnKeyDown;
        PreviewKeyUp += OnKeyUp;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;
        e.Handled = true;
        if (mods == ModifierKeys.None && key == Key.Escape) { Close(); return; }
        if (mods == ModifierKeys.None && key == Key.Enter) { if (_candidateOk) Save(); return; }
        if (Shortcut.IsModifier(key))
        {
            if (!_candidateOk || _candidate is null) ShowKeys(new Shortcut(mods, Key.None), null);
            return;
        }
        ShowCandidate(new Shortcut(mods, key));
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        // Letting go of the modifiers before a key: start again.
        if (!_candidateOk && _candidate is null && Keyboard.Modifiers == ModifierKeys.None) Reset();
    }

    /// <summary>Shows a combination and whether it can be used (also used by the self-test).</summary>
    public void ShowCandidate(Shortcut s)
    {
        string? problem = _app.ShortcutProblem(_action, s);
        _candidate = s;
        _candidateOk = problem is null;
        ShowKeys(s, problem);
    }

    private void ShowKeys(Shortcut s, string? problem)
    {
        Keys.Children.Clear();
        string[] parts = s.Key == Key.None ? s.Parts()[..^1] : s.Parts();
        foreach (string part in parts)
        {
            Keys.Children.Add(new Border
            {
                Style = (Style)FindResource("Keycap"),
                Margin = new Thickness(4, 0, 4, 0),
                Padding = new Thickness(14, 8, 14, 9),
                CornerRadius = new CornerRadius(10),
                Child = new TextBlock { Text = part, FontSize = 18, FontWeight = FontWeights.SemiBold },
            });
        }
        Placeholder.Visibility = parts.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool complete = s.Key != Key.None;
        SaveButton.IsEnabled = complete && problem is null;
        if (!complete)
        {
            SetStatus(null, "Now add a letter, number or F-key.");
            Recorder.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        }
        else if (problem is null)
        {
            SetStatus(true, $"{s} is free. Press Save to use it.");
            Recorder.SetResourceReference(Border.BorderBrushProperty, "SuccessBrush");
        }
        else
        {
            SetStatus(false, problem);
            Recorder.SetResourceReference(Border.BorderBrushProperty, "DangerBrush");
        }
    }

    private void SetStatus(bool? ok, string text)
    {
        StatusText.Text = text;
        StatusGlyph.Visibility = ok is null ? Visibility.Collapsed : Visibility.Visible;
        StatusGlyph.Text = ok == true ? "\uE73E" : "\uE7BA";
        string brush = ok switch { true => "VerifiedTextBrush", false => "DangerTextBrush", _ => "SubtleTextBrush" };
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, brush);
        StatusGlyph.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private void Reset()
    {
        _candidate = null;
        _candidateOk = false;
        Keys.Children.Clear();
        Placeholder.Visibility = Visibility.Visible;
        SaveButton.IsEnabled = false;
    }

    private void OnPickFree(object sender, RoutedEventArgs e)
    {
        if (_app.FindFreeShortcut(_action) is Shortcut free) ShowCandidate(free);
        else SetStatus(false, "Couldn't find a free combination. Press your own keys instead.");
    }

    private void OnDefault(object sender, RoutedEventArgs e) => ShowCandidate(ShortcutInfo.Default(_action));

    private void OnOff(object sender, RoutedEventArgs e)
    {
        _app.SetShortcut(_action, null);
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnSave(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        if (_candidate is not Shortcut s) return;
        if (_app.SetShortcut(_action, s) is string problem)
        {
            ShowKeys(s, problem);
            return;
        }
        Close();
    }
}
