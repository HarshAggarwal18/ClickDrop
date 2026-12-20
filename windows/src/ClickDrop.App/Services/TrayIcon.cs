using System;
using System.Drawing;
using System.IO;
using System.Windows;

namespace ClickDrop.App.Services;

/// <summary>The notification-area icon. Double-click opens ClickDrop; right-click shows the menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly AppController _app;
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly Icon _normal;
    private readonly System.Windows.Forms.ToolStripMenuItem _pauseItem;

    public TrayIcon(AppController app)
    {
        _app = app;
        _normal = LoadIcon();
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open ClickDrop", null, (_, _) => _app.ShowMain());
        menu.Items.Add("Send files…", null, (_, _) => _app.PickAndSend());
        menu.Items.Add("Open received files", null, (_, _) => _app.OpenReceivedFolder());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Pair a phone…", null, (_, _) => _app.ShowPairing());
        _pauseItem = new System.Windows.Forms.ToolStripMenuItem("Pause all connections", null, (_, _) => _ = _app.TogglePauseAsync());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit ClickDrop", null, (_, _) => _app.Quit());

        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _normal,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) _app.ShowMain();
        };
        Refresh();
    }

    public void Refresh()
    {
        bool paused = _app.IsPaused;
        _pauseItem.Text = paused ? "Resume connections" : "Pause all connections";
        _icon.Text = paused ? "ClickDrop — paused" : "ClickDrop";
    }

    private static Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/ClickDrop.ico"));
            if (info is not null)
            {
                using Stream s = info.Stream;
                return new Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception e)
        {
            Log.Error("Tray icon missing", e);
        }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _normal.Dispose();
    }
}
