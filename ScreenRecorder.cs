using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;

internal sealed class ScreenRecorder : IDisposable
{
    readonly string finalPath, temp;
    readonly Process process;
    readonly StringBuilder log = new StringBuilder();
    public bool Exited
    {
        get {
            return process.HasExited;
        }
    }
    public static string Executable(string name)
    {
        return Portable.Tool(name);
    }
    public ScreenRecorder(Rectangle area, string output)
    {
        if (area.Width < 2 || area.Height < 2 || !Desktop.VisibleArea(area))
            throw new ArgumentException("录制区域超出可见屏幕。");
        string ext = Path.GetExtension(output).ToLowerInvariant(), codec;
        switch (ext)
        {
        case ".mp4":
            codec = "-vf pad=ceil(iw/2)*2:ceil(ih/2)*2 -c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p " +
                    "-movflags +faststart";
            break;
        case ".gif":
            codec = "-filter_complex \"split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1\" -loop 0";
            break;
        case ".webp":
            codec = "-c:v libwebp_anim -quality 80 -loop 0";
            break;
        default:
            throw new ArgumentException("选择 MP4、GIF 或 WebP 格式。");
        }
        finalPath = Path.GetFullPath(output);
        temp = Path.Combine(Path.GetDirectoryName(finalPath), ".flypin-" + Guid.NewGuid().ToString("N") + ext);
        string args = string.Format("-hide_banner -loglevel error -f gdigrab -framerate 12 -draw_mouse 1 -offset_x " +
                                    "{0} -offset_y {1} -video_size {2}x{3} -i desktop -an {4} \"{5}\"",
                                    area.X, area.Y, area.Width, area.Height, codec, temp);
        process = new Process { StartInfo = new ProcessStartInfo(Executable("ffmpeg"), args) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        } };
        Portable.ConfigureProcess(process.StartInfo);
        process.ErrorDataReceived += (s, e) =>
        {
            if (e.Data != null)
                lock (log)
                {
                    if (log.Length < 4096)
                        log.AppendLine(e.Data);
                }
        };
        try
        {
            process.Start();
            process.BeginErrorReadLine();
        }
        catch
        {
            process.Dispose();
            throw;
        }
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
        if (!process.WaitForExit(20000))
            throw new TimeoutException("编码器未及时完成。");
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(temp) || new FileInfo(temp).Length < 32)
        {
            lock (log) throw new IOException("录制失败，原文件已保留。\n" + log);
        }
        if (File.Exists(finalPath))
            File.Replace(temp, finalPath, null);
        else
            File.Move(temp, finalPath);
    }
    public void Dispose()
    {
        try
        {
            if (!Exited)
            {
                process.Kill();
                process.WaitForExit();
            }
        }
        finally
        {
            process.Dispose();
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
