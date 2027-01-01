using System.Diagnostics;
using FlyPin.Core;

internal static class VideoDecorationChecks
{
    internal static void Run()
    {
        string? ffmpeg = Environment.GetEnvironmentVariable("FLYPIN_FFMPEG");
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            Console.WriteLine("SKIP video clock and progress (set FLYPIN_FFMPEG)");
            return;
        }
        var folder = Directory.CreateTempSubdirectory("FlyPin 计时-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            byte[] RunFfmpeg(params string[] args)
            {
                var info = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    ArgumentList = { "-nostdin", "-hide_banner", "-loglevel", "error", "-n" }
                };
                foreach (var arg in args) info.ArgumentList.Add(arg);
                using var process = Process.Start(info) ?? throw new IOException("Cannot launch FFmpeg");
                using var buffer = new MemoryStream();
                var drain = process.StandardOutput.BaseStream.CopyToAsync(buffer);
                if (!process.WaitForExit(15000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(); }
                drain.GetAwaiter().GetResult();
                if (process.ExitCode != 0) throw new IOException("Video decoration fixture failed");
                return buffer.ToArray();
            }
            string source = Path.Combine(folder.FullName, "原片.mp4");
            RunFfmpeg("-f", "lavfi", "-i", "color=c=0x222244:s=160x96:r=12:d=3.5", "-c:v", "libx264", source);
            string Export(string extension, bool clock, bool progress, double? end)
            {
                string output = Path.Combine(folder.FullName, "片段" + extension);
                VideoExport.ExportAsync(ffmpeg, source, output, .5, end, 2, true, null, false,
                    timeout.Token, clock, progress, durationSeconds: 3.5).GetAwaiter().GetResult();
                return output;
            }

            // 3 seconds from the source become 1.5 seconds at 24 fps.
            var movie = Export(".mp4", true, true, null);
            var pixels = RunFfmpeg("-i", movie, "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
            const int stride = 160 * 96 * 3;
            int frames = pixels.Length / stride;
            if (frames is < 35 or > 37) throw new IOException("Overlay changed clip duration");
            int Pixel(int frame, int x, int y) => frame * stride + (160 * y + x) * 3;
            int Bar(int frame)
            {
                int length = 0;
                for (int x = 0; x < 160; x++)
                {
                    int i = Pixel(frame, x, 95);
                    if (pixels[i + 1] > 140 && pixels[i + 1] > pixels[i] + 40) length++;
                }
                return length;
            }
            if (Bar(0) > 15 || Bar(17) is < 70 or > 90 || Bar(frames - 1) < 150)
                throw new IOException("Progress does not follow the retimed clip");

            // Left stroke of the seconds digit is white for 0, dark for 1.
            int WhitePixels(int frame) =>
                Enumerable.Range(6, 7).Count(y => pixels[Pixel(frame, 35, y)] > 160);
            if (WhitePixels(0) < 5 || WhitePixels(25) > 1)
                throw new IOException("Clock did not start at zero and advance in output time");

            // A static source only animates if the requested effect changes.
            var gif = File.ReadAllBytes(Export(".gif", false, true, 1.5)).AsSpan();
            ReadOnlySpan<byte> marker = [0x21, 0xf9, 0x04];
            if (gif.IndexOf(marker) == gif.LastIndexOf(marker)) throw new IOException("GIF lacks progress frames");
            var webp = File.ReadAllBytes(Export(".webp", true, false, 1.5)).AsSpan();
            if (webp.IndexOf("ANMF"u8) == webp.LastIndexOf("ANMF"u8)) throw new IOException("WebP clock is static");
        }
        finally { folder.Delete(true); }
    }
}
