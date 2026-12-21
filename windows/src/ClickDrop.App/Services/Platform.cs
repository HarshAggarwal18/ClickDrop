using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClickDrop.Core.Security;
using Microsoft.Win32;

namespace ClickDrop.App.Services;

public static class AppPaths
{
    /// <summary>Settings and paired devices (roams with the user profile).</summary>
    public static string Config { get; } = Override("config") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClickDrop");

    /// <summary>Device key and log (this machine only).</summary>
    public static string Local { get; } = Override("local") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClickDrop");

    /// <summary>The self-test keeps its data in a separate folder so it never touches real settings or devices.</summary>
    private static string? Override(string sub) =>
        Array.IndexOf(Environment.GetCommandLineArgs(), "--selftest") >= 0
        && Environment.GetEnvironmentVariable("CLICKDROP_HOME") is { Length: > 0 } home ? Path.Combine(home, sub) : null;

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ClickDrop.exe");

    public static string Downloads()
    {
        try
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) == 0)
            {
                string path = Marshal.PtrToStringUni(p)!;
                Marshal.FreeCoTaskMem(p);
                return path;
            }
        }
        catch (Exception) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}

public sealed class Settings
{
    [JsonPropertyName("deviceName")] public string DeviceName { get; set; } = Environment.MachineName;
    [JsonPropertyName("saveFolder")] public string SaveFolder { get; set; } = Path.Combine(AppPaths.Downloads(), "ClickDrop");
    [JsonPropertyName("startAtSignIn")] public bool StartAtSignIn { get; set; }
    [JsonPropertyName("sendToMenu")] public bool SendToMenu { get; set; }
    [JsonPropertyName("preferredDevice")] public string? PreferredDevice { get; set; }
    /// <summary>"send", "pause", "received" → "Ctrl+Shift+S" or "off". Missing means the default.</summary>
    [JsonPropertyName("shortcuts")] public Dictionary<string, string> Shortcuts { get; set; } = new();
    /// <summary>2 = the Ctrl+Shift defaults of 1.1. Older settings are moved to them once.</summary>
    [JsonPropertyName("shortcutScheme")] public int ShortcutScheme { get; set; }
    /// <summary>Minutes a copied item from the phone stays pasteable.</summary>
    [JsonPropertyName("clipMinutes")] public int ClipMinutes { get; set; } = 2;
    /// <summary>Keep earlier copied items (text and links) while ClickDrop runs. Off by default; never saved to disk.</summary>
    [JsonPropertyName("clipHistory")] public bool ClipHistory { get; set; }
    /// <summary>Text you send from the phone (Send to PC, Share → ClickDrop) goes straight onto this PC's clipboard.</summary>
    [JsonPropertyName("phoneToClipboard")] public bool PhoneToClipboard { get; set; } = true;
    /// <summary>Keep a list of finished transfers (names, sizes, results) on this PC.</summary>
    [JsonPropertyName("keepHistory")] public bool KeepHistory { get; set; } = true;
    /// <summary>Quiet pop-ups and cap transfer speed: never, automatically in full-screen games, or always.</summary>
    [JsonPropertyName("gaming")] public GamingMode Gaming { get; set; } = GamingMode.Automatic;
    /// <summary>Speed cap while gaming, in MB/s; 0 = no cap.</summary>
    [JsonPropertyName("gamingSpeedMB")] public int GamingSpeedMB { get; set; } = 10;
    /// <summary>What file browsing can show: "chosen" (only <see cref="BrowseFolders"/>) or "user" (your user folders and other drives).</summary>
    [JsonPropertyName("browseScope")] public string BrowseScope { get; set; } = "chosen";
    [JsonPropertyName("browseFolders")] public List<string> BrowseFolders { get; set; } = new();
    /// <summary>Browsing switches itself off after this many minutes.</summary>
    [JsonPropertyName("browseMinutes")] public int BrowseMinutes { get; set; } = 15;
    /// <summary>Look for a new ClickDrop on GitHub once a day.</summary>
    [JsonPropertyName("autoUpdate")] public bool AutoUpdate { get; set; } = true;
    [JsonPropertyName("lastUpdateCheck")] public DateTimeOffset LastUpdateCheck { get; set; }
    /// <summary>The newest version already announced, so the same one isn't announced every day.</summary>
    [JsonPropertyName("announcedVersion")] public string? AnnouncedVersion { get; set; }

    private static string FilePath => Path.Combine(AppPaths.Config, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception e)
        {
            Log.Error("Settings unreadable, using defaults", e);
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.Config);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, overwrite: true);
    }
}

/// <summary>A small local log for troubleshooting. It records events and errors, never file contents or clipboard data.</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static string FilePath => Path.Combine(AppPaths.Local, "clickdrop.log");

    public static void Info(string message) => Write("INFO ", message);

    public static void Error(string message, Exception? e = null) => Write("ERROR", e is null ? message : $"{message}: {e.GetType().Name}: {e.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.Local);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { }
    }
}

/// <summary>
/// Keeps the device key in a file encrypted with Windows DPAPI for this user account,
/// so other accounts and copies of the file on other PCs can't use it.
/// </summary>
public static class IdentityStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClickDrop device identity v1");
    private static string FilePath => Path.Combine(AppPaths.Local, "identity.bin");

    public static DeviceIdentity LoadOrCreate()
    {
        Directory.CreateDirectory(AppPaths.Local);
        byte[] pkcs12;
        if (File.Exists(FilePath))
        {
            pkcs12 = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
        }
        else
        {
            pkcs12 = DeviceIdentity.CreatePkcs12();
            File.WriteAllBytes(FilePath, ProtectedData.Protect(pkcs12, Entropy, DataProtectionScope.CurrentUser));
            Log.Info("Created a new device key");
        }
        try
        {
            return DeviceIdentity.FromPkcs12(pkcs12, X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pkcs12);
        }
    }
}

/// <summary>Marks received files as coming from another device (Mark of the Web), like a browser download.</summary>
public static class MarkOfTheWeb
{
    public static void Apply(string path)
    {
        File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=clickdrop://local-device\r\n");
    }
}

public static class Shell
{
    /// <summary>Opens File Explorer with the file selected. Never opens the file itself.</summary>
    public static void ShowInFolder(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception e)
        {
            Log.Error("Couldn't open Explorer", e);
        }
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        ShowInFolder(folder);
    }
}

/// <summary>Optional: start with Windows, and a "ClickDrop" entry in Explorer's Send to menu.</summary>
public static class Integration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void SetStartAtSignIn(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled) key.SetValue("ClickDrop", $"\"{AppPaths.ExePath}\" --background");
        else key.DeleteValue("ClickDrop", throwOnMissingValue: false);
    }

    public static string SendToShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "ClickDrop (send to phone).lnk");

    public static void SetSendToMenu(bool enabled)
    {
        string link = SendToShortcutPath;
        if (!enabled)
        {
            if (File.Exists(link)) File.Delete(link);
            return;
        }
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = AppPaths.ExePath;
            shortcut.Arguments = "--send";
            shortcut.IconLocation = AppPaths.ExePath + ",0";
            shortcut.Description = "Send to your phone with ClickDrop";
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
