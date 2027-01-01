using System.Diagnostics;
using System.Text.RegularExpressions;

// Shared with the editor. Only the recorder needs platform-specific audio libraries.
internal sealed record RecordingAudioDevice(string Id, string Name, bool System)
{
    internal bool Valid => !string.IsNullOrWhiteSpace(Id) && Id.Length <= 2048 && !Id.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 1024 && !Name.Any(char.IsControl);
}

internal sealed record RecordingAudioSelection(string? Output = null, string? Mic = null)
{
    internal const string OutputKey = "FLYPIN_RECORD_OUTPUT_ID";
    internal const string MicKey = "FLYPIN_RECORD_MIC_ID";
    internal const string Flag = "--selected-audio";

    internal RecordingAudioSelection ForMode(bool monitor, bool microphone) =>
        new(monitor ? Output : null, microphone ? Mic : null);

    internal bool Matches(IEnumerable<RecordingAudioDevice> devices) =>
        (Output != null || Mic != null) &&
        (Output == null || devices.Any(d => d.Valid && d.System && d.Id == Output)) &&
        (Mic == null || devices.Any(d => d.Valid && !d.System && d.Id == Mic));

    internal void Configure(ProcessStartInfo info)
    {
        // Never let a value inherited from an unrelated launcher select a device.
        info.Environment.Remove(OutputKey);
        info.Environment.Remove(MicKey);
        if (Output == null && Mic == null) return;
        info.ArgumentList.Insert(2, Flag);
        if (Output != null) info.Environment[OutputKey] = Output;
        if (Mic != null) info.Environment[MicKey] = Mic;
    }
}

internal static class RecordingHost
{
#if FLYPIN_DIAGNOSTICS
    internal static bool Fixture => Environment.GetEnvironmentVariable("FLYPIN_XVFB_TEST") == "1";
#else
    internal static bool Fixture => false;
#endif
    internal static bool LocalX11 => OperatingSystem.IsLinux() &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") != "wayland" &&
        Regex.IsMatch(Environment.GetEnvironmentVariable("DISPLAY") ?? "", @"^:[0-9]+(?:\.0)?\z");
    internal static bool LocalAudio => LocalX11 && PulseAvailable;
    internal static bool PortalAudio => OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && PulseAvailable;

