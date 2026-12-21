using System;
using System.Windows.Input;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClickDrop.App.Services;
using ClickDrop.App.Views;
using ClickDrop.Core.Files;
using ClickDrop.Core.Node;
using ClickDrop.Core.Protocol;
using ClickDrop.Core.Security;
using ClickDrop.Core.Transfer;
using ClickDrop.Core.Trust;

namespace ClickDrop.App;

/// <summary>
/// "ClickDrop.exe --selftest &lt;folder&gt;": runs on a Windows build machine. It checks the Windows-only parts
/// (DPAPI key storage, Windows TLS between two paired nodes, Mark of the Web, Review holding) and renders every
/// screen to PNG in light and dark mode. Uses a throwaway data folder (CLICKDROP_HOME) and loopback only.
/// </summary>
public static class SelfTest
{
    private static readonly StringBuilder Report = new();
    private static int _failures;

    /// <summary>Call before anything else touches <see cref="AppPaths"/>: keeps all test data out of the real profile.</summary>
    public static void Prepare(string outDir)
    {
        string home = Path.GetFullPath(Path.Combine(outDir, "home"));
        if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
        Environment.SetEnvironmentVariable("CLICKDROP_HOME", home);
    }

    public static async Task<int> RunAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string home = Environment.GetEnvironmentVariable("CLICKDROP_HOME") ?? "";
        if (home.Length == 0 || !AppPaths.Config.StartsWith(home, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Self-test refused: it would use your real ClickDrop data.");
            return 2;
        }
        try
        {
            await RunEngineChecksAsync();
        }
        catch (Exception e)
        {
            Fail("engine checks crashed: " + e);
        }
        try
        {
            RunShortcutChecks();
        }
        catch (Exception e)
        {
            Fail("shortcut checks crashed: " + e);
        }
        try
        {
            RunClipChecks();
            RunBrowseChecks();
        }
        catch (Exception e)
        {
            Fail("clipboard checks crashed: " + e);
        }
        try
        {
            await RunUpdateChecksAsync();
        }
        catch (Exception e)
        {
            Fail("update checks crashed: " + e);
        }
        try
        {
            await RenderScreensAsync(outDir);
        }
        catch (Exception e)
        {
            Fail("rendering crashed: " + e);
        }
        Report.AppendLine(_failures == 0 ? "RESULT: PASS" : $"RESULT: FAIL ({_failures})");
        File.WriteAllText(Path.Combine(outDir, "selftest.txt"), Report.ToString());
        Console.WriteLine(Report.ToString());
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>The updater against a fake GitHub on this PC: it takes a matching download and deletes a tampered one.</summary>
    private static async Task RunUpdateChecksAsync()
    {
        Check(Updater.IsNewer("v1.10.0", "1.9.2") && !Updater.IsNewer("1.3.0", "1.3.0") && !Updater.IsNewer("v1.2.9", "1.3.0"),
            "update versions compare correctly (1.10 is newer than 1.9)");
        int port = 48000 + Random.Shared.Next(1000);
        string root = $"http://localhost:{port}/";
        byte[] exe = System.Text.Encoding.ASCII.GetBytes("MZ pretend ClickDrop " + Guid.NewGuid());
        string goodSum = Convert.ToHexString(SHA256.HashData(exe)).ToLowerInvariant();
        string sums = goodSum + "  ClickDrop.exe\n";
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add(root);
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                string path = c.Request.Url!.AbsolutePath;
                byte[] body = path switch
                {
                    "/latest" => System.Text.Encoding.UTF8.GetBytes(
                        $"{{\"tag_name\":\"v99.0.0\",\"assets\":[{{\"name\":\"ClickDrop.exe\",\"size\":{exe.Length},\"browser_download_url\":\"{root}exe\"}}," +
                        $"{{\"name\":\"SHA256SUMS.txt\",\"size\":1,\"browser_download_url\":\"{root}sums\"}}]}}"),
                    "/exe" => exe,
                    "/sums" => System.Text.Encoding.ASCII.GetBytes(sums),
                    _ => Array.Empty<byte>(),
                };
                c.Response.ContentLength64 = body.Length;
                await c.Response.OutputStream.WriteAsync(body);
                c.Response.Close();
            }
        });
        var updater = new Updater(root + "latest");
        Updater.Release release = await updater.LatestAsync();
        Check(release.Version == "99.0.0" && Updater.IsNewer(release.Version, Installer.Version), "update check finds the newer release");
        string file = await updater.DownloadAsync(release, null);
        Check(File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(exe), "update download matches its checksum and is kept");

        sums = new string('0', 64) + "  ClickDrop.exe\n"; // as if someone changed the file
        bool refused = false;
        try { await updater.DownloadAsync(release, null); } catch (IOException) { refused = true; }
        Check(refused && !File.Exists(file), "a download that doesn't match its checksum is refused and deleted");
        server.Stop();
        Updater.Clear();
    }

    private static void Pass(string what) => Report.AppendLine("PASS " + what);

    private static void Fail(string what)
    {
        _failures++;
        Report.AppendLine("FAIL " + what);
    }

    private static void Check(bool ok, string what)
    {
        if (ok) Pass(what);
        else Fail(what);
    }

    // ───────────────────────── engine on Windows ─────────────────────────

    private sealed class YesHost : INodeHost
    {
        public Task<PairingDecision?> ConfirmPairingAsync(PairingRequest request, CancellationToken ct) =>
            Task.FromResult<PairingDecision?>(new PairingDecision(true));

        public Task<bool> ApproveIncomingAsync(IncomingRequest request, CancellationToken ct) => Task.FromResult(true);
    }

    private static async Task RunEngineChecksAsync()
    {
        DeviceIdentity pc = IdentityStore.LoadOrCreate();
        DeviceIdentity again = IdentityStore.LoadOrCreate();
        Check(pc.Pin == again.Pin, "device key survives a reload (DPAPI)");
        byte[] stored = File.ReadAllBytes(Path.Combine(AppPaths.Local, "identity.bin"));
        bool readable = true;
        try { X509CertificateLoader.LoadPkcs12(stored, null).Dispose(); } catch (CryptographicException) { readable = false; }
        Check(!readable, "stored device key is encrypted at rest");

        using DeviceIdentity phone = DeviceIdentity.FromPkcs12(DeviceIdentity.CreatePkcs12(), X509KeyStorageFlags.UserKeySet);
        string root = Path.Combine(Path.GetTempPath(), "clickdrop-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        string pcFolder = Path.Combine(root, "pc"), phoneFolder = Path.Combine(root, "phone");
        Directory.CreateDirectory(pcFolder);
        Directory.CreateDirectory(phoneFolder);

        await using var pcNode = new ClickDropNode(new NodeOptions { DeviceName = "Self-test PC", Port = 0, EnableDiscovery = false },
            pc, new TrustStore(null), new FolderReceiveStorage(pcFolder, markFromOtherDevice: MarkOfTheWeb.Apply), new YesHost());
        await using var phoneNode = new ClickDropNode(new NodeOptions
            {
                DeviceName = "Self-test phone", Kind = ProtocolInfo.KindAndroid, Port = 0, EnableDiscovery = false,
                IsBlocked = FileTypes.IsAndroidInstaller,
            },
            phone, new TrustStore(null), new FolderReceiveStorage(phoneFolder), new YesHost());
        await pcNode.StartAsync();
        await phoneNode.StartAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        PairingInvite invite = pcNode.CreateInvite(TimeSpan.FromMinutes(2), new[] { "127.0.0.1" });
        TrustedDevice paired = await phoneNode.PairAsync(invite, (code, name, ct) => Task.FromResult<PairingDecision?>(new PairingDecision(true)), timeout.Token);
        await Task.Delay(300);
        Check(Pins.Equal(paired.Pin, pc.Pin) && pcNode.Trust.IsTrusted(phone.Pin), "pairing over Windows TLS (both sides trust each other)");

        // Phone → PC: a photo and a program.
        string photo = Path.Combine(root, "IMG_0001.jpg");
        byte[] photoBytes = RandomNumberGenerator.GetBytes(3_000_000);
        photoBytes[0] = 0xFF; photoBytes[1] = 0xD8; photoBytes[2] = 0xFF;
        File.WriteAllBytes(photo, photoBytes);
        string program = Path.Combine(root, "setup.exe");
        byte[] programBytes = RandomNumberGenerator.GetBytes(4096);
        programBytes[0] = (byte)'M'; programBytes[1] = (byte)'Z';
        File.WriteAllBytes(program, programBytes);

        TransferSnapshot up = await phoneNode.SendAsync(pc.Pin, new[] { OutgoingFile.FromPath(photo), OutgoingFile.FromPath(program) }, timeout.Token);
        Check(up.State == TransferState.Done, $"phone → PC transfer finished ({up.State} {up.Error})");
        string? receivedPhoto = Directory.GetFiles(pcFolder, "IMG_0001.jpg").FirstOrDefault();
        Check(receivedPhoto is not null && SHA256.HashData(File.ReadAllBytes(receivedPhoto)).SequenceEqual(SHA256.HashData(photoBytes)),
            "received photo is byte-identical");
        Check(receivedPhoto is not null && File.ReadAllText(receivedPhoto + ":Zone.Identifier").Contains("ZoneId=3"),
            "received file carries Mark of the Web");
        Check(File.Exists(Path.Combine(pcFolder, FolderReceiveStorage.ReviewFolderName, "setup.exe")) && !File.Exists(Path.Combine(pcFolder, "setup.exe")),
            "program held in Review, not saved next to photos");

        // Same name again: never overwrite.
        TransferSnapshot again2 = await phoneNode.SendAsync(pc.Pin, new[] { OutgoingFile.FromPath(photo) }, timeout.Token);
        Check(again2.State == TransferState.Done && File.Exists(Path.Combine(pcFolder, "IMG_0001 (1).jpg")), "existing file kept, copy numbered");

        // PC → phone: a 20 MB video.
        string video = Path.Combine(root, "clip.mp4");
        byte[] videoBytes = RandomNumberGenerator.GetBytes(20_000_000);
        new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p' }.CopyTo(videoBytes, 0);
        File.WriteAllBytes(video, videoBytes);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        TransferSnapshot down = await pcNode.SendAsync(phone.Pin, new[] { OutgoingFile.FromPath(video) }, timeout.Token);
        watch.Stop();
        string receivedVideo = Path.Combine(phoneFolder, "clip.mp4");
        Check(down.State == TransferState.Done && File.Exists(receivedVideo)
              && SHA256.HashData(File.ReadAllBytes(receivedVideo)).SequenceEqual(SHA256.HashData(videoBytes)),
            $"PC → phone 20 MB video byte-identical ({20.0 / Math.Max(watch.Elapsed.TotalSeconds, 0.001):0} MB/s over loopback)");

        // An installer to the phone is refused.
        string apk = Path.Combine(root, "app.apk");
        File.WriteAllBytes(apk, new byte[] { (byte)'P', (byte)'K', 3, 4, 0, 0 });
        TransferSnapshot blocked = await pcNode.SendAsync(phone.Pin, new[] { OutgoingFile.FromPath(apk) }, timeout.Token);
        Check(blocked.State != TransferState.Done && !File.Exists(Path.Combine(phoneFolder, "app.apk")), "phone refuses app installers");

        // A stranger is refused.
        using DeviceIdentity stranger = DeviceIdentity.FromPkcs12(DeviceIdentity.CreatePkcs12(), X509KeyStorageFlags.UserKeySet);
        var strangerTrust = new TrustStore(null);
        strangerTrust.Upsert(new TrustedDevice
        {
            Pin = pc.Pin, Name = "PC", Kind = ProtocolInfo.KindWindows, Port = pcNode.Port,
            Addresses = new List<string> { "127.0.0.1" }, PairedAt = DateTimeOffset.UtcNow,
        });
        await using var strangerNode = new ClickDropNode(new NodeOptions { Port = 0, EnableDiscovery = false }, stranger, strangerTrust,
            new FolderReceiveStorage(Path.Combine(root, "stranger")), new YesHost());
        TransferSnapshot rejected = await strangerNode.SendAsync(pc.Pin, new[] { OutgoingFile.FromPath(photo) }, timeout.Token);
        Check(rejected.State != TransferState.Done && Directory.GetFiles(pcFolder, "IMG_0001*").Length == 2, "unknown device refused");

        await pcNode.StopAsync();
        await phoneNode.StopAsync();
        pc.Dispose();
        again.Dispose();
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    // ───────────────────────── screens ─────────────────────────

    private static void RunShortcutChecks()
    {
        var ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
        foreach (string text in new[] { "Ctrl+Alt+S", "Ctrl+Alt+Shift+F9", "Win+Alt+R", "Ctrl+Shift+7" })
            Check(Shortcut.Parse(text)?.ToString() == text, $"shortcut {text} saves and loads unchanged");
        Check(new Shortcut(ModifierKeys.Control, Key.C).Problem() is not null, "Ctrl+C can't be taken (normal copy keeps working)");
        Check(new Shortcut(ModifierKeys.Shift, Key.A).Problem() is not null, "Shift+A can't be taken (typing keeps working)");
        Check(new Shortcut(ctrlAlt, Key.S).Problem() is null, "Ctrl+Alt+S is allowed");
        Check(ShortcutInfo.All.All(a => ShortcutInfo.Default(a).Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)),
            "every default shortcut is Ctrl+Shift+key");
        Check(ShortcutInfo.Default(ShortcutAction.Send).ToString() == "Ctrl+Shift+S" && ShortcutInfo.Default(ShortcutAction.PasteFromPhone).ToString() == "Ctrl+Shift+V"
            && ShortcutInfo.Default(ShortcutAction.SendClipboard).ToString() == "Ctrl+Shift+C", "defaults are Ctrl+Shift+S, V and C");

        // Settings from 1.0 (Ctrl+Alt) move to the new defaults once.
        var old = Settings.Load();
        old.ShortcutScheme = 0;
        old.Shortcuts["send"] = "Ctrl+Alt+S";
        old.Save();
        var moved = new AppController(Application.Current.Dispatcher);
        Check(moved.ShortcutFor(ShortcutAction.Send)?.ToString() == "Ctrl+Shift+S" && Settings.Load().ShortcutScheme == 2,
            "a 1.0 Ctrl+Alt shortcut moves to Ctrl+Shift on update");
        moved.Dispose();

        // A clash with another program, played by a second registration.
        var probe = new Shortcut(ctrlAlt | ModifierKeys.Shift, Key.F12);
        using (var other = new HotkeyManager())
        using (var ours = new HotkeyManager())
        {
            bool held = other.Register(77, probe, () => { });
            Check(held, "another program can hold a shortcut");
            Check(!ours.IsFree(probe) && !ours.Register(1, probe, () => { }), "a shortcut held by another program is reported as taken");
            other.Unregister(77);
            Check(ours.IsFree(probe), "it's reported free once the other program lets go");
        }

        var app = new AppController(Application.Current.Dispatcher);
        Check(app.SetShortcut(ShortcutAction.Pause, ShortcutInfo.Default(ShortcutAction.Send)) is not null,
            "the same keys can't be used for two ClickDrop actions");
        var custom = new Shortcut(ctrlAlt | ModifierKeys.Shift, Key.D);
        Check(app.SetShortcut(ShortcutAction.Send, custom) is null && Settings.Load().Shortcuts.GetValueOrDefault("send") == "Ctrl+Alt+Shift+D",
            "a new send shortcut is saved");
        Check(app.SetShortcut(ShortcutAction.Received, null) is null && app.ShortcutFor(ShortcutAction.Received) is null,
            "a shortcut can be turned off");
        app.SetShortcut(ShortcutAction.Send, ShortcutInfo.Default(ShortcutAction.Send));
        app.SetShortcut(ShortcutAction.Received, ShortcutInfo.Default(ShortcutAction.Received));
        Check(Settings.Load().Shortcuts.Count == 0, "going back to the defaults leaves nothing custom behind");
    }

    /// <summary>Lets queued window messages (clipboard notices, key presses) be handled for a moment.</summary>
    private static void Pump(TimeSpan time)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(time, System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Application.Current.Dispatcher);
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void RunClipChecks()
    {
        var text = new ClipItem(ClipKind.Text, "héllo from the phone ✓\nline 2", null, null, "pin", "Galaxy S24", DateTimeOffset.UtcNow);
        Check(ClipboardBridge.Write(text) && ClipboardBridge.Read()?.Text == text.Text, "shared text lands on the PC clipboard unchanged");

        var marked = new DataObject(DataFormats.UnicodeText, "hunter2");
        marked.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        Clipboard.SetDataObject(marked, true);
        Check(ClipboardBridge.Read()?.Sensitive == true, "a password its app marked private is recognised (not sent)");
        var noHistory = new DataObject(DataFormats.UnicodeText, "one-time code 482915");
        noHistory.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        Clipboard.SetDataObject(noHistory, true);
        Check(ClipboardBridge.Read()?.Sensitive == true, "an item kept out of Windows clipboard history is recognised (not sent)");
        Clipboard.SetText("ordinary text");
        Check(ClipboardBridge.Read() is { Sensitive: false, Kind: ClipKind.Text }, "ordinary copied text can be sent");
        Clipboard.SetText("https://example.com/paper");
        Check(ClipboardBridge.Read()?.Kind == ClipKind.Link, "a copied web address is sent as a link");

        var bitmap = new RenderTargetBitmap(64, 48, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen()) dc.DrawRectangle(Brushes.Orange, null, new Rect(0, 0, 64, 48));
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        var image = new ClipItem(ClipKind.Image, null, png.ToArray(), "image/png", "pin", "Galaxy S24", DateTimeOffset.UtcNow);
        Check(ClipboardBridge.Write(image) && ClipboardBridge.ReadPlainText() is null, "a copied picture isn't treated as text (copy and paste is text only)");

        Check(ClipText.DescribeLink("https://www.\u0430pple.com/login").Contains("xn--"), "a look-alike web address shows its real (xn--) form");
        Check(ClipText.DescribeLink("http://example.com/").StartsWith("Not secure"), "an http link is labelled not secure");

        // The send shortcut copies what's selected now (not an older copy).
        Clipboard.SetText("click");
        var box = new System.Windows.Controls.TextBox { Text = "the newer selection", FontSize = 20 };
        var window = new Window { Content = box, Width = 420, Height = 120, Topmost = true, ShowActivated = true, Title = "Selection test" };
        window.Show();
        window.Activate();
        box.Focus();
        box.SelectAll();
        Pump(TimeSpan.FromMilliseconds(300));
        var copy = System.Threading.Tasks.Task.Run(() => ClipboardBridge.CopySelection(TimeSpan.FromSeconds(2)));
        while (!copy.IsCompleted) Pump(TimeSpan.FromMilliseconds(50));
        Check(copy.Result && ClipboardBridge.Read()?.Text == "the newer selection", "the send shortcut takes the current selection, not the earlier copy");

        // Ctrl+Shift+V pastes the phone's text into the app in front, then gives your own clipboard back.
        Clipboard.SetText("my own PC copy");
        box.Clear();
        box.Focus();
        var paster = new AppController(Application.Current.Dispatcher);
        paster.SetPhoneToClipboard(false); // this check is about the shortcut alone
        paster.OnClip(new ClipItem(ClipKind.Text, "text from the phone", null, null, "pin", "Galaxy S24", DateTimeOffset.UtcNow));
        paster.Capsule().Hide();
        window.Activate();
        box.Focus();
        Pump(TimeSpan.FromMilliseconds(200));
        paster.PasteFromPhone();
        Pump(TimeSpan.FromMilliseconds(1800));
        Check(box.Text == "text from the phone", $"Ctrl+Shift+V pastes the phone's text (got \"{box.Text}\")");
        Check(ClipboardBridge.Read()?.Text == "my own PC copy", "after pasting, a normal Ctrl+V still pastes your own copy");

        // With the default setting, text sent from the phone lands straight on the PC clipboard.
        paster.SetPhoneToClipboard(true);
        paster.OnClip(new ClipItem(ClipKind.Text, "shared from the phone", null, null, "pin", "Galaxy S24", DateTimeOffset.UtcNow));
        paster.Capsule().Hide();
        Check(ClipboardBridge.Read()?.Text == "shared from the phone", "text shared from the phone is on the PC clipboard right away (plain Ctrl+V)");
        paster.Dispose();
        window.Close();

        var app = new AppController(Application.Current.Dispatcher);
        app.OnClip(text with { ReceivedAt = DateTimeOffset.UtcNow.AddMinutes(-3) });
        Check(app.IsExpired(app.LatestClip!), "an item older than its time limit is expired (never pasted)");
        app.OnClip(text);
        Check(!app.IsExpired(app.LatestClip!), "a fresh item can be pasted");
        Check(app.ClipHistory.Count == 0, "history stays empty unless you turn it on");
        app.Capsule().Hide();
    }

    private static void RunBrowseChecks()
    {
        string file = Path.Combine(Path.GetTempPath(), "clickdrop-selftest-" + Guid.NewGuid().ToString("N"), "browse-lock.bin");
        var password = new BrowsePassword(file);
        Check(!password.IsSet && password.Check("anything") == PasswordCheck.NotSet, "no browsing password until you set one");
        password.Set("correct horse 42");
        byte[] stored = File.ReadAllBytes(file);
        Check(System.Text.Encoding.UTF8.GetString(stored).IndexOf("correct", StringComparison.Ordinal) < 0
              && System.Text.Encoding.Unicode.GetString(stored).IndexOf("correct", StringComparison.Ordinal) < 0,
            "the browsing password is never stored (only an encrypted, salted hash)");
        Check(new BrowsePassword(file).Check("correct horse 42") == PasswordCheck.Ok, "the right password opens browsing (after a reload)");
        PasswordCheck last = PasswordCheck.Ok;
        for (int i = 0; i < 5; i++) last = password.Check("wrong guess " + i);
        Check(last == PasswordCheck.LockedOut && password.Check("correct horse 42") == PasswordCheck.LockedOut,
            "five wrong passwords lock browsing for 15 minutes, even with the right one");
        Check(BrowsePassword.Weakness("short") is not null && BrowsePassword.Weakness("aaaaaaaaaa") is not null, "weak passwords are refused");

        var settings = new Settings();
        string shared = Path.Combine(Path.GetDirectoryName(file)!, "Shared");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "notes.txt"), "x");
        settings.BrowseFolders.Add(shared);
        using var sharing = new BrowseSharing(() => settings);
        Check(!sharing.IsOpenTo("pin"), "browsing this PC is off when ClickDrop starts");
        sharing.TurnOn("pin", "Galaxy");
        Check(sharing.IsOpenTo("pin") && !sharing.IsOpenTo("other-pin"), "browsing is open only to the phone it was turned on for");
        Check(sharing.Source.List("pin", "Shared").Entries.Any(e => e.Name == "notes.txt"), "a shared folder can be listed while on");
        Check(sharing.Log.Any(l => l.Action == "list"), "every folder opened is logged");
        bool stopped = false;
        try { for (int i = 0; i < BrowseSharing.MaxRequestsPerMinute + 5; i++) sharing.Source.List("pin", "Shared"); }
        catch (ClickDropException) { stopped = true; }
        Check(stopped && !sharing.IsOn, "an unusual burst of requests switches browsing off");
        try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { }
    }

    private static async Task RenderScreensAsync(string outDir)
    {
        var app = new AppController(Application.Current.Dispatcher);
        app.Settings.DeviceName = "HP OMEN";
        app.Node.Options.DeviceName = "HP OMEN";
        var galaxy = new TrustedDevice
        {
            Pin = new string('a', 64), Name = "Galaxy S24", Kind = ProtocolInfo.KindAndroid, Port = 47823,
            Addresses = new List<string> { "192.168.1.23" }, AutoReceive = true,
            PairedAt = DateTimeOffset.UtcNow.AddDays(-3), LastSeen = DateTimeOffset.UtcNow.AddMinutes(-2),
        };

        foreach (bool dark in new[] { false, true })
        {
            App.ApplyTheme(dark);
            string suffix = dark ? "dark" : "light";
            app.Trust.Remove(galaxy.Pin);

            // First run: nothing paired.
            var empty = new MainWindow(app);
            await Capture(empty, Path.Combine(outDir, $"01-home-empty-{suffix}.png"), dark);
            empty.Close();

            // Pairing.
            var pair = new PairWindow(app);
            await Capture(pair, Path.Combine(outDir, $"02-pair-scan-{suffix}.png"), dark);
            pair.AskToConfirm(new PairingRequest("Galaxy S24", ProtocolInfo.KindAndroid, "482915", galaxy.Pin),
                new TaskCompletionSource<PairingDecision?>());
            await Capture(pair, Path.Combine(outDir, $"03-pair-confirm-{suffix}.png"), dark);
            pair.ShowPaired(galaxy);
            await Capture(pair, Path.Combine(outDir, $"04-pair-done-{suffix}.png"), dark);
            pair.Close();

            // Paired, with transfers.
            app.Trust.Upsert(galaxy);
            if (app.TransferItems.Count == 0) SeedTransfers(app, galaxy);
            await Idle();
            var link = new ClipItem(ClipKind.Link, "https://www.nature.com/articles/s41586-026-0412", null, null, galaxy.Pin, galaxy.Name,
                DateTimeOffset.UtcNow.AddSeconds(-40));
            app.OnClip(link);
            var main = new MainWindow(app);
            await Capture(main, Path.Combine(outDir, $"05-home-{suffix}.png"), dark);
            main.SelectTab(1);
            await Capture(main, Path.Combine(outDir, $"06-devices-{suffix}.png"), dark);
            main.SelectTab(2);
            await Capture(main, Path.Combine(outDir, $"07-settings-{suffix}.png"), dark);
            if (!dark)
            {
                // Older entries, as if from earlier days, and a check that the list survives a restart.
                DateTimeOffset now = DateTimeOffset.UtcNow;
                app.History.Add(new TransferSnapshot("h1", TransferDirection.Outgoing, galaxy.Pin, galaxy.Name, now.AddDays(-1).AddHours(-3),
                    TransferState.Done, null, 734_000_000, 734_000_000, 0, new[] { new FileSnapshot("Lecture 12.mp4", 734_000_000, 734_000_000, FileState.Done, null, null, false, null, null) }));
                app.History.Add(new TransferSnapshot("h2", TransferDirection.Incoming, galaxy.Pin, galaxy.Name, now.AddDays(-3),
                    TransferState.Failed, "The connection dropped. When both devices are back on the same Wi-Fi, choose Try again.", 52_000_000, 9_000_000, 0,
                    new[] { new FileSnapshot("Scans", 52_000_000, 9_000_000, FileState.Failed, null, null, false, null, null) }));
                await Task.Delay(300);
                var reloaded = new TransferHistory();
                Check(reloaded.Items.Count == app.History.Items.Count && reloaded.Items.Any(i => i.Id == "h1" && i.Files[0].Name == "Lecture 12.mp4"),
                    "transfer history is saved and read back after a restart");
                Check(TransferHistory.Matches(reloaded.Items.First(i => i.Id == "h1"), "lecture"), "history search finds a file by part of its name");
            }
            main.SelectTab(3);
            await Capture(main, Path.Combine(outDir, $"13-history-{suffix}.png"), dark);

            // Files: the phone isn't reachable here, so the phone side shows its message; this PC is shared.
            string sharedDocs = Path.Combine(AppPaths.Local, "Lecture notes");
            Directory.CreateDirectory(sharedDocs);
            if (!app.Settings.BrowseFolders.Contains(sharedDocs)) app.AddBrowseFolder(sharedDocs);
            app.Sharing.TurnOn(galaxy.Pin, galaxy.Name);
            app.Sharing.Source.List(galaxy.Pin, "");
            app.Sharing.Source.List(galaxy.Pin, "Lecture notes");
            main.SelectTab(4);
            await Task.Delay(4500);
            await Capture(main, Path.Combine(outDir, $"14-files-{suffix}.png"), dark);
            main.SelectTab(0);
            await Capture(main, Path.Combine(outDir, $"15-home-sharing-{suffix}.png"), dark);
            app.Sharing.TurnOff();

            // Changing a shortcut: a free combination in light, a clash with another action in dark.
            var shortcut = new ShortcutWindow(app, ShortcutAction.Send) { Owner = main };
            shortcut.ShowCandidate(dark
                ? ShortcutInfo.Default(ShortcutAction.Pause)
                : new Shortcut(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.S));
            await Capture(shortcut, Path.Combine(outDir, $"10-shortcut-{suffix}.png"), dark);
            shortcut.Close();
            main.Close();

            // Capsule: sending, then an approval request.
            Capsule capsule = app.Capsule();
            TransferItem sending = app.TransferItems.First(t => t.IsActive);
            capsule.ShowTransfer(sending, 1);
            await Capture(capsule, Path.Combine(outDir, $"08-capsule-sending-{suffix}.png"), dark, desktop: true);
            var answer = new TaskCompletionSource<bool>();
            capsule.ShowApproval(new IncomingRequest(galaxy, new[]
                {
                    new OfferedFile { Name = "IMG_2041.HEIC", Size = 3_400_000 },
                    new OfferedFile { Name = "IMG_2042.HEIC", Size = 3_100_000 },
                    new OfferedFile { Name = "Notes.pdf", Size = 820_000 },
                }, 7_320_000, false), _ => { }, answer.Task);
            await Capture(capsule, Path.Combine(outDir, $"09-capsule-approval-{suffix}.png"), dark, desktop: true);
            answer.TrySetResult(false);
            for (int i = 0; i < 50 && capsule.IsAsking; i++) await Task.Delay(40);
            await Idle();

            // A link shared from the phone, and the guard before pasting several lines into a terminal.
            app.OnClip(link);
            await Capture(capsule, Path.Combine(outDir, $"11-clip-link-{suffix}.png"), dark, desktop: true);
            capsule.ShowActions(Mood.Review, "Paste 3 lines into PowerShell?",
                "Each line can run as a command. Check it first: " + ClipText.Preview("cd project\ngit pull\nnpm run build"), null,
                ("Cancel", () => { }, false), ("Paste", () => { }, true));
            await Capture(capsule, Path.Combine(outDir, $"12-clip-guard-{suffix}.png"), dark, desktop: true);
            capsule.Hide();
        }
        Pass("all screens rendered");
    }

    private static void SeedTransfers(AppController app, TrustedDevice galaxy)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        FileSnapshot F(string name, long size, long done, FileState state, bool held = false, string? path = null) =>
            new(name, size, done, state, null, path, held, held ? "Program" : null, null);

        app.OnTransferChanged(new TransferSnapshot("t1", TransferDirection.Incoming, galaxy.Pin, galaxy.Name, now.AddMinutes(-40),
            TransferState.Done, null, 9_800_000, 9_800_000, 0,
            new[] { F("IMG_2038.jpg", 3_200_000, 3_200_000, FileState.Done, path: @"C:\x\IMG_2038.jpg"),
                    F("IMG_2039.jpg", 3_300_000, 3_300_000, FileState.Done, path: @"C:\x\IMG_2039.jpg"),
                    F("IMG_2040.jpg", 3_300_000, 3_300_000, FileState.Done, path: @"C:\x\IMG_2040.jpg") }));
        app.OnTransferChanged(new TransferSnapshot("t2", TransferDirection.Incoming, galaxy.Pin, galaxy.Name, now.AddMinutes(-25),
            TransferState.Done, null, 2_400_000, 2_400_000, 0,
            new[] { F("drivers.zip", 2_400_000, 2_400_000, FileState.Done, held: true, path: @"C:\x\Review (held)\drivers.zip") }));
        app.OnTransferChanged(new TransferSnapshot("t3", TransferDirection.Outgoing, galaxy.Pin, galaxy.Name, now.AddMinutes(-9),
            TransferState.Failed, "unreachable", 48_000_000, 0, 0,
            new[] { F("Lecture 7.pdf", 48_000_000, 0, FileState.Failed) }));
        app.OnTransferChanged(new TransferSnapshot("t4", TransferDirection.Outgoing, galaxy.Pin, galaxy.Name, now.AddSeconds(-20),
            TransferState.Transferring, null, 2_140_000_000, 1_206_000_000, 58_400_000,
            new[] { F("Trip to Rishikesh.mp4", 2_140_000_000, 1_206_000_000, FileState.Transferring) }));
    }

    private static async Task Idle() =>
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static async Task Capture(Window window, string path, bool dark, bool desktop = false)
    {
        if (!window.IsVisible)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.ShowActivated = false;
            window.Show();
        }
        if (!desktop)
        {
            window.Left = -30000;
            window.Top = -30000;
        }
        window.UpdateLayout();
        await Idle();
        await Task.Delay(400);
        await Idle();

        // The window's client area, including the capsule's shadow margin.
        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        double w = content.ActualWidth, h = content.ActualHeight;
        const double scale = 2;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            Color background = desktop
                ? (dark ? Color.FromRgb(0x16, 0x1A, 0x20) : Color.FromRgb(0xD9, 0xE0, 0xE8))
                : (dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3));
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(content)
                {
                    Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
                }, null, new Rect(0, 0, w, h));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        await using (FileStream file = File.Create(path))
        {
            encoder.Save(file);
        }
        Pass("rendered " + Path.GetFileName(path));
    }
}
