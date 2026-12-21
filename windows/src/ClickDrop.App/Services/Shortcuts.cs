using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace ClickDrop.App.Services;

public enum ShortcutAction
{
    Send = 1,
    Pause = 2,
    Received = 3,
    PasteFromPhone = 4,
    SendClipboard = 5,
}

/// <summary>A system-wide key combination, such as Ctrl+Shift+S. Stored in settings as that text.</summary>
public readonly record struct Shortcut(ModifierKeys Modifiers, Key Key)
{
    private static readonly (ModifierKeys Mod, string Name)[] Order =
    {
        (ModifierKeys.Control, "Ctrl"), (ModifierKeys.Windows, "Win"), (ModifierKeys.Alt, "Alt"), (ModifierKeys.Shift, "Shift"),
    };

    public string[] Parts()
    {
        ModifierKeys mods = Modifiers;
        return Order.Where(o => mods.HasFlag(o.Mod)).Select(o => o.Name).Append(KeyName(Key)).ToArray();
    }

    public override string ToString() => string.Join("+", Parts());

    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        ModifierKeys mods = ModifierKeys.None;
        Key? key = null;
        foreach (string raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            (ModifierKeys Mod, string Name) m = Order.FirstOrDefault(o => o.Name.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (m.Name is not null) { mods |= m.Mod; continue; }
            if (key is not null) return null;
            key = ParseKey(raw);
            if (key is null) return null;
        }
        return key is Key k ? new Shortcut(mods, k) : null;
    }

    /// <summary>Why this combination can't be used, or null if it can.</summary>
    public string? Problem()
    {
        if (IsModifier(Key) || Key == Key.None) return "Now add a letter, number or F-key.";
        if (Key is Key.Escape or Key.Tab or Key.Enter or Key.Back or Key.Space or Key.Delete or Key.CapsLock or Key.NumLock or Key.Scroll)
            return $"{KeyName(Key)} can't be part of a shortcut. Try a letter, number or F-key.";
        if (KeyName(Key).Length == 0) return "That key can't be used. Try a letter, number or F-key.";
        ModifierKeys mods = Modifiers;
        int count = Order.Count(o => mods.HasFlag(o.Mod));
        if (!Modifiers.HasFlag(ModifierKeys.Windows) && count < 2)
            return "Use at least two of Ctrl, Alt and Shift (or the Windows key), so your normal typing and app shortcuts keep working.";
        return null;
    }

    public uint NativeModifiers =>
        (Modifiers.HasFlag(ModifierKeys.Alt) ? 0x1u : 0) | (Modifiers.HasFlag(ModifierKeys.Control) ? 0x2u : 0) |
        (Modifiers.HasFlag(ModifierKeys.Shift) ? 0x4u : 0) | (Modifiers.HasFlag(ModifierKeys.Windows) ? 0x8u : 0);

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public static bool IsModifier(Key k) =>
        k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    public static string KeyName(Key k) => k switch
    {
        >= Key.A and <= Key.Z => k.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (int)(k - Key.NumPad0),
        >= Key.F1 and <= Key.F24 => k.ToString(),
        Key.Home => "Home", Key.End => "End", Key.PageUp => "Page Up", Key.PageDown => "Page Down", Key.Insert => "Insert",
        Key.Left => "Left", Key.Right => "Right", Key.Up => "Up", Key.Down => "Down",
        Key.OemComma => ",", Key.OemPeriod => ".", Key.OemMinus => "-", Key.OemPlus => "=", Key.OemQuestion => "/",
        Key.OemSemicolon => ";", Key.OemQuotes => "'", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\", Key.OemTilde => "`",
        Key.Escape => "Esc", Key.Tab => "Tab", Key.Enter => "Enter", Key.Back => "Backspace", Key.Space => "Space", Key.Delete => "Delete",
        _ => "",
    };

    private static Key? ParseKey(string name)
    {
        foreach (Key k in Enum.GetValues<Key>())
            if (!IsModifier(k) && KeyName(k).Length > 0 && KeyName(k).Equals(name, StringComparison.OrdinalIgnoreCase)) return k;
        return null;
    }
}

public static class ShortcutInfo
{
    public static readonly ShortcutAction[] All =
    {
        ShortcutAction.Send, ShortcutAction.SendClipboard, ShortcutAction.PasteFromPhone, ShortcutAction.Pause, ShortcutAction.Received,
    };

    public static string SettingName(ShortcutAction a) => a switch
    {
        ShortcutAction.Send => "send",
        ShortcutAction.Pause => "pause",
        ShortcutAction.PasteFromPhone => "paste",
        ShortcutAction.SendClipboard => "clipboard",
        _ => "received",
    };

    public static string Title(ShortcutAction a) => a switch
    {
        ShortcutAction.Send => "Send files selected in File Explorer",
        ShortcutAction.Pause => "Pause or resume all connections",
        ShortcutAction.PasteFromPhone => "Paste what you shared from your phone",
        ShortcutAction.SendClipboard => "Copy what's selected and send it to your phone",
        _ => "Open received files",
    };

    public static Shortcut Default(ShortcutAction a) => new(ModifierKeys.Control | ModifierKeys.Shift, a switch
    {
        ShortcutAction.Send => Key.S,
        ShortcutAction.Pause => Key.X,
        ShortcutAction.PasteFromPhone => Key.V,
        ShortcutAction.SendClipboard => Key.C,
        _ => Key.R,
    });

    /// <summary>Combinations "Pick a free one" tries, best first: the same letter with other modifiers, then other letters.</summary>
    public static IEnumerable<Shortcut> Candidates(ShortcutAction a)
    {
        Key letter = Default(a).Key;
        var sets = new[]
        {
            ModifierKeys.Control | ModifierKeys.Shift,
            ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift,
            ModifierKeys.Windows | ModifierKeys.Alt,
            ModifierKeys.Windows | ModifierKeys.Shift,
            ModifierKeys.Control | ModifierKeys.Alt,
        };
        foreach (ModifierKeys m in sets) yield return new Shortcut(m, letter);
        Key[] others = a switch
        {
            ShortcutAction.Send => new[] { Key.D, Key.E, Key.Q, Key.F9 },
            ShortcutAction.Pause => new[] { Key.P, Key.F10, Key.Q },
            ShortcutAction.PasteFromPhone => new[] { Key.B, Key.F7, Key.G },
            ShortcutAction.SendClipboard => new[] { Key.K, Key.F8, Key.H },
            _ => new[] { Key.O, Key.F11, Key.J },
        };
        foreach (Key k in others)
        {
            yield return new Shortcut(ModifierKeys.Control | ModifierKeys.Shift, k);
            yield return new Shortcut(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, k);
        }
    }
}
