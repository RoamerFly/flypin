using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FlyPin.Core;

public static class VideoExport
{
    public static async Task ExportAsync(string ffmpeg, string input, string output,
        double startSeconds, double? endSeconds, double speed, bool mute, int? width,
        bool preferHardware, CancellationToken cancel, bool clock = false, bool progress = false,
        double? durationSeconds = null, bool preserveFrameTimes = false)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(ffmpeg) || !Path.IsPathFullyQualified(input) ||
            !Path.IsPathFullyQualified(output)) throw new ArgumentException("请使用完整文件路径。");
        if (!File.Exists(ffmpeg)) throw new IOException("缺少 FFmpeg，请先修复录屏组件。");
        string source = Path.GetExtension(input).ToLowerInvariant();
        if (!File.Exists(input) || source is not (".mp4" or ".webm"))
            throw new IOException("请选择本机 MP4 或 WebM 录屏。");
        bool webm = source == ".webm";
        if (!double.IsFinite(startSeconds) || startSeconds < 0 ||
            endSeconds is double end && (!double.IsFinite(end) || end <= startSeconds))
            throw new ArgumentException("结束时间必须晚于开始时间。");
        if (!double.IsFinite(speed) || speed is < 0.25 or > 4)
            throw new ArgumentException("速度范围为 0.25 到 4 倍。");
        double clipSeconds = ((endSeconds ?? durationSeconds ?? 0) - startSeconds) / speed;
        if (progress && (!double.IsFinite(clipSeconds) || clipSeconds < .000001))
            throw new ArgumentException("添加进度条需要有效时长，请等候预览完成或填写结束时间。");
        if (width is < 2 or > 8192) throw new ArgumentException("输出宽度范围为 2 到 8192 像素。");
        string extension = Path.GetExtension(output).ToLowerInvariant();
        if (extension is not (".mp4" or ".gif" or ".webp")) throw new ArgumentException("请选择 MP4、GIF 或 WebP。");
        string? folder = Path.GetDirectoryName(output);
        if (!Directory.Exists(folder)) throw new IOException("输出目录不存在。");
        if (Path.Exists(output) || new FileInfo(output).LinkTarget != null)
            throw new IOException("目标文件已存在，请另选文件名。");

        string temp = Path.Combine(folder, ".flypin-export-" + Guid.NewGuid().ToString("N") + extension);
        try
        {
            foreach (var encoder in Encoders(extension, preferHardware))
            {
                cancel.ThrowIfCancellationRequested();
                var info = new ProcessStartInfo(ffmpeg) {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
                };
                void Add(params string[] args)
                {
                    foreach (var argument in args) info.ArgumentList.Add(argument);
                }
                Add("-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-xerror",
                    "-abort_on", "empty_output+empty_output_stream", "-protocol_whitelist", "file",
                    "-f", webm ? "matroska" : "mov");
                // MediaRecorder can omit both the seek index and duration.
                // Decode WebM sequentially, trimming on the original timeline
                // before either stream is retimed. Keep fast seeking for MP4.
                string trim = "";
                double? length = endSeconds - startSeconds;
                if (webm)
                    trim = "trim=start=" + Number(startSeconds) +
                        (endSeconds.HasValue ? ":end=" + Number(endSeconds.Value) : "") + ",";
                else
                {
                    if (startSeconds > 0) Add("-ss", Number(startSeconds));
                    if (length.HasValue) Add("-t", Number(length.Value));
                }
                Add("-i", input, "-map_metadata", "-1", "-map_chapters", "-1");

                string rate = Number(speed);
                string fps = extension != ".mp4" ? "20" : webm
                    ? $"'if(gt(source_fps,0),min(60,max(1,source_fps*{rate})),30)'"
                    : $"'min(60,max(1,source_fps*{rate}))'";
                // For indexed VFR clips, forcing an average fps can drop a short
                // frame or insert duplicates before the next actual timestamp.
                // The progress overlay and animated formats have a fixed cadence.
                bool variable = preserveFrameTimes && extension == ".mp4" && !progress;
                string filters = trim + $"settb=AVTB,setpts=(PTS-STARTPTS)/{rate}";
                if (!variable) filters += $",fps={fps}:eof_action=pass";
                if (width.HasValue) filters += $",scale={width.Value}:-2:flags=lanczos,setsar=1";
                if (extension == ".mp4") filters += ",pad=ceil(iw/2)*2:ceil(ih/2)*2";
                filters += Decorations(clock, progress, clipSeconds);
                if (extension == ".gif")
                {
                    Add("-filter_complex", "[0:V:0]" + filters + ",split[a][b];" +
                        "[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1[v]", "-map", "[v]");
                }
                else if (progress) Add("-filter_complex", "[0:V:0]" + filters + "[v]", "-map", "[v]");
                else Add("-map", "0:V:0", "-vf", filters);
                if (extension == ".mp4" && !mute)
                {
                    // Chain two pitch-preserving stages outside the 0.5–2
                    // interval. A single faster stage skips audio samples.
                    string audio = (webm ? "a" + trim : "") + "asetpts=PTS-STARTPTS" + (speed switch
                    {
                        1 => "",
                        < .5 => ",atempo=0.5,atempo=" + Number(speed * 2),
                        > 2 => ",atempo=2,atempo=" + Number(speed / 2),
                        _ => ",atempo=" + rate
                    });
                    Add("-map", "0:a:0?", "-af", audio + ",apad", "-shortest", "-c:a", "aac", "-b:a", "160k");
                }
                else Add("-an");
                Add("-c:v", encoder);
                if (extension == ".mp4")
                {
                    if (variable) Add("-fps_mode:v", "vfr", "-enc_time_base:v", "1:1000000");
                    Add("-pix_fmt", "yuv420p", "-movflags", "+faststart");
                    if (encoder == "libx264") Add("-preset", "veryfast", "-crf", "18");
                    else if (encoder == "h264_nvenc") Add("-preset", "p3", "-cq", "20");
                    else if (encoder == "h264_qsv") Add("-global_quality", "20");
                    else Add("-b:v", "6M");
                }
                else
                {
                    if (extension == ".webp") Add("-quality", "82");
                    Add("-loop", "0");
                }
                if (length.HasValue) Add("-t", Number(length.Value / speed));
                Add(temp);
                if (await Encode(info, cancel).ConfigureAwait(false) &&
                    new FileInfo(temp) is { Exists: true, Length: > 0 })
                {
                    cancel.ThrowIfCancellationRequested();
                    File.Move(temp, output, overwrite: false);
                    return;
                }
                File.Delete(temp);
            }
            throw new IOException("无法导出片段，请检查录屏、起止时间和目标目录剩余空间。");
        }
        finally { File.Delete(temp); }
    }

    private static string Number(double n) => n.ToString("0.########", CultureInfo.InvariantCulture);

    internal static string Decorations(bool clock, bool progress, double clipSeconds, int previewFrame = 0)
    {
        string filters = clock ? ClockFilters() : "";
        if (!progress) return filters;
        // fps sets a one-frame time base. Evaluate the bar at each
        // frame's end, then restore the original zero-based PTS. A single
        // preview frame may start partway through the retained range.
        string next = (previewFrame + 1L).ToString(CultureInfo.InvariantCulture);
        return filters + ",setpts=PTS-STARTPTS+" + next + ",split[base][strip];" +
            "[strip]crop=iw:'min(ih,clip(2*floor(ih/140),2,8))'," +
            "drawbox=c=0x67edb4:t=fill[mint];" +
            $"[base][mint]overlay=x='-w+w*min(1,t/{Number(clipSeconds)})':y=H-h:shortest=1," +
            "setpts=PTS-STARTPTS";
    }

    // Portable HH:MM:SS.mmm display. Each segment has a ten-bit mask of
    // digits that use it. No font files, drawtext, or per-frame assets.
    private static string ClockFilters()
    {
        var filters = new StringBuilder();
        const string unit = "clip(floor(min(iw/60,ih/65)),1,4)";
        void Box(int x, int y, int w, int h, string? when = null)
        {
            filters.Append($",drawbox=x='4+{x}*{unit}':y='4+{y}*{unit}':w='{w}*{unit}':h='{h}*{unit}':t=fill");
            filters.Append(when == null ? ":c=black@0.65" : ":c=white");
            if (when is { Length: > 0 }) filters.Append($":enable='{when}'");
        }
        (int X, int Y, int W, int H, string Digits)[] segments =
        [
            (0, 0, 4, 1, "02356789"), (0, 3, 4, 1, "2345689"), (0, 6, 4, 1, "0235689"),
            (0, 0, 1, 4, "045689"), (3, 0, 1, 4, "01234789"),
            (0, 3, 1, 4, "0268"),   (3, 3, 1, 4, "013456789")
        ];
        void Digit(int x, string position, int radix = 10)
        {
            foreach (var s in segments)
            {
                int mask = 0;
                foreach (char digit in s.Digits) mask |= 1 << (digit - '0');
                Box(x + s.X, 2 + s.Y, s.W, s.H,
                    $"bitand({mask},pow(2,mod(floor({position}+0.000000001),{radix})))");
            }
        }

        Box(0, 0, 54, 11);
        Digit(2, "t/36000"); Digit(7, "t/3600");
        Digit(14, "t/600", 6); Digit(19, "t/60");
        Digit(26, "t/10", 6); Digit(31, "t");
        Digit(38, "t*10"); Digit(43, "t*100"); Digit(48, "t*1000");
        Box(12, 4, 1, 1, ""); Box(12, 7, 1, 1, "");
        Box(24, 4, 1, 1, ""); Box(24, 7, 1, 1, "");
        Box(36, 8, 1, 1, "");
        return filters.ToString();
    }

    private static IEnumerable<string> Encoders(string extension, bool hardware)
    {
        if (extension == ".gif") { yield return "gif"; yield break; }
        if (extension == ".webp") { yield return "libwebp_anim"; yield break; }
        if (hardware)
        {
            if (OperatingSystem.IsMacOS()) yield return "h264_videotoolbox";
            else
            {
                yield return "h264_nvenc";
                yield return "h264_qsv";
                if (OperatingSystem.IsWindows()) yield return "h264_amf";
            }
        }
        yield return "libx264";
    }

    internal static async Task<bool> Encode(ProcessStartInfo info, CancellationToken token)
    {
        using var worker = new Process { StartInfo = info };
        try
        {
            if (!worker.Start()) throw new IOException("无法启动录屏编码器。");
        }
        catch (Win32Exception e) { throw new IOException("无法启动录屏编码器，请检查 FFmpeg 组件。", e); }
        // Drain diagnostics without retaining user paths or allowing malformed
        // inputs to accumulate an unbounded error log.
        var errors = worker.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await worker.WaitForExitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (!worker.HasExited)
            {
                try { worker.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (worker.HasExited) { }
                await worker.WaitForExitAsync().ConfigureAwait(false);
            }
            await errors.ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        return worker.ExitCode == 0;
    }
}
