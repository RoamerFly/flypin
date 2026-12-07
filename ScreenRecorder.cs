using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;

internal sealed class ScreenRecorder : IDisposable
{
    readonly string finalPath, temp;
    readonly Process process;
    readonly List<AudioTrack> audio = new List<AudioTrack>();
    readonly StringBuilder log = new StringBuilder();
    bool started;
    readonly bool hasCamera, expectsAudio, mp4;
    readonly Stopwatch progressClock = new Stopwatch();
    long lastFrameAt;
    internal bool RecoveredInput { get; private set; }
    internal string InterruptedInput
    {
        get
        {
            if (audio.Any(track => track.Interrupted)) return "音频设备";
            if (Exited) return hasCamera ? "摄像头或编码器" : "编码器";
            if (hasCamera && progressClock.ElapsedMilliseconds - System.Threading.Interlocked.Read(ref lastFrameAt) > 12000)
                return "摄像头画面";
            return null;
        }
    }
    DateTime videoStartUtc;
    internal string VideoEncoder { get; private set; }
    volatile int frames;
    public int Frames { get { return frames; } }
    public bool Exited
    {
        get {
            return process.HasExited;
        }
    }

    internal static string VideoOutput(Rectangle area, string ext, bool camera, int corner, string h264 = "libx264",
                                       bool fragmented = false)
    {
        string filter = "";
        if (camera)
        {
            int w = Math.Max(2, area.Width / 4 / 2 * 2), h = Math.Max(2, area.Height / 4 / 2 * 2);
            string x = corner == 1 || corner == 3 ? "0" : "W-w";
            string y = corner < 2 ? "H-h" : "0";
            filter = "[1:v]setpts=PTS-STARTPTS,scale=" + w + ":" + h +
                     (":force_original_aspect_ratio=decrease,setsar=1[pip];[0:v]setpts=PTS-STARTPTS[screen];[screen][" +
                      "pip]overlay=") +
                     x + ":" + y + ",";
        }
        else
            filter = "[0:v]";
        string codec;
        switch (ext)
        {
        case ".mkv":
            filter += "format=bgr0";
            codec = "-c:v ffv1 -level 3 -g 12 -r 12 -fps_mode cfr -cluster_time_limit 1000 -flush_packets 1";
            break;
        case ".mp4":
            filter += "pad=ceil(iw/2)*2:ceil(ih/2)*2";
            codec = EncoderArguments(h264) + " -pix_fmt yuv420p " +
                (fragmented ? "-g 12 -flush_packets 1 -movflags +empty_moov+default_base_moof+frag_keyframe" : "-movflags +faststart");
            break;
        case ".gif":
            filter += "split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1";
            codec = "-loop 0";
            break;
        case ".webp":
            filter += "null";
            codec = "-c:v libwebp_anim -quality 80 -loop 0";
            break;
        default:
            throw new ArgumentException("选择 MP4、GIF 或 WebP 格式。");
        }
        return " -filter_complex \"" + filter + "[v]\" -map \"[v]\" -an " + codec;
    }

    static string EncoderArguments(string encoder)
    {
        switch (encoder)
        {
        case "h264_nvenc":
            return "-c:v h264_nvenc -preset p3 -cq 20";
        case "h264_qsv":
            return "-c:v h264_qsv -preset veryfast -global_quality 20";
        case "h264_amf":
            return "-c:v h264_amf -quality speed -rc cqp -qp_i 20 -qp_p 22";
        default:
            return "-c:v libx264 -preset ultrafast -tune zerolatency -crf 18";
        }
    }
    static string QuickEncoder(Rectangle area)
    {
        string size = ((area.Width + 1) / 2 * 2) + "x" + ((area.Height + 1) / 2 * 2);
        foreach (string id in new[] { "h264_nvenc", "h264_qsv", "h264_amf" })
        {
            using (var probe = Process.Start(Encoder("-nostdin -f lavfi -i color=s=" + size +
                                                     ":r=12 -frames:v 2 -pix_fmt yuv420p " + EncoderArguments(id) +
                                                     " -f null -")))
            {
                probe.BeginErrorReadLine();
                if (!probe.WaitForExit(5000))
                {
                    probe.Kill();
                    probe.WaitForExit();
                    continue;
                }
                if (probe.ExitCode == 0)
                    return id;
            }
        }
        return "libx264";
    }