    // Match process launch semantics for tools installed on the desktop.
    // Probe at each selection, since the user may install them while FlyPin runs.
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "access")]
    private static extern int Access(string path, int mode);

    internal static string? AudioToolPath(string tool)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory, tool);
            if (File.Exists(candidate) && Access(candidate, 1) == 0) return candidate;
        }
        return null;
    }

    internal sealed record AudioIssue(string? Tool, bool Missing)
    {
        internal string Notice => Tool == null ? "音频服务不可用" : Missing ? "缺少 " + Tool : Tool + " 不可用";
    }

    internal static AudioIssue? CheckAudioTools(bool microphone)
    {
        if (!OperatingSystem.IsLinux()) return null;
        return Probe("pactl") ?? Probe("pactl", service: true) ??
            (microphone ? Probe("pacat") : null);
    }

    // Query server metadata only. Never open an input before the user starts recording.
    private static AudioIssue? Probe(string tool, bool service = false)
    {
        var path = AudioToolPath(tool);
        if (path == null) return new(tool, true);
        var failure = new AudioIssue(service ? null : tool, false);
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { service ? "info" : "--version" }
        };
        info.Environment["LC_ALL"] = "C";
        try
        {
            using var process = Process.Start(info);
            if (process == null) return failure;
            // Discard server details and diagnostics, including local account and device names.
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var output = service ? process.StandardOutput.BaseStream.CopyToAsync(Stream.Null) : Task.CompletedTask;
            if (!process.WaitForExit(1500))
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                process.WaitForExit(500);
                return failure;
            }
            if (process.ExitCode != 0) return failure;
            Task.WhenAll(errors, output).WaitAsync(TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult();
            if (service) return null;
            var first = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(300))
                .GetAwaiter().GetResult();
            return first?.StartsWith(tool + " ", StringComparison.Ordinal) == true ? null : failure;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or InvalidOperationException or TimeoutException)
        {
            return failure;
        }
    }

    private static bool PulseAvailable
    {
        get
        {
            var server = Environment.GetEnvironmentVariable("PULSE_SERVER");
            if (!string.IsNullOrEmpty(server))
            {
                // Accept a single explicit local socket, never a list or a remote server.
                return server.StartsWith("unix:/", StringComparison.Ordinal) &&
                    !server.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) &&
                    File.Exists(server[5..]);
            }
            return Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is string runtime &&
                Path.IsPathFullyQualified(runtime) && File.Exists(Path.Combine(runtime, "pulse", "native"));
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
        const string failed = "摄像头列表读取失败，请刷新设备后重试。";
        string? label = null, type = null;
        bool enumerated = false;
        foreach (var raw in report.Split('\n'))
        {
            // FFmpeg exits nonzero for the dummy input even on success. Only
            // accept evidence from the DirectShow device listing itself.
            var entry = Regex.Match(raw, @"^\s*\[(?:dshow|in#0) @ [^\]]+\]\s*(.*?)\s*$");
            if (!entry.Success) continue;
            string line = entry.Groups[1].Value;
            if (line == "Could not enumerate system devices.") throw new IOException(failed);
            if (line == "Could not enumerate video devices (or none found).")
            {
                enumerated = true;
                continue;
            }
            var name = Regex.Match(line, @"^""(.+)"" \((video|audio|none|video, audio)\)$");
            if (name.Success)
            {
                // A truncated list must not mark a still-selected device as
                // unplugged, even if an earlier entry was complete.
                if (label != null) throw new IOException(failed);
                type = name.Groups[2].Value;
                label = name.Groups[1].Value;
                continue;
            }
            if (line.StartsWith('"')) throw new IOException(failed);
            if (!line.StartsWith("Alternative name", StringComparison.Ordinal)) continue;
            var alt = Regex.Match(line, @"^Alternative name ""([^""]+)""$");
            if (!alt.Success || label == null) throw new IOException(failed);
            enumerated = true;
            string id = alt.Groups[1].Value;
            if (type != "audio" && IsSelection(id) &&
                (type != "none" || id.Contains("860BB310", StringComparison.OrdinalIgnoreCase)))
                devices.TryAdd(id, label);
            label = null;
        }
        if (!enumerated || label != null) throw new IOException(failed);
        return devices;
    }

    internal static async Task<Dictionary<string, string>> WindowsList(string encoder, CancellationToken token = default)
    {
        const string failed = "摄像头列表读取失败，请刷新设备后重试。";
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            ArgumentList = { "-nostdin", "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }
        };
        try
        {
            using var process = Process.Start(info);
            if (process == null) throw new IOException(failed);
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
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        { throw new IOException(failed, e); }
    }

    internal static async Task<Dictionary<string, string>> MacList(string helper)
    {
        const string failed = "摄像头列表读取失败，请刷新设备后重试。";
        if (!File.Exists(helper)) throw new IOException("画中画组件不可用，请先修复组件。");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(helper) {
                RedirectStandardOutput = true, UseShellExecute = false,
                StandardOutputEncoding = System.Text.Encoding.UTF8, ArgumentList = { "--list" }
            }) ?? throw new IOException(failed);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                var read = process.StandardOutput.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                var payload = await read;
                if (process.ExitCode == 7) throw new IOException("摄像头访问被拒绝，请在系统设置中允许后刷新设备。");
                if (process.ExitCode == 8) throw new IOException("系统限制了摄像头访问，可关闭摄像头继续录屏。");
                if (process.ExitCode != 0) throw new IOException(failed);
                var names = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(payload);
                if (names == null || names.Any(pair => !IsSelection(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)))
                    throw new IOException(failed);
                return names.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary();
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or
            OperationCanceledException or System.Text.Json.JsonException)
        { throw new IOException(failed, e); }
    }

    private static bool Present(string path)
    {
        try
        {
            if (!IsSelection(path) || File.ResolveLinkTarget(path, true) is not { } target ||
                !Regex.IsMatch(target.FullName, @"^/dev/video[0-9]+\z")) return false;
            // Exists also returns false on access errors. Preserve a failed
            // lookup as such instead of presenting it as an unplugged camera.
            _ = File.GetAttributes(target.FullName);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    internal static string[] List() => Enabled ? LinuxList("/dev/v4l/by-id") : [];

    internal sealed class MissingStableIdException : IOException
    {
        internal const string Notice = "视频设备缺少稳定标识，请重试。";
        internal MissingStableIdException() : base(Notice) { }
    }

    internal static string[] LinuxChoices() => Enabled ? LinuxChoices("/dev/v4l/by-id","/dev") : [];

    internal static string[] LinuxChoices(string directory,string deviceDirectory)
    {
        var stable = LinuxList(directory);
        if (stable.Length != 0) return stable;
        // A numbered node can be reassigned or provide only metadata. Use
        // its name to explain an empty list, never as an input or fallback.
        bool hasVideoNode;
        try
        {
            hasVideoNode = Directory.EnumerateFiles(deviceDirectory,"video*")
                .Any(path => Regex.IsMatch(Path.GetFileName(path), @"^video[0-9]+\z"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("摄像头列表读取失败，请刷新设备后重试。", ex); }
        if (hasVideoNode) throw new MissingStableIdException();
        return stable;
    }

    internal static string[] LinuxList(string directory)
    {
        try
        {
            // Never choose /dev/video0 or another default on behalf of the user.
            return Directory.GetFiles(directory, "*-video-index0")
                .Where(Present)
                .Order(StringComparer.Ordinal).ToArray();
        }
        // udev can remove by-id along with the last device. A read failure,
        // in contrast, must leave the previous list intact for a retry.
        catch (DirectoryNotFoundException) when (!File.Exists(directory)) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException("摄像头列表读取失败，请刷新设备后重试。", ex); }
    }
}
