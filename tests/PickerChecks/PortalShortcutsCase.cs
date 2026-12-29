namespace FlyPin.Desktop;

// Run only against the isolated D-Bus fixture in shortcut_portal.py.
public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        int hits = 0;
        ReadShortcutProfile();
        PauseSharedScreen = () => hits++;
        try
        {
            await RequestPortalKeys(this).WaitAsync(stop);
            if (grantedKeys is not { Count: 1 } ||
                !grantedKeys.TryGetValue("capture", out string? key) || key != "Meta+F1")
                throw new IOException("Expected a partial grant for capture only. " + portalNotice);
            while (hits == 0) await Task.Delay(20, stop);
            await Task.Delay(200, stop);
            if (hits != 1) throw new IOException("Unexpected shortcut activation count: " + hits);
        }
        finally
        {
            PauseSharedScreen = null;
            await ReleasePortalKeys();
        }
        if (portalKeys != null || grantedKeys != null || bindingKeys != null)
            throw new IOException("Shortcut session remained active");
        return "GlobalShortcuts private bus, five configured commands, partial grant, filtered activation, release";
    }
}