    static ProcessStartInfo Encoder(string args)
    {
        var info = new ProcessStartInfo(Portable.Tool("ffmpeg"), "-hide_banner -loglevel error " + args) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        Portable.ConfigureProcess(info);
        return info;
    }

    public ScreenRecorder(Rectangle area, string output, RecordingOptions options = null)
    {
        if (area.Width < 2 || area.Height < 2 || !Desktop.VisibleArea(area))
            throw new ArgumentException("录制区域超出可见屏幕。");
        options = options ?? new RecordingOptions();
        string ext = Path.GetExtension(output).ToLowerInvariant();
        expectsAudio = options.SystemAudio || options.Microphone;
        mp4 = ext == ".mp4";
        if (ext != ".mp4" && ext != ".mkv" && (options.SystemAudio || options.Microphone))
            throw new ArgumentException("声音需要 MP4 格式。");
        finalPath = Path.GetFullPath(output);
        temp = Path.Combine(Path.GetDirectoryName(finalPath), ".flypin-" + Guid.NewGuid().ToString("N") + ext);
        string args = string.Format(
            "-progress pipe:1 -nostats -loglevel info -probesize 32 -thread_queue_size 128 -f gdigrab -framerate 12 " +
                "-draw_mouse 1 -offset_x {0} -offset_y {1} -video_size {2}x{3} -i desktop",
            area.X, area.Y, area.Width, area.Height);
        hasCamera = !String.IsNullOrEmpty(options.Camera);
        if (hasCamera)
        {
            if (options.Camera.Contains("\""))
                throw new ArgumentException("设备名称无效。");
            args += " -filter_complex_threads 2 -thread_queue_size 128 -probesize 32 -rtbufsize 128M " +
                    "-f dshow -use_video_device_timestamps false -i \"video=" +
                    options.Camera + "\"";
        }
        VideoEncoder = options.Quick && ext == ".mp4" ? QuickEncoder(area) : "libx264";
        args += VideoOutput(area, ext, hasCamera, options.Corner, VideoEncoder, mp4) + " \"" + temp + "\"";
        process = new Process { StartInfo = Encoder(args) };
        process.StartInfo.RedirectStandardOutput = true;
        process.OutputDataReceived += (sender, e) =>
        {
            int count;
            if (e.Data != null && e.Data.StartsWith("frame=", StringComparison.Ordinal) &&
                int.TryParse(e.Data.Substring(6), out count))
            {
                if (count > Frames) System.Threading.Interlocked.Exchange(ref lastFrameAt, progressClock.ElapsedMilliseconds);
                frames = count;
            }
        };
        bool desktopHeader = false;
        process.ErrorDataReceived += (s, e) =>
        {
            if (e.Data == null)
                return;
            if (e.Data.StartsWith("Input #"))
                desktopHeader = e.Data.StartsWith("Input #0, gdigrab");
            if (desktopHeader && e.Data.Contains("start: "))
            {
                int from = e.Data.IndexOf("start: ", StringComparison.Ordinal) + 7;
                int end = e.Data.IndexOf(',', from);
                double stamp;
                if (end > from &&
                    double.TryParse(e.Data.Substring(from, end - from), NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out stamp) &&
                    stamp > 1000000000 && stamp < 10000000000)
                    videoStartUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(stamp);
                desktopHeader = false;
            }
            lock (log)
            {
                log.AppendLine(e.Data);
                if (log.Length > 6000)
                    log.Remove(0, log.Length - 5000);
            }
        };
        try
        {
            if (options.SystemAudio)
                audio.Add(AudioTrack.Open(true, options.SystemAudioId));
            if (options.Microphone)
                audio.Add(AudioTrack.Open(false, options.MicrophoneId));
            videoStartUtc = DateTime.UtcNow;
            progressClock.Start();
            process.Start();
            started = true;
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void Publish(string source)
    {
        if (File.Exists(finalPath))
            File.Replace(source, finalPath, null);
        else
            File.Move(source, finalPath);
    }

    public void Finish()
    {
        RecoveredInput = InterruptedInput != null;
        if (!Exited)
        {
            try
            {
                process.StandardInput.WriteLine("q");
                process.StandardInput.Flush();
            }
            catch (IOException)
            {
            }
        }
        var tracks = new List<AudioTrack>();
        foreach (var track in audio)
        {
            try { track.Finish(); }
            catch (IOException) { RecoveredInput = true; }
            if (track.HasSamples) tracks.Add(track);
            else RecoveredInput = true;
        }
        if (!process.WaitForExit(RecoveredInput ? 4500 : 20000))
        {
            if (!RecoveredInput) throw new TimeoutException("编码器未及时完成。");
            try { process.Kill(); }
            catch (InvalidOperationException) { if (!process.HasExited) throw; }
            if (!process.WaitForExit(5000)) throw new TimeoutException("无法结束已中断的录制。");
        }
        process.WaitForExit();
        if (!File.Exists(temp) || new FileInfo(temp).Length < 32)
            lock (log) throw new IOException("录制失败，原文件已保留。\n" + log);
        if (process.ExitCode != 0)
        {
            int usable = ReadableFrames(temp);
            if (usable == 0) lock (log) throw new IOException("录制中断，当前片段没有可恢复的画面。\n" + log);
            frames = usable;
            RecoveredInput = true;
        }
        if (!expectsAudio && !mp4 && !RecoveredInput)
        {
            Publish(temp);
            return;
        }
        string mixed = Path.Combine(Path.GetDirectoryName(finalPath),
                                    ".flypin-" + Guid.NewGuid().ToString("N") + Path.GetExtension(finalPath));
        try
        {
            var args = new StringBuilder("-i \"").Append(temp).Append("\"");
            foreach (var track in tracks)
                args.Append(" -ss ")
                    .Append(Math.Max(0, (videoStartUtc - track.StartUtc).TotalSeconds)
                                .ToString("F6", CultureInfo.InvariantCulture))
                    .Append(" -i \"")
                    .Append(track.PathName)
                    .Append("\"");
            args.Append(" -map 0:v -c:v copy");
            if (expectsAudio)
            {
                string filter = tracks.Count == 0 ? "anullsrc=r=48000:cl=stereo[a]"
                    : tracks.Count == 1 ? "[1:a]apad[a]" : "[1:a][2:a]amix=inputs=2:duration=longest,apad[a]";
                args.Append(" -filter_complex \"").Append(filter).Append("\" -map \"[a]\" -shortest ")
                    .Append(mp4 ? "-c:a aac -b:a 160k " : "-c:a pcm_s16le -ar 48000 -ac 2 ");
            }
            if (mp4) args.Append(" -movflags +faststart");
            args.Append(" \"").Append(mixed).Append("\"");
            using (var mux = Process.Start(Encoder(args.ToString())))
            {
                var error = mux.StandardError.ReadToEndAsync();
                mux.WaitForExit();
                if (mux.ExitCode != 0)
                    throw new IOException("音视频合成失败。\n" + error.Result);
            }
            Publish(mixed);
        }
        finally
        {
            if (File.Exists(mixed))
                File.Delete(mixed);
        }
    }

    static int ReadableFrames(string path)
    {
        var info = Encoder("-nostdin -i \"" + path + "\" -map 0:v:0 -an -progress pipe:1 -nostats -f null NUL");
        info.RedirectStandardOutput = true;
        using (var scan = Process.Start(info))
        {
            var read = scan.StandardOutput.ReadToEndAsync();
            var error = scan.StandardError.ReadToEndAsync();
            if (!scan.WaitForExit(20000))
            {
                scan.Kill();
                scan.WaitForExit();
                return 0;
            }
            if (scan.ExitCode != 0) return 0;
            int result = 0;
            foreach (var line in read.GetAwaiter().GetResult().Split('\n'))
            {
                int value;
                if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.Substring(6), out value))
                    result = value;
            }
            error.GetAwaiter().GetResult();
            return result;
        }
    }

    public void Dispose()
    {
        try
        {
            if (started && !Exited)
            {
                process.Kill();
                process.WaitForExit();
            }
        }
        finally
        {
            process.Dispose();
            foreach (var track in audio)
                track.Dispose();
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
