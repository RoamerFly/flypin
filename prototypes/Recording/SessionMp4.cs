using System.Diagnostics;
using H264 = RecordingExport.H264;

internal static class SessionMp4
{
    private static IEnumerable<H264> Hardware()
    {
        if (OperatingSystem.IsMacOS())
        {
            yield return H264.h264_videotoolbox;
            yield break;
        }
        yield return H264.h264_nvenc;
        yield return H264.h264_qsv;
        if (OperatingSystem.IsWindows()) yield return H264.h264_amf;
    }

    // Encoder listings do not establish driver support or resolution limits.
    // Encode two synthetic frames at the padded output size without touching disk.
    private static async Task<H264> Select(int width, int height)
    {
        string sample = FormattableString.Invariant(
            $"color=black:s={width + width % 2}x{height + height % 2}:r={RecordingExport.Fps}");
        foreach (var encoder in Hardware())
        {
            var options = "-nostdin -v quiet -xerror -abort_on empty_output_stream -f lavfi -i " +
                sample + " -frames:v 2 -an " + RecordingExport.VideoOptions(encoder) + " -f null -";
            using var probe = Process.Start(new ProcessStartInfo(RecorderProcess.Encoder, options)
                { UseShellExecute = false, CreateNoWindow = true }) ?? throw new IOException("Encoder probe launch failed");
            try
            {
                await probe.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                if (probe.ExitCode == 0) return encoder;
            }
            catch (TimeoutException) { }
            finally { if (!probe.HasExited) { probe.Kill(); probe.WaitForExit(); } }
        }
        return H264.libx264;
    }

    internal static async Task<H264> Export(string directory, string manifest, int frames, bool audio,
        bool stripFps, bool ink, bool fast, int width, int height)
    {
        // Normalize the clips and prepare ink just once in the caller. If the
        // driver fails mid-stream, reuse both manifests with a fresh staging file.
        if (fast)
        {
            var selected = await Select(width, height);
            if (selected != H264.libx264 && await Encode(selected)) return selected;
        }
        if (await Encode(H264.libx264)) return H264.libx264;
        if (ink) throw new InvalidInkException("无法合成录屏标注，请检查标注图片和原片段是否完整。");
        throw new IOException("Export failed");

        async Task<bool> Encode(H264 encoder)
        {
            var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".mp4");
            bool hardware = encoder != H264.libx264;
            string options = "-nostdin -n -v error -xerror " +
                (hardware ? "-abort_on empty_output_stream -progress pipe:1 " : "") +
                RecordingExport.SessionArguments(manifest, Path.GetFileName(temp), frames, audio, stripFps, ink, encoder);
            using var worker = Process.Start(new ProcessStartInfo(RecorderProcess.Encoder, options)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
                RedirectStandardOutput = hardware
            }) ?? throw new IOException("Export launch failed");
            var count = hardware ? ReadFrames(worker) : null;
            try
            {
                await RecorderProcess.WaitForOutput(worker, temp);
                if ((count != null && await count != frames) || worker.ExitCode != 0 ||
                    new FileInfo(temp) is not { Exists: true, Length: > 0 }) return false;
                File.Move(temp, Path.Combine(directory, "output.mp4"));
                return true;
            }
            catch (TimeoutException) when (hardware) { return false; }
            finally
            {
                if (!worker.HasExited) { worker.Kill(); worker.WaitForExit(); }
                if (File.Exists(temp)) File.Delete(temp);
                if (count != null && !count.IsCompleted) await count;
            }
        }
    }

    private static async Task<int> ReadFrames(Process worker)
    {
        int frames = 0;
        try
        {
            while (await worker.StandardOutput.ReadLineAsync() is string line)
                if (line.StartsWith("frame=", StringComparison.Ordinal))
                    int.TryParse(line.AsSpan(6), out frames);
        }
        catch (IOException) { return -1; }
        return frames;
    }
}
