using System.Text.RegularExpressions;

internal static class RecordingHost
{
    internal static bool Fixture => Environment.GetEnvironmentVariable("FLYPIN_XVFB_TEST") == "1";
    internal static bool LocalX11 => OperatingSystem.IsLinux() &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") != "wayland" &&
        Regex.IsMatch(Environment.GetEnvironmentVariable("DISPLAY") ?? "", @"^:[0-9]+(?:\.0)?\z");
    internal static bool LocalAudio
    {
        get
        {
            if (!LocalX11 || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not string runtime ||
                !Path.IsPathFullyQualified(runtime)) return false;
            var socket = Path.Combine(runtime, "pulse", "native");
            var server = Environment.GetEnvironmentVariable("PULSE_SERVER");
            return (string.IsNullOrEmpty(server) || server == "unix:" + socket) && File.Exists(socket);
        }
    }

}

internal static class CameraDevices
{
    private static bool Enabled => OperatingSystem.IsLinux() &&
        (!RecordingHost.Fixture || Environment.GetEnvironmentVariable("FLYPIN_V4L2") == "1");

    internal static bool IsSelection(string path) =>
        Enabled &&
        Regex.IsMatch(path, @"^/dev/v4l/by-id/[^/\r\n]+-video-index0\z");

    private static bool Present(string path)
    {
        try
        {
            return IsSelection(path) && File.ResolveLinkTarget(path, true) is { Exists: true } target &&
                Regex.IsMatch(target.FullName, @"^/dev/video[0-9]+\z");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string[] List()
    {
        if (!Enabled)
            return [];
        try
        {
            // Never choose /dev/video0 or another default on behalf of the user.
            return Directory.GetFiles("/dev/v4l/by-id", "*-video-index0")
                .Where(Present)
                .Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
