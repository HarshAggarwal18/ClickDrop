using System;
using System.Runtime.InteropServices;

namespace ClickDrop.App.Services;

public enum GamingMode
{
    Off,
    /// <summary>On whenever a full-screen game or app (or presentation mode) is running.</summary>
    Automatic,
    On,
}

/// <summary>Whether Windows treats a connected network as Public (its firewall then blocks devices on it).</summary>
public static class NetworkKind
{
    public static bool? AnyPublic()
    {
        try
        {
            Type? t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (t is null) return null;
            dynamic manager = Activator.CreateInstance(t)!;
            bool any = false;
            foreach (dynamic network in manager.GetNetworks(1)) // connected networks
            {
                if ((int)network.GetCategory() == 0) any = true; // 0 = Public, 1 = Private, 2 = Domain
            }
            return any;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>Asks Windows whether the user is in a full-screen game or app, the same signal Windows uses to hold back notifications.</summary>
public static class FullScreen
{
    private const int QunsBusy = 2;              // a full-screen app
    private const int QunsRunningD3DFullScreen = 3; // a full-screen game
    private const int QunsPresentationMode = 4;

    public static bool IsActive()
    {
        try
        {
            return SHQueryUserNotificationState(out int state) == 0
                && state is QunsBusy or QunsRunningD3DFullScreen or QunsPresentationMode;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
