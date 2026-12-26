using System.Diagnostics;
using System.Text.RegularExpressions;

internal static class RecordingHost
{
    internal static bool Fixture => Environment.GetEnvironmentVariable("FLYPIN_XVFB_TEST") == "1";
    internal static bool LocalX11 => OperatingSystem.IsLinux() &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") != "wayland" &&
        Regex.IsMatch(Environment.GetEnvironmentVariable("DISPLAY") ?? "", @"^:[0-9]+(?:\.0)?\z");
    internal static bool LocalAudio => LocalX11 && PulseAvailable;
    internal static bool PortalAudio => OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && PulseAvailable;

    private static bool PulseAvailable
    {
        get
        {
            if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not string runtime ||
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
        OperatingSystem.IsWindows() ? Regex.IsMatch(path, @"^@device_[^:""\r\n]+\z") :
        OperatingSystem.IsMacOS() ? Regex.IsMatch(path, @"^av:[A-Za-z0-9+/]{2,2048}={0,2}\z") :
        Enabled &&
        Regex.IsMatch(path, @"^/dev/v4l/by-id/[^/\r\n]+-video-index0\z");

    internal static Dictionary<string, string> ParseDevices(string report)
    {
        var devices = new Dictionary<string, string>(StringComparer.Ordinal);
        string? label = null;
        bool unknown = false;
        foreach (var line in report.Split('\n'))
        {
            var name = Regex.Match(line, @"""([^""]+)"" \((video|audio|none)\)");
            if (name.Success)
            {
                unknown = name.Groups[2].Value == "none";
                label = name.Groups[2].Value == "audio" ? null : name.Groups[1].Value;
                continue;
            }
            if (label == null) continue;
            var alt = Regex.Match(line, @"Alternative name ""([^""]+)""");
            if (!alt.Success) continue;
            string id = alt.Groups[1].Value;
            if (IsSelection(id) && (!unknown || id.Contains("860BB310", StringComparison.OrdinalIgnoreCase)))
                devices.TryAdd(id, label);
            label = null;
        }
        return devices;
    }

    internal static async Task<Dictionary<string, string>> WindowsList(string encoder, CancellationToken token = default)
    {
        var info = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            ArgumentList = { "-nostdin", "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }
        };
        try
        {
            using var process = Process.Start(info);
            if (process == null) return [];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(5000);
            try
            {
                var read = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                return ParseDevices(await read);
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        { return []; }
    }

    internal static async Task<Dictionary<string, string>> MacList(string helper)
    {
        if (!File.Exists(helper)) return [];
        try
        {
            using var process = Process.Start(new ProcessStartInfo(helper) {
                RedirectStandardOutput = true, UseShellExecute = false,
                StandardOutputEncoding = System.Text.Encoding.UTF8, ArgumentList = { "--list" }
            });
            if (process == null) return [];
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var read = process.StandardOutput.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                if (process.ExitCode != 0) return [];
                var names = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(await read);
                return names?.Where(pair => IsSelection(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary() ?? [];
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or
            OperationCanceledException or System.Text.Json.JsonException) { return []; }
    }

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
