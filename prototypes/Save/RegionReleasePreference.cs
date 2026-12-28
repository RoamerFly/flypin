using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class RegionReleasePreference
{
    private static readonly SwitchPreference Setting = new(ProfilePreferences.RegionReleaseFile,
        ProfilePreferences.RegionReleaseField, "松开鼠标后显示选区工具栏", false);

    // Do not prevent a capture if a settings file is damaged or unavailable.
    internal static bool ShowToolbar()
    {
        try { return Read(Portable.Data); }
        catch (Exception) { return false; }
    }

    internal static bool Read(string data) => Setting.Read(data);
    internal static void Write(string data, bool enabled) => Setting.Write(data, enabled);
}
