using Avalonia.Controls;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Only use the system's window-level capture setting on supported desktops.
// This belongs to the app process, independently of any running recorder.
internal static class DesktopWindowPrivacy
{
    internal static readonly SwitchPreference Preference = new(ProfilePreferences.DisplayPrivacyFile,
        ProfilePreferences.DisplayPrivacyField, "录制隐形", false);

    internal static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    internal static (bool Enabled, string? Unavailable) State() => Supported
        ? (CapturePrivacy.Enabled, null)
        : (false, "当前系统不支持此窗口选项。演示时可以只共享选定的窗口或浏览器标签页。");

    internal static string? Initialize(string data)
    {
        if (!Supported) return null;
        try
        {
            bool enabled = Preference.Read(data);
            if (enabled) CapturePrivacy.InstallForCurrentThread();
            if (enabled != CapturePrivacy.Enabled) CapturePrivacy.Enabled = enabled;
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            // A corrupt profile cannot prevent the user from opening settings.
            return "未能应用录制隐形设置，请在设置中重新选择。";
        }
    }

    internal static void Set(Window owner, bool enabled)
    {
        if (!Supported) throw new PlatformNotSupportedException("此系统不支持录制隐形。");
        if (enabled) CapturePrivacy.InstallForCurrentThread();
        bool previous = CapturePrivacy.Enabled;
        try
        {
            CapturePrivacy.Enabled = enabled;
            if (owner.TryGetPlatformHandle() is not { Handle: var handle } || !CapturePrivacy.Apply(handle))
                throw new IOException("系统未能应用窗口设置，已恢复上次选择。");
            Preference.Write(Portable.Data, enabled);
        }
        catch
        {
            CapturePrivacy.Enabled = previous;
            throw;
        }
    }
}
