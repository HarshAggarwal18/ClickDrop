using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using ClickDrop.Core.Node;

namespace ClickDrop.App.Services;

/// <summary>What's on the PC clipboard right now, read only when you press the send shortcut.</summary>
public sealed record PcClip(ClipKind Kind, string? Text, byte[]? Png, IReadOnlyList<string>? Files, bool Sensitive);

/// <summary>
/// The Windows clipboard and pasting into the app in front. With "Send what I copy" on, ClickDrop reads
/// the clipboard each time you copy (see <see cref="ClipboardWatcher"/>); otherwise only when you press the send shortcut.
/// </summary>
public static class ClipboardBridge
{
    /// <summary>Windows' clipboard change counter: it goes up by one each time anything is copied.</summary>
    public static uint Sequence => GetClipboardSequenceNumber();

    /// <summary>The counter right after ClickDrop last wrote the clipboard, so that write isn't sent straight back.</summary>
    public static uint LastWritten { get; private set; }

    /// <summary>Empties the clipboard only if it still holds what ClickDrop put there (nothing copied since).</summary>
    public static void ClearIf(uint sequence)
    {
        if (sequence == 0 || Sequence != sequence) return;
        Retry(() => { Clipboard.Clear(); return true; });
    }

    /// <summary>Presses Ctrl+C in the app in front (once the shortcut's keys are let go) and waits for the copy to land.</summary>
    public static bool CopySelection(TimeSpan wait)
    {
        uint before = Sequence;
        WaitForKeysUp();
        keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        keybd_event(VkC, 0, 0, UIntPtr.Zero);
        keybd_event(VkC, 0, KeyUp, UIntPtr.Zero);
        keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);
        return WaitForChange(before, wait);
    }

    public static bool WaitForChange(uint before, TimeSpan wait)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < wait)
        {
            if (Sequence != before) { Thread.Sleep(30); return true; } // let the app finish writing every format
            Thread.Sleep(15);
        }
        return false;
    }

    private static void WaitForKeysUp()
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 1500 && (Down(VkMenu) || Down(VkShift) || Down(VkLWin) || Down(VkRWin) || Down(VkControl)))
            Thread.Sleep(15);
    }

    // Formats password managers and other apps set to say "don't record this".
    private const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string HistoryFormat = "CanIncludeInClipboardHistory";
    private const string CloudFormat = "CanUploadToCloudClipboard";
    private const string ViewerIgnoreFormat = "Clipboard Viewer Ignore";

    public static PcClip? Read()
    {
        return Retry(() =>
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is null) return null;
            bool sensitive = IsMarkedPrivate(data);
            if (Clipboard.ContainsFileDropList())
            {
                StringCollection files = Clipboard.GetFileDropList();
                return new PcClip(ClipKind.Text, null, null, files.Cast<string>().ToList(), sensitive);
            }
            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (text.Length == 0) return null;
                return new PcClip(ClipRules.KindOfText(text), text, null, null, sensitive);
            }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource image)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return new PcClip(ClipKind.Image, null, ms.ToArray(), null, sensitive);
            }
            return null;
        });
    }

    public static bool IsMarkedPrivate(IDataObject data)
    {
        try
        {
            string[] formats = data.GetFormats(false);
            if (formats.Contains(ExcludeFormat) || formats.Contains(ViewerIgnoreFormat)) return true;
            foreach (string f in new[] { HistoryFormat, CloudFormat })
            {
                if (!formats.Contains(f)) continue;
                if (data.GetData(f) is MemoryStream ms && ms.Length >= 4)
                {
                    byte[] b = ms.ToArray();
                    if (BitConverter.ToInt32(b, 0) == 0) return true;
                }
            }
        }
        catch (Exception) { }
        return false;
    }

    /// <summary>Puts an item on the PC clipboard.</summary>
    public static bool Write(ClipItem item)
    {
        return Retry(() =>
        {
            if (item.Kind == ClipKind.Image && item.Image is byte[] bytes)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                Clipboard.SetImage(image);
            }
            else
            {
                Clipboard.SetText(item.Text ?? "", TextDataFormat.UnicodeText);
            }
            LastWritten = Sequence;
            return true;
        });
    }

    /// <summary>Presses Ctrl+V in the app in front, once the shortcut's own keys are let go.</summary>
    public static void PasteIntoForeground()
    {
        WaitForKeysUp();
        keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        keybd_event(VkV, 0, 0, UIntPtr.Zero);
        keybd_event(VkV, 0, KeyUp, UIntPtr.Zero);
        keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);
    }

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell", "pwsh", "powershell_ise", "cmd", "WindowsTerminal", "wt", "OpenConsole", "conhost", "wsl", "bash", "mintty",
        "putty", "alacritty", "wezterm-gui", "Hyper", "ubuntu", "kali", "debian", "Tabby", "ConEmu64", "ConEmu", "Cmder",
    };

    /// <summary>A friendly name if the app in front runs commands (a terminal or the Run box); otherwise null.</summary>
    public static string? ForegroundCommandRunner()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            using Process p = Process.GetProcessById((int)pid);
            string name = p.ProcessName;
            if (Terminals.Contains(name))
                return name.StartsWith("power", StringComparison.OrdinalIgnoreCase) || name == "pwsh" ? "PowerShell"
                    : name.Equals("cmd", StringComparison.OrdinalIgnoreCase) ? "Command Prompt" : "the terminal";
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            var title = new StringBuilder(64);
            GetWindowText(hwnd, title, title.Capacity);
            if (cls.ToString() == "#32770" && name.Equals("explorer", StringComparison.OrdinalIgnoreCase) && title.ToString() == "Run")
                return "the Run box";
        }
        catch (Exception) { }
        return null;
    }

    public static int LineCount(string text) => text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Length;

    private static T? Retry<T>(Func<T?> action)
    {
        for (int i = 0; ; i++)
        {
            try { return action(); }
            catch (COMException) when (i < 5) { Thread.Sleep(40); }
            catch (COMException e)
            {
                Log.Error("Clipboard busy", e);
                return default;
            }
            catch (ExternalException e) when (i >= 5)
            {
                Log.Error("Clipboard busy", e);
                return default;
            }
            catch (ExternalException) { Thread.Sleep(40); }
        }
    }

    private const byte VkControl = 0x11, VkMenu = 0x12, VkShift = 0x10, VkLWin = 0x5B, VkRWin = 0x5C, VkV = 0x56, VkC = 0x43;
    private const uint KeyUp = 0x2;

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
}

/// <summary>Tells ClickDrop each time anything is copied on this PC (AddClipboardFormatListener). It reads nothing itself.</summary>
public sealed class ClipboardWatcher : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private readonly System.Windows.Interop.HwndSource _source;

    public ClipboardWatcher(Action changed)
    {
        var parameters = new System.Windows.Interop.HwndSourceParameters("ClickDropClipboard") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 };
        _source = new System.Windows.Interop.HwndSource(parameters);
        _source.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WmClipboardUpdate)
            {
                try { changed(); } catch (Exception e) { Log.Error("Clipboard change handler failed", e); }
            }
            return IntPtr.Zero;
        });
        if (!AddClipboardFormatListener(_source.Handle)) Log.Error("Couldn't watch the clipboard");
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
