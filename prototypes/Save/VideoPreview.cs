using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FlyPin.Desktop;

// The window owns Bitmap and must dispose it when replacing a preview.
internal sealed record VideoPreview(double DurationSeconds, Bitmap Bitmap, double? FrameRate,
    VideoFrameTimes? Frames = null)
{
    private const int Width = 800, Height = 450, Stride = Width * 4;
    private static readonly Regex Duration = new(
        @"^  Duration: ([0-9]{1,9}):([0-5][0-9]):([0-5][0-9](?:\.[0-9]+)?),",
        RegexOptions.CultureInvariant);
    private static readonly Regex Rate = new(@",\s+([0-9]+(?:\.[0-9]+)?) fps(?:,|\s|$)",
        RegexOptions.CultureInvariant);

    // FFmpeg prints the container duration on stderr. Drain all diagnostics
    // concurrently with stdout without retaining arbitrary movie metadata.
    internal static async Task<(double Seconds, double? Fps)> ReadTiming(Stream stream, CancellationToken token,
        bool progress = false)
    {
        var buffer = new byte[4096];
        var prefix = new byte[1024];
        int length = 0;
        double seconds = 0;
        double? fps = null;
        bool output = false;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            if (output) continue;
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (length < prefix.Length) prefix[length++] = buffer[i];
                    continue;
                }
                var line = Encoding.ASCII.GetString(prefix, 0, length);
                length = 0;
                if (progress)
                {
                    const string field = "out_time_us=";
                    if (line.StartsWith(field, StringComparison.Ordinal) &&
                        long.TryParse(line.AsSpan(field.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us))
                        seconds = Math.Max(seconds, us / 1_000_000d);
                    continue;
                }
                // The output stream reports the preview format. Only inspect
                // the source video that -map 0:V:0 selects, excluding cover art.
                if (line.StartsWith("Output #", StringComparison.Ordinal))
                {
                    output = true;
                    break;
                }
                if (line.TrimStart().StartsWith("Stream #0:", StringComparison.Ordinal) &&
                    line.Contains(": Video: ", StringComparison.Ordinal) && !line.Contains("(attached pic)"))
                {
                    var rate = Rate.Match(line);
                    if (rate.Success && double.TryParse(rate.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out double value) && value is >= 1 and <= 240)
                        fps = value;
                    output = true;
                    break;
                }
                var match = Duration.Match(line);
                if (!match.Success) continue;
                double Number(int n) => double.Parse(match.Groups[n].Value, CultureInfo.InvariantCulture);
                seconds = Number(1) * 3600 + Number(2) * 60 + Number(3);
            }
        }
        return (seconds, fps);
    }

    private static async Task<byte[]> ReadFrame(Stream stream, CancellationToken token)
    {
        var pixels = new byte[Stride * Height];
        await stream.ReadExactlyAsync(pixels, token).ConfigureAwait(false);
        // Keep draining even if the tool unexpectedly writes another frame.
        await stream.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
        return pixels;
    }

    internal static void Stop(Process child)
    {
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
    }

    // MediaRecorder WebM can lack both Duration and Cues. Packet-copy to the
    // null muxer once, using the final progress timestamp without re-encoding.
    private static async Task<double> EstimateWebm(string tool, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(tool) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = {
                "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error",
                "-max_alloc", "268435456", "-progress", "pipe:1",
                "-protocol_whitelist", "file", "-f", "matroska", "-i", path,
                "-map", "0:V:0", "-c", "copy", "-f", "null", "-"
            }
        };
        start.Environment.Remove("FFREPORT");
        using var child = new Process { StartInfo = start };
        try
        {
            if (!child.Start()) throw new IOException("无法启动视频时长检查。");
        }
        catch (Win32Exception) { throw new IOException("无法启动 FFmpeg，请检查组件与执行权限。"); }
        using var stop = token.Register(() => Stop(child));
        try
        {
            var elapsed = ReadTiming(child.StandardOutput.BaseStream, token, progress: true);
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await Task.WhenAll(elapsed, errors, child.WaitForExitAsync(token)).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (child.ExitCode != 0 || elapsed.Result.Seconds <= 0)
                throw new IOException("无法估算 WebM 录屏时长，请检查文件是否完整。");
            return elapsed.Result.Seconds;
        }
        finally { Stop(child); }
    }

    internal static async Task<VideoPreview> ReadAsync(string path, double seconds, CancellationToken token,
        double? knownDurationSeconds = null, bool sessionClip = false, string? layer = null,
        string? sessionFilters = null)
    {
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new IOException("请选择有效的预览时间。");
        path = Path.GetFullPath(path);
        bool webm = Path.GetExtension(path).Equals(".webm", StringComparison.OrdinalIgnoreCase);
        if ((sessionClip ? !Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)
                : !webm && !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase)) ||
            (OperatingSystem.IsWindows() && path.StartsWith(@"\\")) || !File.Exists(path))
            throw new IOException("请选择可读取的本地 MP4 或 WebM 文件。");
        string tool = Path.Combine(AppContext.BaseDirectory, "env", "bin",
            OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        if (!File.Exists(tool)) throw new IOException("未找到 FFmpeg，请在设置中修复录屏组件。");
        string position = seconds.ToString("0.######", CultureInfo.InvariantCulture);
        // Do not ask an unindexed WebM demuxer to seek. Drop earlier frames
        // before scaling; MP4 continues to use its indexed input seek.
        string trim = webm && seconds > 0 ? $"trim=start={position}," : "";
        var start = new ProcessStartInfo(tool) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = {
                "-hide_banner", "-nostdin", "-nostats", "-loglevel", "info",
                "-max_alloc", "268435456", "-filter_threads", "1",
                "-protocol_whitelist", "file", "-f", webm || sessionClip ? "matroska" : "mov",
                "-threads", "1", "-max_pixels", "33554432"
            }
        };
        if (!webm)
        {
            start.ArgumentList.Add("-ss");
            start.ArgumentList.Add(position);
        }
        start.ArgumentList.Add("-i");
        start.ArgumentList.Add(path);
        string filter = trim + $"scale={Width}:{Height}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
            $"pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2,setsar=1";
        if (sessionClip && (layer != null || sessionFilters != null))
        {
            string source = "[0:v]";
            if (layer != null)
            {
                foreach (var arg in new[] { "-protocol_whitelist", "file", "-f", "png_pipe", "-max_pixels", "33554432",
                    "-i", layer }) start.ArgumentList.Add(arg);
                source += "setpts=PTS-STARTPTS[raw];[raw][1:v]overlay,";
            }
            // Compose ink and export effects before scaling or padding, in
            // the same source coordinates as the finished recording.
            foreach (var arg in new[] { "-filter_complex", source + sessionFilters + filter + "[v]", "-map", "[v]" })
                start.ArgumentList.Add(arg);
        }
        else foreach (var arg in new[] { "-map", "0:V:0", "-vf", filter }) start.ArgumentList.Add(arg);
        foreach (var arg in new[] {
                "-an", "-sn", "-dn", "-frames:v", "1",
                "-threads", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
            }) start.ArgumentList.Add(arg);
        start.Environment.Remove("FFREPORT");
        start.Environment["AV_LOG_FORCE_NOCOLOR"] = "1";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(webm ? 60 : 18));
        using var child = new Process { StartInfo = start };
        try
        {
            if (!child.Start()) throw new IOException("无法启动视频预览。");
        }
        catch (Win32Exception) { throw new IOException("无法启动 FFmpeg，请检查组件与执行权限。"); }
        using var stop = timeout.Token.Register(() => Stop(child));
        try
        {
            var duration = ReadTiming(child.StandardError.BaseStream, timeout.Token);
            var pixels = ReadFrame(child.StandardOutput.BaseStream, timeout.Token);
            await Task.WhenAll(duration, pixels, child.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (child.ExitCode != 0) throw new IOException("无法读取视频画面。");
            // Build one bounded packet index per opened clip. Do not replace
            // its video duration with the container's audio tail on later seeks.
            double? known = knownDurationSeconds is double value && double.IsFinite(value) && value > 0 ? value : null;
            var frames = known.HasValue ? null : await Task.Run(
                () => VideoFrameTimes.TryRead(tool, path, webm, duration.Result.Fps, timeout.Token), timeout.Token);
            token.ThrowIfCancellationRequested();
            double total = known ?? frames?.Duration ?? duration.Result.Seconds;
            if (total <= 0 && webm) total = await EstimateWebm(tool, path, timeout.Token);
            if (total <= 0) throw new IOException("无法读取 MP4 视频时长或画面。");
            var pin = GCHandle.Alloc(pixels.Result, GCHandleType.Pinned);
            try
            {
                var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, pin.AddrOfPinnedObject(),
                    new PixelSize(Width, Height), new Vector(96, 96), Stride);
                return new VideoPreview(total, bitmap, sessionClip ? RecordingExport.Fps : duration.Result.Fps, frames);
            }
            finally { pin.Free(); }
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("视频预览超时，请检查文件或尝试其他时间点。");
        }
        catch (EndOfStreamException) { throw new IOException("未读取到画面，请检查视频文件或选择更早的预览时间。"); }
        finally { Stop(child); }
    }
}
