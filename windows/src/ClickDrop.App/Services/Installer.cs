using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace ClickDrop.App.Services;

/// <summary>
/// One ClickDrop per PC. Whichever ClickDrop.exe you run (a fresh download, an older copy), it installs itself
/// for your account only (no admin rights) to %LocalAppData%\Programs\ClickDrop, replacing any older version that's
/// running, adds itself to the Start menu and to Settings → Apps (to uninstall), then starts from there.
/// Pairing and settings live elsewhere, so updating keeps them.
/// </summary>
public static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ClickDrop";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ClickDrop");
    public static string InstalledExe => Path.Combine(Folder, "ClickDrop.exe");
    public static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ClickDrop.lnk");
    public static string Version => typeof(Installer).Assembly.GetName().Version is Version v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";

    public static bool IsInstalledCopy =>
        string.Equals(Path.GetFullPath(AppPaths.ExePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Run from anywhere else: install or update, then start the installed copy. Returns true when this process should exit.
    /// Problems are logged and this copy simply keeps running, so ClickDrop always starts.
    /// </summary>
    public static bool InstallAndHandOver(string[] args, bool launch)
    {
        if (IsInstalledCopy || args.Contains("--portable")) return false;
        try
        {
            StopRunningCopies();
            Directory.CreateDirectory(Folder);
            CopyWithRetry(AppPaths.ExePath, InstalledExe);
            Register();
            Log.Info($"Installed ClickDrop {Version} to {Folder}");
            if (launch)
            {
                var start = new ProcessStartInfo(InstalledExe) { UseShellExecute = false, WorkingDirectory = Folder };
                foreach (string a in args) start.ArgumentList.Add(a);
                Process.Start(start);
            }
            return true;
        }
        catch (Exception e)
        {
            Log.Error("Couldn't install ClickDrop; running this copy instead", e);
            return false;
        }
    }

    /// <summary>Asks a running ClickDrop to close (1.1+ understands --quit); older ones are closed directly.</summary>
    private static void StopRunningCopies()
    {
        using (var probe = new SingleInstance())
        {
            if (probe.IsFirst) return;
            probe.Forward(new[] { "--quit" });
        }
        if (WaitUntilClosed(TimeSpan.FromSeconds(6))) return;
        int self = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process p in Process.GetProcessesByName("ClickDrop"))
        {
            using (p)
            {
                if (p.Id == self || p.SessionId != session) continue;
                try { p.Kill(); p.WaitForExit(5000); } catch (Exception e) { Log.Error("Couldn't close the older ClickDrop", e); }
            }
        }
        WaitUntilClosed(TimeSpan.FromSeconds(4));
    }

    private static bool WaitUntilClosed(TimeSpan wait)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < wait)
        {
            using (var probe = new SingleInstance())
                if (probe.IsFirst) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    private static void CopyWithRetry(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                string temp = to + ".new";
                File.Copy(from, temp, overwrite: true);
                File.Move(temp, to, overwrite: true);
                // You already chose to run the download; the installed copy shouldn't warn again on every start.
                try { File.Delete(to + ":Zone.Identifier"); } catch (Exception) { }
                return;
            }
            catch (IOException) when (i < 20) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(250); }
        }
    }

    private static void Register()
    {
        CreateShortcut(StartMenuLink, InstalledExe, "", "Move files and copies between this PC and your phone");
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "ClickDrop");
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "ClickDrop");
        key.SetValue("DisplayIcon", InstalledExe + ",0");
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
    }

    /// <summary>Removes the app, its Start menu, sign-in and Send to entries, its keys and settings. Received files stay.</summary>
    public static void Uninstall(bool quiet)
    {
        if (!quiet && MessageBox.Show(
                "Remove ClickDrop from this PC?\n\nYour phone will need to pair again if you reinstall. Files you received stay where they are.",
                "Uninstall ClickDrop", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        StopRunningCopies();
        try { Integration.SetStartAtSignIn(false); } catch (Exception) { }
        try { Integration.SetSendToMenu(false); } catch (Exception) { }
        TryDelete(StartMenuLink);
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch (Exception) { }
        foreach (string dir in new[] { AppPaths.Config, AppPaths.Local })
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch (Exception) { }
        if (Directory.Exists(Folder))
        {
            // This exe may be the one being removed: delete the folder a moment after it exits.
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{Folder}\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }
        if (!quiet) MessageBox.Show("ClickDrop was removed.", "ClickDrop", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    internal static void CreateShortcut(string link, string target, string arguments, string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(link);
            shortcut.TargetPath = target;
            shortcut.Arguments = arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(target);
            shortcut.IconLocation = target + ",0";
            shortcut.Description = description;
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
