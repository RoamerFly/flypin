using System.Diagnostics;
using System.Text.RegularExpressions;

// Use the encoder already shipped with the recorder. No ffprobe or host PATH required.
internal readonly record struct RecoveryStreams(int Width, int Height, bool HasAudio)
{
    internal static async Task<RecoveryStreams> Read(string clip, string? channelCount)
    {
        var info = new ProcessStartInfo(RecorderProcess.Encoder)
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = OperatingSystem.IsWindows(),
            ArgumentList = { "-nostdin", "-v", "error", "-protocol_whitelist", "file", "-f", "matroska",
                "-i", clip, "-map", "0:v", "-map", "0:a?", "-c", "copy", "-frames:v", "1",
                "-t", "0.1", "-f", "framecrc", "pipe:1" }
        };
        using var probe = Process.Start(info) ?? throw new IOException("无法检查录屏片段。");
        try
        {
            var output = probe.StandardOutput.ReadToEndAsync();
            await probe.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            var lines = (await output).Split('\n', StringSplitOptions.TrimEntries);
            var codecs = lines.Where(s => s.StartsWith("#codec_id ")).ToArray();
            var dimension = lines.FirstOrDefault(s => s.StartsWith("#dimensions 0:")) ?? "";
            var match = Regex.Match(dimension, @"^#dimensions 0:\s*(\d+)x(\d+)$");
            if (probe.ExitCode != 0 || codecs.Length is < 1 or > 2 ||
                !codecs[0].EndsWith(": ffv1") || (codecs.Length == 2 && !codecs[1].EndsWith(": pcm_s16le")) ||
                !match.Success || !int.TryParse(match.Groups[1].Value, out var w) ||
                !int.TryParse(match.Groups[2].Value, out var h) || w is < 2 or > 32768 ||
                h is < 2 or > 32768 || (long)w * h > 32000000)
                throw new InvalidDataException("无法确认录屏片段的尺寸或音轨。");
            // Profile-less legacy sessions are normalized clip by clip. A
            // declared PCM profile must match both sealed and pending clips.
            string layout = channelCount == "2" ? "stereo" : "mono";
            if (channelCount != null && (!lines.Contains("#sample_rate 1: 48000") ||
                                         !lines.Contains("#channel_layout_name 1: " + layout)))
                throw new InvalidDataException($"录屏音轨与会话声明的 48 kHz {channelCount} 声道不一致，已保留原文件。");
            return new(w, h, codecs.Length == 2);
        }
        finally { if (!probe.HasExited) { probe.Kill(); probe.WaitForExit(); } }
    }
}
