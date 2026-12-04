using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Text;

internal sealed class ScreenRecorder : IDisposable
{
    readonly string finalPath, temp;
    readonly Process process;
    readonly List<AudioTrack> audio = new List<AudioTrack>();
    readonly StringBuilder log = new StringBuilder();
    bool started;
    DateTime videoStartUtc;
    internal string VideoEncoder { get; private set; }
    public int Frames { get; private set; }
    public bool Exited
    {
        get {
            return process.HasExited;
        }
    }

    internal static string VideoOutput(Rectangle area, string ext, bool camera, int corner, string h264 = "libx264")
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
            codec = "-c:v ffv1 -level 3 -g 12 -r 12 -fps_mode cfr";
            break;
        case ".mp4":
            filter += "pad=ceil(iw/2)*2:ceil(ih/2)*2";
            codec = EncoderArguments(h264) + " -pix_fmt yuv420p -movflags +faststart";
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
            return "-c:v libx264 -preset ultrafast -crf 18";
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
        if (ext != ".mp4" && ext != ".mkv" && (options.SystemAudio || options.Microphone))
            throw new ArgumentException("声音需要 MP4 格式。");
        finalPath = Path.GetFullPath(output);
        temp = Path.Combine(Path.GetDirectoryName(finalPath), ".flypin-" + Guid.NewGuid().ToString("N") + ext);
        string args = string.Format(
            "-progress pipe:1 -nostats -loglevel info -probesize 32 -thread_queue_size 128 -f gdigrab -framerate 12 " +
                "-draw_mouse 1 -offset_x {0} -offset_y {1} -video_size {2}x{3} -i desktop",
            area.X, area.Y, area.Width, area.Height);
        bool camera = !String.IsNullOrEmpty(options.Camera);
        if (camera)
        {
            if (options.Camera.Contains("\""))
                throw new ArgumentException("设备名称无效。");
            args += " -thread_queue_size 128 -rtbufsize 128M -f dshow -i \"video=" + options.Camera + "\"";
        }
        VideoEncoder = options.Quick && ext == ".mp4" ? QuickEncoder(area) : "libx264";
        args += VideoOutput(area, ext, camera, options.Corner, VideoEncoder) + " \"" + temp + "\"";
        process = new Process { StartInfo = Encoder(args) };
        process.StartInfo.RedirectStandardOutput = true;
        process.OutputDataReceived += (sender, e) =>
        {
            int count;
            if (e.Data != null && e.Data.StartsWith("frame=", StringComparison.Ordinal) &&
                int.TryParse(e.Data.Substring(6), out count))
                Frames = count;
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
        foreach (var track in audio)
            track.Finish();
        if (!process.WaitForExit(20000))
            throw new TimeoutException("编码器未及时完成。");
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(temp) || new FileInfo(temp).Length < 32)
            lock (log) throw new IOException("录制失败，原文件已保留。\n" + log);
        if (audio.Count == 0)
        {
            Publish(temp);
            return;
        }
        string mixed = Path.Combine(Path.GetDirectoryName(finalPath),
                                    ".flypin-" + Guid.NewGuid().ToString("N") + Path.GetExtension(finalPath));
        try
        {
            var args = new StringBuilder("-i \"").Append(temp).Append("\"");
            foreach (var track in audio)
                args.Append(" -ss ")
                    .Append(Math.Max(0, (videoStartUtc - track.StartUtc).TotalSeconds)
                                .ToString("F6", CultureInfo.InvariantCulture))
                    .Append(" -i \"")
                    .Append(track.PathName)
                    .Append("\"");
            string filter = audio.Count == 1 ? "[1:a]apad[a]" : "[1:a][2:a]amix=inputs=2:duration=longest,apad[a]";
            args.Append(" -filter_complex \"")
                .Append(filter)
                .Append("\" -map 0:v -map \"[a]\" -c:v copy -shortest ")
                .Append(Path.GetExtension(finalPath) == ".mkv" ? "-c:a pcm_s16le -ar 48000 -ac 2 \""
                                                               : "-c:a aac -b:a 160k -movflags +faststart \"")
                .Append(mixed)
                .Append("\"");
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
