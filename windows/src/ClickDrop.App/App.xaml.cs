using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClickDrop.App.Services;
using Microsoft.Win32;

namespace ClickDrop.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private AppController? _controller;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log.Error("Unhandled error", x.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, x) =>
        {
            Log.Error("Background task error", x.Exception);
            x.SetObserved();
        };

        string[] args = e.Args;
        int selfTest = Array.IndexOf(args, "--selftest");
        if (selfTest >= 0)
        {
            string outDir = args.Length > selfTest + 1 ? args[selfTest + 1] : "selftest";
            SelfTest.Prepare(outDir);
            ApplyTheme(dark: false);
            int code = await SelfTest.RunAsync(outDir);
            Shutdown(code);
            return;
        }

        if (args.Contains("--uninstall"))
        {
            Installer.Uninstall(quiet: args.Contains("--quiet"));
            Shutdown(0);
            return;
        }
        // Run from a download or an older copy: install or update, then hand over to the installed copy.
        bool installOnly = args.Contains("--install-only");
        if (Installer.InstallAndHandOver(args.Where(a => a != "--install-only").ToArray(), launch: !installOnly) || installOnly)
        {
            Shutdown(0);
            return;
        }

        _instance = new SingleInstance();
        if (!_instance.IsFirst)
        {
            _instance.Forward(args);
            Shutdown(0);
            return;
        }

        ApplyTheme(IsDarkMode());
        SystemEvents.UserPreferenceChanged += (_, x) =>
        {
            if (x.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => ApplyTheme(IsDarkMode()));
        };

        try
        {
            _controller = new AppController(Dispatcher);
        }
        catch (Exception ex)
        {
            Log.Error("ClickDrop couldn't start", ex);
            MessageBox.Show("ClickDrop couldn't start: " + ex.Message + "\n\nDetails are in " + Log.FilePath, "ClickDrop",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        await _controller.StartAsync();
        _instance.Listen(forwarded => Dispatcher.BeginInvoke(() => _controller?.HandleArgs(forwarded)));

        bool background = args.Contains("--background");
        if (args.Length > 0) _controller.HandleArgs(args);
        if (!background && args.Length == 0) _controller.ShowMain();
        if (_controller.Trust.All().Count == 0 && !background) _controller.ShowPairing();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unexpected error", e.Exception);
        e.Handled = true;
        try
        {
            _controller?.Capsule().ShowMessage("Something went wrong", "ClickDrop kept running. Details are in the log (Settings → Open log).", isError: true);
        }
        catch (Exception)
        {
            // The capsule itself failed; the log has the details.
        }
    }

    public static bool IsDarkMode()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Colors that differ between light and dark mode, as 0xAARRGGBB.</summary>
    private static readonly (string Key, uint Light, uint Dark)[] Palette =
    {
        ("WindowBrush", 0xFFFFFFFF, 0xFF161618),
        ("SidebarBrush", 0xFFF3F2F0, 0xFF1E1E20),
        ("CardBrush", 0xFFF5F5F7, 0xFF232326),
        ("RaisedBrush", 0xFFFFFFFF, 0xFF2C2C2F),
        ("TextBrush", 0xFF1D1D1F, 0xFFF5F5F7),
        ("SubtleTextBrush", 0xFF6E6E73, 0xFFA1A1A6),
        ("HairlineBrush", 0x14000000, 0x1FFFFFFF),
        ("StrokeBrush", 0x24000000, 0x2EFFFFFF),
        ("SoftFillBrush", 0x0D000000, 0x14FFFFFF),
        ("HoverFillBrush", 0x17000000, 0x24FFFFFF),
        ("TrackBrush", 0xFFE8E8EB, 0xFF3A3A3D),
        ("SwitchOffBrush", 0xFFE3E3E8, 0xFF48484A),
        ("BarBrush", 0xFF1D1D1F, 0xFFF5F5F7),
        ("BrandTextBrush", 0xFFA85B00, 0xFFFFB01F),
        ("VerifiedTextBrush", 0xFF18804D, 0xFF3DD68C),
        ("DangerTextBrush", 0xFFC9302C, 0xFFFF6B6F),
        ("DropZoneBrush", 0xFFF7F7F8, 0xFF1C1C1F),
        ("PhotoTintBrush", 0xFFFFF4E0, 0xFF3A2C12),
        ("PhotoInkBrush", 0xFFA85B00, 0xFFFFB01F),
        ("VideoTintBrush", 0xFFEEF2FF, 0xFF1F2742),
        ("VideoInkBrush", 0xFF2B5BD7, 0xFF8EA8FF),
        ("DocTintBrush", 0xFFEAF6EF, 0xFF15301F),
        ("DocInkBrush", 0xFF18804D, 0xFF3DD68C),
        ("NeutralTintBrush", 0xFFF2F2F4, 0xFF2C2C2F),
        ("NeutralInkBrush", 0xFF3A3A3C, 0xFFD1D1D6),
    };

    private static Color Argb(uint c) => Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);

    /// <summary>Loads the Windows 11 look (Fluent) and ClickDrop's light or dark colors.</summary>
    public static void ApplyTheme(bool dark)
    {
        Application app = Current;
        try
        {
#pragma warning disable WPF0001
            app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        }
        catch (Exception e)
        {
            Log.Error("Windows 11 theme unavailable, using the classic look", e);
        }
        foreach ((string key, uint light, uint darkColor) in Palette)
        {
            var brush = new SolidColorBrush(Argb(dark ? darkColor : light));
            brush.Freeze();
            app.Resources[key] = brush;
        }
    }
}
