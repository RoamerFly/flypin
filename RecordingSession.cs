using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

[Flags]
internal enum RecordingOverlay
{
    None = 0,
    Clock = 1,
    Progress = 2
}

internal sealed class RecordingSession : IDisposable
{
    internal const int Fps = RecordingExport.Fps;
    sealed class Clip
    {
        public string File;
        public int Frames;
    }
    readonly List<Clip> clips = new List<Clip>();
    readonly string folder;
    readonly Rectangle area;
    readonly RecordingOptions options;
    ScreenRecorder live;
    string livePath;
    public int Frames { get; private set; }
    internal string InterruptedInput { get { return live == null ? null : live.InterruptedInput; } }
    internal bool InputCues { get { return options.InputCues; } }
    public bool Active
    {
        get {
            return live != null;
        }
    }
    public int CurrentFrame
    {
        get {
            return Frames + (Active ? live.Frames : 0);
        }
    }
    public RecordingSession(Rectangle bounds, RecordingOptions inputs)
    {
        area = bounds;
        options = inputs;
        folder = Path.Combine(Portable.Temp, "recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
    }
    public void Resume()
    {
        if (Active)
            throw new InvalidOperationException("录制正在进行。");
        livePath = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".mkv");
        live = new ScreenRecorder(area, livePath, options);
    }
    public void Pause()
    {
        if (!Active)
            return;
        using (var current = live)
        {
            live = null;
            current.Finish();
            if (current.Frames < 1)
            {
                File.Delete(livePath);
                throw new IOException("这段录制没有画面。");
            }
            clips.Add(new Clip { File = livePath, Frames = current.Frames });
            Frames = checked(Frames + current.Frames);
        }
    }
    public void Restart()
    {
        Pause();
        Resume();
        foreach (var clip in clips)
            File.Delete(clip.File);
        clips.Clear();
        Frames = 0;
    }

    static string Num(double value)
    {
        return value.ToString("0.########", CultureInfo.InvariantCulture);
    }
    static string Quote(string file)
    {
        return "\"" + file + "\"";
    }

    // Preview and export share cancellation and the portable encoder.
    static void RunEncoder(string args, Stream output, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(Portable.Tool("ffmpeg"), "-hide_banner -nostdin -loglevel error " + args) {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true,
            RedirectStandardOutput = output != null, StandardErrorEncoding = Encoding.UTF8
        };
        Portable.ConfigureProcess(info);
        using (var proc = Process.Start(info)) using (cancel.Register(() =>
                                                                      {
                                                                          try
                                                                          {
                                                                              if (!proc.HasExited)
                                                                                  proc.Kill();
                                                                          }
                                                                          catch (InvalidOperationException)
                                                                          {
                                                                          }
                                                                      }))
        {
            var error = proc.StandardError.ReadToEndAsync();
            if (output != null)
                proc.StandardOutput.BaseStream.CopyTo(output);
            proc.WaitForExit();
            cancel.ThrowIfCancellationRequested();
            if (proc.ExitCode != 0)
                throw new IOException("视频处理失败。\n" + error.GetAwaiter().GetResult());
        }
    }
    string Decorations(RecordingOverlay overlay, int frameCount, double speed, double offset)
    {
        var result = new StringBuilder();
        if ((overlay & RecordingOverlay.Clock) != 0)
        {
            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            string path = font.Replace('\\', '/').Replace(":", "\\:");
            int size = Math.Max(10, Math.Min(32, area.Height / 12));
            result.Append(",drawtext=fontfile='")
                .Append(path)
                .Append("':text='%{pts\\:hms\\:")
                .Append(Num(offset))
                .Append("}':fontsize=")
                .Append(size)
                .Append(":fontcolor=white:box=1:boxcolor=black@0.65:boxborderw=2:x=5:y=5");
        }
        if ((overlay & RecordingOverlay.Progress) != 0)
        {
            int height = Math.Max(2, Math.Min(8, area.Height / 70));
            string rate = Num(Fps * speed);
            result.Append("[base];color=c=0x67edb4:s=")
                .Append(area.Width)
                .Append("x")
                .Append(height)
                .Append(":r=")
                .Append(rate)
                .Append(",format=rgba[bar];[base][bar]overlay=x='-w+w*min(1,((t+")
                .Append(Num(offset))
                .Append(")*")
                .Append(rate)
                .Append("+1)/")
                .Append(frameCount)
                .Append(")':y=H-h:format=auto:shortest=1");
        }
        return result.ToString();
    }
    public Bitmap Preview(int frame, CancellationToken cancel, RecordingOverlay overlay = RecordingOverlay.None,
                          int first = 0, int end = -1, double speed = 1)
    {
        if (Active || frame < 0 || frame >= Frames)
            throw new ArgumentOutOfRangeException("frame");
        string decor =
            Decorations(overlay, end < 0 ? Frames : end - first, speed, Math.Max(0, frame - first) / (Fps * speed));
        foreach (var clip in clips)
        {
            if (frame >= clip.Frames)
            {
                frame -= clip.Frames;
                continue;
            }
            using (var data = new MemoryStream())
            {
                RunEncoder(
                    "-ss " + Num(Math.Max(0, frame - 0.25) / Fps) + " -i " + Quote(clip.File) + " -filter_complex " +
                        Quote("[0:v]setpts=PTS-STARTPTS" + decor +
                              ",scale='min(640,iw)':'min(340,ih)':force_original_aspect_ratio=decrease[preview]") +
                        " -map \"[preview]\" -frames:v 1 -f image2pipe -c:v png pipe:1",
                    data, cancel);
                data.Position = 0;
                using (var image = new Bitmap(data)) return new Bitmap(image);
            }
        }
        throw new InvalidOperationException("无法定位预览帧。");
    }
    public void Export(string file, int first, int end, double speed, CancellationToken cancel,
                       RecordingOverlay overlay = RecordingOverlay.None)
    {
        if (Active || first < 0 || end <= first || end > Frames || double.IsNaN(speed) || speed < 0.25 || speed > 4)
            throw new ArgumentException("请选择有效的帧范围和速度。");
        string ext = Path.GetExtension(file).ToLowerInvariant();
        string manifest = Path.Combine(folder, "clips.ffconcat");
        var list = new StringBuilder("ffconcat version 1.0\n");
        foreach (var clip in clips)
            list.Append("file ")
                .Append(Path.GetFileName(clip.File))
                .Append("\nduration ")
                .Append(Num(clip.Frames / (double)Fps))
                .Append('\n');
        File.WriteAllText(manifest, list.ToString(), new UTF8Encoding(false));
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)),
                                   ".flypin-" + Guid.NewGuid().ToString("N") + ext);
        // The bundled Windows FFmpeg 8.1.1 supports setpts:strip_fps.
        string args = RecordingExport.Arguments(manifest, temp, first, end, speed,
            options.Microphone || options.SystemAudio, Decorations(overlay, end - first, speed, 0), true);
        try
        {
            RunEncoder(args, null, cancel);
            if (!File.Exists(temp) || new FileInfo(temp).Length < 32)
                throw new IOException("编码器没有生成文件。");
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(file))
                File.Replace(temp, file, null);
            else
                File.Move(temp, file);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
    public void Dispose()
    {
        if (live != null)
            live.Dispose();
        foreach (var clip in clips)
            if (File.Exists(clip.File))
                File.Delete(clip.File);
        if (livePath != null && File.Exists(livePath))
            File.Delete(livePath);
        string manifest = Path.Combine(folder, "clips.ffconcat");
        if (File.Exists(manifest))
            File.Delete(manifest);
        Directory.Delete(folder);
    }
}
