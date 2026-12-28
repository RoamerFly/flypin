using Avalonia.Controls;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool checkingTrayHost;

    // Programmatic Close includes explicit tray exit and package update handoff.
    // Do not intercept those, owner shutdown, OS shutdown or child save dialogs.
    private bool TryCloseToTray(WindowClosingEventArgs e)
    {
        if (e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing ||
            pinExport || !canReactivate || !IsVisible || tray is not { IsVisible: true } ||
            !IsEnabled || OwnedWindows.Any(w => w.IsVisible) || CaptureDialog != null) return false;
        try { if (!CloseToTrayPreference.Read(Portable.Data)) return false; }
        catch (Exception) { return false; }

        e.Cancel = true;
        if (!OperatingSystem.IsLinux()) Hide();
        else if (!checkingTrayHost) CloseWithLinuxTray();
        return true;
    }

    private async void CloseWithLinuxTray()
    {
        checkingTrayHost = true;
        await Task.Yield(); // Leave the cancelled Closing event before another Close.
        bool canHide;
        try { canHide = await HasLinuxTrayHost(); }
        finally { checkingTrayHost = false; }
        if (closed || !IsVisible || !IsEnabled || capturing || OwnedWindows.Any(w => w.IsVisible)) return;
        if (canHide && tray is { IsVisible: true }) Hide();
        else Close();
    }

    private static async Task<bool> HasLinuxTrayHost()
    {
        try
        {
            // IsVisible is the requested icon state. Some Linux desktops have
            // no indicator host and will never display the icon.
            if (DBusAddress.Session is { } address)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(650));
                using var connection = new DBusConnection(address);
                await connection.ConnectAsync().AsTask().WaitAsync(timeout.Token);
                return await connection.CallMethodAsync(TrayHostQuery(connection),
                    static (message, _) => message.GetBodyReader().ReadVariantValue().GetBool())
                    .WaitAsync(timeout.Token);
            }
        }
        catch (Exception) { /* No working tray host. */ }
        return false;
    }

    private static MessageBuffer TrayHostQuery(DBusConnection connection)
    {
        const string watcher = "org.kde.StatusNotifierWatcher";
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(watcher, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", "ss");
        writer.WriteString(watcher);
        writer.WriteString("IsStatusNotifierHostRegistered");
        return writer.CreateMessage();
    }
}
