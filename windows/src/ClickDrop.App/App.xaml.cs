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
        app.Resources["BrandTextBrush"] = new SolidColorBrush(dark ? Color.FromRgb(0x4F, 0xE0, 0xCF) : Color.FromRgb(0x0B, 0x7F, 0x74));
        app.Resources["SoftFillBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0, 0, 0));
        app.Resources["HairlineBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0, 0, 0));
        app.Resources["DropZoneBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x08, 0x0F, 0x9F, 0x92));
    }
}
