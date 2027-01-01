using System.Buffers.Binary;
using System.Diagnostics;
using FlyPin.Core;

internal static class VideoExportChecks
{
    internal static void RunWebM()
    {
        string? encoder = Environment.GetEnvironmentVariable("FLYPIN_FFMPEG");
        if (string.IsNullOrWhiteSpace(encoder))
        {
            Console.WriteLine("SKIP browser WebM export (set FLYPIN_FFMPEG)");
            return;
        }
        string ffmpeg = Path.GetFullPath(encoder);
        var folder = Directory.CreateTempSubdirectory("FlyPin 浏览器-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            string input = Path.Combine(folder.FullName, "录课.webm");
            string output = Path.Combine(folder.FullName, "片段.mp4");
            byte[] RunFfmpeg(params string[] args)
            {
                var info = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    ArgumentList = { "-nostdin", "-hide_banner", "-loglevel", "error", "-n" }
                };
                foreach (string arg in args) info.ArgumentList.Add(arg);
                using var process = Process.Start(info) ?? throw new IOException("Cannot launch WebM fixture");
                using var buffer = new MemoryStream();
                var drain = process.StandardOutput.BaseStream.CopyToAsync(buffer);
                if (!process.WaitForExit(15000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(); }
                drain.GetAwaiter().GetResult();
                if (process.ExitCode != 0) throw new IOException("Browser WebM fixture failed");
                return buffer.ToArray();
            }
            // Live muxing omits Cues and Duration. Only the middle second is
            // blue, so checking the clip length alone would miss a failed seek.
            RunFfmpeg("-f", "lavfi", "-i", "color=red:s=96x64:r=12:d=3,drawbox=color=blue:t=fill:enable='between(t,1,2)'",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
                "-c:v", "libvpx", "-deadline", "realtime", "-c:a", "libopus", "-live", "1", "-f", "webm", input);
            var original = File.ReadAllBytes(input);
            ReadOnlySpan<byte> cues = [0x1c, 0x53, 0xbb, 0x6b];
            if (original.AsSpan().IndexOf(cues) >= 0) throw new IOException("Unexpected WebM index");
            VideoExport.ExportAsync(ffmpeg, input, output, 1.25, 1.75, 1, false, null, false,
                timeout.Token).GetAwaiter().GetResult();
            var movie = File.ReadAllBytes(output).AsSpan();
            int header = movie.IndexOf("mvhd"u8);
            if (header < 0 || movie[header + 4] != 0 || movie.IndexOf("soun"u8) < 0)
                throw new IOException("Browser clip lacks an audio track or movie header");
            uint scale = BinaryPrimitives.ReadUInt32BigEndian(movie[(header+16)..]);
            uint duration = BinaryPrimitives.ReadUInt32BigEndian(movie[(header+20)..]);
            if (scale == 0 || Math.Abs(duration / (double)scale - .5) > .12)
                throw new IOException("Browser clip duration changed");
            var pixels = RunFfmpeg("-protocol_whitelist", "file", "-f", "mov", "-i", output,
                "-an", "-vf", "scale=2:2", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1");
            if (pixels.Length < 24 || pixels.Length % 12 != 0) throw new IOException("No decoded browser clip frames");
            for (int i = 0; i < pixels.Length; i += 3)
                if (pixels[i] > 32 || pixels[i + 1] > 32 || pixels[i + 2] < 210)
                    throw new IOException("Browser clip includes frames outside the requested interval");
            if (!File.ReadAllBytes(input).SequenceEqual(original)) throw new IOException("Browser recording changed");
        }
        finally { folder.Delete(true); }
    }

    internal static void Run()
    {
        string? encoder = Environment.GetEnvironmentVariable("FLYPIN_FFMPEG");
        if (string.IsNullOrWhiteSpace(encoder))
        {
            Console.WriteLine("SKIP video export (set FLYPIN_FFMPEG)");
            return;
        }
        string ffmpeg = Path.GetFullPath(encoder);
        var folder = Directory.CreateTempSubdirectory("FlyPin 录屏-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            string FilePath(string name) => Path.Combine(folder.FullName, name);
            var source = FilePath("原录屏.mp4");
            var silent = FilePath("无声.mp4");
            var info = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = {
                    "-nostdin", "-hide_banner", "-loglevel", "error", "-n",
                    "-f", "lavfi", "-i", "testsrc2=size=160x96:rate=12:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000:duration=2",
                    "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-c:a", "aac", source,
                    "-map", "0:v", "-c:v", "libx264", "-an", silent
                }
            };
            using (var process = Process.Start(info) ?? throw new IOException("Cannot generate video fixture"))
            {
                if (!process.WaitForExit(15000)) { process.Kill(true); process.WaitForExit(); throw new TimeoutException(); }
                if (process.ExitCode != 0) throw new IOException("FFmpeg fixture failed");
            }
            var before = File.ReadAllBytes(source);
            byte[] Export(string from, string name, double speed, bool mute = false)
            {
                string output = FilePath(name);
                VideoExport.ExportAsync(ffmpeg, from, output, .25, 1.75, speed, mute, 100,
                    false, timeout.Token).GetAwaiter().GetResult();
                return File.ReadAllBytes(output);
            }
            var movie = Export(source, "有声.mp4", 3).AsSpan();
            // The synthetic files use the standard 32-bit movie header.
            int header = movie.IndexOf("mvhd"u8);
            if (header < 0 || movie[header + 4] != 0 || movie.IndexOf("vide"u8) < 0 || movie.IndexOf("soun"u8) < 0)
                throw new IOException("Retimed MP4 missing video or audio");
            uint scale = BinaryPrimitives.ReadUInt32BigEndian(movie[(header+16)..]);
            uint duration = BinaryPrimitives.ReadUInt32BigEndian(movie[(header+20)..]);
            if (scale == 0 || Math.Abs(duration / (double)scale - .5) > .12)
                throw new IOException("Retimed MP4 duration changed");
            if (Export(silent, "无声片段.mp4", 1).AsSpan().IndexOf("soun"u8) >= 0 ||
                Export(source, "去声音.mp4", .5, true).AsSpan().IndexOf("soun"u8) >= 0)
                throw new IOException("A silent export contains audio");

            var gif = Export(source, "片段.gif", 1).AsSpan();
            ReadOnlySpan<byte> frame = [0x21, 0xf9, 0x04];
            if (!gif.StartsWith("GIF8"u8) || BinaryPrimitives.ReadUInt16LittleEndian(gif[6..]) != 100 ||
                gif.IndexOf(frame) < 0 || gif.LastIndexOf(frame) == gif.IndexOf(frame))
                throw new IOException("Missing resized GIF animation frames");
            var webp = Export(source, "片段.webp", 2).AsSpan();
            if (!webp.StartsWith("RIFF"u8) || !webp[8..].StartsWith("WEBP"u8) ||
                webp.IndexOf("ANIM"u8) < 0 || webp.IndexOf("ANMF"u8) < 0 ||
                webp.IndexOf("ANMF"u8) == webp.LastIndexOf("ANMF"u8))
                throw new IOException("Missing animated WebP frames");
            try { Export(source, "原录屏.mp4", 1); throw new InvalidOperationException("Overwrote the original"); }
            catch (IOException) { }
            if (!File.ReadAllBytes(source).SequenceEqual(before) || folder.EnumerateFiles(".flypin-export-*").Any())
                throw new IOException("Original changed or partial output left behind");
        }
        finally { folder.Delete(true); }
    }
}
