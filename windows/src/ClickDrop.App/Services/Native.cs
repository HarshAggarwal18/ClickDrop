using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace ClickDrop.App.Services;

/// <summary>System-wide shortcuts (RegisterHotKey). Normal Ctrl+C / Ctrl+V are never touched.</summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _actions = new();

    public HotkeyManager()
    {
        var parameters = new HwndSourceParameters("ClickDropHotkeys") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a shortcut. Returns false if Windows or another app already uses it.</summary>
    public bool Register(int id, Shortcut shortcut, Action action)
    {
        Unregister(id);
        bool ok = RegisterHotKey(_source.Handle, id, shortcut.NativeModifiers | ModNoRepeat, shortcut.VirtualKey);
        if (ok) _actions[id] = action;
        return ok;
    }

    /// <summary>
    /// Gives a shortcut's keys back to the app in front, as if ClickDrop weren't listening, so
    /// Ctrl+Shift+S still means Save As outside File Explorer.
    /// </summary>
    public void PassThrough(int id, Shortcut shortcut)
    {
        if (!_actions.TryGetValue(id, out Action? action)) return;
        UnregisterHotKey(_source.Handle, id);
        try
        {
            var mods = new List<byte>();
            if (shortcut.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) mods.Add(0x11);
            if (shortcut.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) mods.Add(0x10);
            if (shortcut.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) mods.Add(0x12);
            if (shortcut.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Windows)) mods.Add(0x5B);
            // Press only the modifiers that were already let go, and release only those.
            List<byte> pressed = mods.Where(m => (GetAsyncKeyState(m) & 0x8000) == 0).ToList();
            foreach (byte m in pressed) keybd_event(m, 0, 0, UIntPtr.Zero);
            byte vk = (byte)shortcut.VirtualKey;
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KeyUp, UIntPtr.Zero);
            foreach (byte m in pressed) keybd_event(m, 0, KeyUp, UIntPtr.Zero);
        }
        finally
        {
            // Take the shortcut back once the synthetic keys have been delivered.
            _source.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (_actions.ContainsKey(id)) RegisterHotKey(_source.Handle, id, shortcut.NativeModifiers | ModNoRepeat, shortcut.VirtualKey);
            });
        }
    }

    public void Unregister(int id)
    {
        if (_actions.Remove(id)) UnregisterHotKey(_source.Handle, id);
    }

    /// <summary>True if nobody holds this combination right now (tries it, then lets it go).</summary>
    public bool IsFree(Shortcut shortcut)
    {
        const int probe = 0xBFF0;
        if (!RegisterHotKey(_source.Handle, probe, shortcut.NativeModifiers | ModNoRepeat, shortcut.VirtualKey)) return false;
        UnregisterHotKey(_source.Handle, probe);
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out Action? action))
        {
            handled = true;
            try { action(); } catch (Exception e) { Log.Error("Shortcut action failed", e); }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (int id in _actions.Keys.ToList()) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const uint KeyUp = 0x2;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}

public sealed record ExplorerResult(IReadOnlyList<string> Files, string? Problem);

/// <summary>Reads the files selected in the File Explorer window that has focus.</summary>
public static class ExplorerSelection
{
    private static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private const uint FileAttributeOffline = 0x1000, FileAttributeRecallOnOpen = 0x40000, FileAttributeRecallOnDataAccess = 0x400000;

    /// <summary>True when a File Explorer window is in front.</summary>
    public static bool InFront() => ClassName(GetForegroundWindow()) is "CabinetWClass" or "ExploreWClass";

    /// <summary>True when nothing that could use a key press is in front (the desktop or the taskbar).</summary>
    public static bool NothingInFront() => ClassName(GetForegroundWindow()) is "" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    public static ExplorerResult Get()
    {
        IntPtr foreground = GetForegroundWindow();
        string cls = ClassName(foreground);
        if (cls is not ("CabinetWClass" or "ExploreWClass"))
            return new ExplorerResult(Array.Empty<string>(), "Select files in File Explorer first, then press the send shortcut again.");

        IntPtr activeTab = FindWindowEx(foreground, IntPtr.Zero, "ShellTabWindowClass", null);
        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return new ExplorerResult(Array.Empty<string>(), "File Explorer isn't available.");

        dynamic shell = Activator.CreateInstance(shellType)!;
        var candidates = new List<dynamic>();
        try
        {
            dynamic windows = shell.Windows();
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? w = windows.Item(i);
                if (w is null) continue;
                long hwnd;
                try { hwnd = (long)w.HWND; } catch { continue; }
                if (new IntPtr(hwnd) == foreground) candidates.Add(w);
            }

            dynamic? chosen = null;
            if (candidates.Count == 1) chosen = candidates[0];
            else if (candidates.Count > 1 && activeTab != IntPtr.Zero)
            {
                // Windows 11 tabs: every tab shares the window handle; match the visible tab.
                foreach (dynamic c in candidates)
                {
                    if (TabWindow(c) == activeTab) { chosen = c; break; }
                }
            }
            chosen ??= candidates.FirstOrDefault();
            if (chosen is null) return new ExplorerResult(Array.Empty<string>(), "Select files in File Explorer first, then press the send shortcut again.");

            var files = new List<string>();
            bool folders = false;
            var cloudOnly = new List<string>();
            dynamic items = chosen.Document.SelectedItems();
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                string path = items.Item(i).Path;
                if (Directory.Exists(path)) { folders = true; continue; }
                if (!File.Exists(path)) continue;
                uint attributes = (uint)File.GetAttributes(path);
                if ((attributes & (FileAttributeOffline | FileAttributeRecallOnOpen | FileAttributeRecallOnDataAccess)) != 0)
                {
                    cloudOnly.Add(Path.GetFileName(path));
                    continue;
                }
                files.Add(path);
            }
            string? problem = null;
            if (cloudOnly.Count > 0)
                problem = $"{cloudOnly.Count} file(s) are only in OneDrive, not on this PC. Right-click → Always keep on this device, then send again.";
            else if (files.Count == 0 && folders)
                problem = "Folders can't be sent yet. Select the files inside.";
            else if (files.Count == 0)
                problem = "Select one or more files first.";
            return new ExplorerResult(files, problem);
        }
        catch (Exception e)
        {
            Log.Error("Reading the Explorer selection failed", e);
            return new ExplorerResult(Array.Empty<string>(), "Couldn't read the selection from File Explorer.");
        }
        finally
        {
            foreach (dynamic c in candidates) { try { Marshal.FinalReleaseComObject(c); } catch { } }
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static IntPtr TabWindow(object browserWindow)
    {
        try
        {
            if (browserWindow is not IServiceProvider sp) return IntPtr.Zero;
            Guid sid = SidTopLevelBrowser, iid = IidShellBrowser;
            if (sp.QueryService(ref sid, ref iid, out IntPtr ptr) != 0 || ptr == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var window = (IOleWindow)Marshal.GetObjectForIUnknown(ptr);
                window.GetWindow(out IntPtr hwnd);
                return hwnd;
            }
            finally
            {
                Marshal.Release(ptr);
            }
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowTitle);
}

/// <summary>One ClickDrop per user. A second launch (e.g. from "Send to") passes its arguments to the first and exits.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName = "ClickDrop-" + Environment.UserName;
    private CancellationTokenSource? _cts;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, @"Local\ClickDrop.SingleInstance." + Environment.UserName, out bool created);
        IsFirst = created;
    }

    public bool IsFirst { get; }

    public bool Forward(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            using var writer = new StreamWriter(client, Encoding.UTF8);
            writer.Write(string.Join("\n", args.Length == 0 ? new[] { "--show" } : args));
            writer.Flush();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Listen(Action<string[]> onArgs)
    {
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string text = await reader.ReadToEndAsync(ct);
                    if (text.Length > 1_000_000) continue;
                    onArgs(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e)
                {
                    Log.Error("Instance pipe failed", e);
                    await Task.Delay(500, CancellationToken.None);
                }
            }
        });
    }

    public void Dispose()
    {
        _cts?.Cancel();
        if (IsFirst) { try { _mutex.ReleaseMutex(); } catch { } }
        _mutex.Dispose();
    }
}
