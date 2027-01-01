using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// M1: a paused recording is a directory of sealed, same-format clips.
// Only files atomically renamed by Seal participate in the timeline.
internal sealed class ClipStore : IDisposable
{
    private readonly string root;
    internal const string Mono = "ffv1-12-pcm48-mono";
    internal const string Stereo = "ffv1-12-pcm48-stereo";
    // A take keeps its original format through pauses, repair and export.
    // Legacy sessions without a profile still normalize to mono.
    internal string ChannelCount { get; }
    private bool audio;
    private readonly FileStream lease;
    private readonly List<(string Name, int Frames)> clips = new();
    private string? staging;
    private int? stagingLimit;
    private string Prefix => FormattableString.Invariant($"pending-{Count:D6}-");
    public string? InterruptedClip { get; private set; }
    internal int? InterruptedLimit { get; private set; }
    public int Frames { get; private set; }
    public int Count => clips.Count;
    public int Interrupted { get; }

    public ClipStore(string directory, bool audio, string size)
    {
        this.audio = audio;
        root = Directory.CreateDirectory(directory).FullName;
        lease = File.Open(Path.Combine(root, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var geometry = Path.Combine(root, "size.txt");
            if (!File.Exists(geometry) && !Directory.EnumerateFiles(root, "*.mkv").Any())
                File.WriteAllText(geometry, size);
            if ((File.Exists(geometry) ? File.ReadAllText(geometry) : "320x160") != size)
                throw new InvalidDataException("请按原片段尺寸恢复录制。");
            // Offline recovery checks the actual streams before accepting a legacy profile.
            var profile = Path.Combine(root, "format.txt");
            if (!File.Exists(profile) && !Directory.EnumerateFiles(root, "*.mkv").Any())
                File.WriteAllText(profile, audio ? Stereo : "ffv1-12-silent");
            string format = File.Exists(profile) ? File.ReadAllText(profile) : "ffv1-12-silent";
            ChannelCount = format == Stereo ? "2" : "1";
            if (audio ? format is not (Mono or Stereo) : format != "ffv1-12-silent")
                throw new InvalidDataException("录音配置与原片段不一致，请按原模式恢复。");
            foreach (string file in Directory.GetFiles(root, "clip-*.mkv").Order(StringComparer.Ordinal))
            {
                string name = Path.GetFileName(file);
                var match = Regex.Match(name, @"^clip-([0-9]{6})-([0-9]{10})\.mkv\z");
                if (!match.Success || int.Parse(match.Groups[1].Value) != clips.Count ||
                    !int.TryParse(match.Groups[2].Value, out int frames) || frames < 1 ||
                    new FileInfo(file).Length == 0 || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("录制片段缺失或损坏，已保留原文件。");
                clips.Add((name, frames));
                Frames = checked(Frames + frames);
            }
            var pending = Directory.GetFiles(root, "*.part.mkv")
                .Where(file => {
                    var name = Path.GetFileName(file);
                    return !name.StartsWith("pending-", StringComparison.Ordinal) ||
                        name.StartsWith(Prefix, StringComparison.Ordinal);
                }).ToArray();
            Interrupted = pending.Length;
            if (pending.Length == 1 && !File.GetAttributes(pending[0]).HasFlag(FileAttributes.ReparsePoint))
            {
                // Legacy entries have no frame limit. A malformed limit
                // cannot be treated as a legacy, unrestricted recording.
                var found = Regex.Match(Path.GetFileName(pending[0]),
                    "^" + Prefix + @"[0-9a-f]{32}(?:-limit([0-9]{10}))?\.part\.mkv\z");
                if (found.Success && !found.Groups[1].Success)
                    InterruptedClip = pending[0];
                else if (found.Success && int.TryParse(found.Groups[1].Value,NumberStyles.None,
                             CultureInfo.InvariantCulture,out int limit))
                {
                    InterruptedClip = pending[0];
                    InterruptedLimit = limit;
                }
            }
        }
        catch { lease.Dispose(); throw; }
    }

    // Called once, under the session lease, before accepting offline commands.
    public async Task<bool> InspectRecoveryAsync(int width, int height, bool sealedOnly = false)
    {
        var files = clips.Select(clip => Path.Combine(root, clip.Name)).ToList();
        // The unacknowledged fragment may contain only a broken header.
        // Leave it untouched and validate every source of the quick export.
        if (sealedOnly)
        {
            if (Count == 0 || Interrupted != 1 || InterruptedClip == null || new FileInfo(InterruptedClip).Length == 0)
                throw new InvalidDataException("无法确认续录片段。");
        }
        else if (Interrupted == 1 && InterruptedClip != null) files.Add(InterruptedClip);
        RecoveryStreams? expected = null;
        bool hasSize = File.Exists(Path.Combine(root, "size.txt"));
        bool hasProfile = File.Exists(Path.Combine(root, "format.txt"));
        foreach (string file in files)
        {
            var actual = await RecoveryStreams.Read(file, hasProfile && audio ? ChannelCount : null);
            // Odd desktop selections are padded on the right and bottom by the recorder.
            if ((expected != null && expected != actual) || (hasProfile && actual.HasAudio != audio) ||
                (hasSize && (actual.Width != width + width % 2 || actual.Height != height + height % 2)))
                throw new InvalidDataException("录屏片段与会话尺寸或音轨不一致。");
            expected = actual;
        }
        if (expected.HasValue) audio = expected.Value.HasAudio;
        return audio;
    }

    public string Begin(bool repairing = false)
    {
        if (staging != null) throw new InvalidOperationException("已有录制中的片段。");
        if (Count >= 1000000) throw new IOException("录制片段过多。");
        var name = Guid.NewGuid().ToString("N");
        return staging = Path.Combine(root, repairing ? name + ".repair.mkv" : Prefix + name + ".part.mkv");
    }

    // Called after the encoder has exited, while we still hold session.lock.
    // No progress alone does not rule out a recoverable cluster on disk.
    internal bool ReleaseEmptyStart()
    {
        if (staging == null || stagingLimit.HasValue || Interrupted != 0) return false;
        var file = new FileInfo(staging);
        try
        {
            if ((File.GetAttributes(staging) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                file.LinkTarget != null || file.Length != 0) return false;
            file.Delete();
        }
        catch (FileNotFoundException) { } // FFmpeg exited before opening the muxer.
        staging = null;
        return true;
    }

    internal void LimitPending(int frames)
    {
        const string suffix = ".part.mkv";
        if (frames < 0 || stagingLimit.HasValue || staging == null ||
            !staging.EndsWith(suffix,StringComparison.Ordinal))
            throw new InvalidOperationException("无法确认当前录制片段。");
        // Keep the boundary and the source together, including when a
        // recovery workspace copies only the pending recording. Never
        // replace an existing file or modify the contents of the raw take.
        string bounded = staging[..^suffix.Length] + FormattableString.Invariant($"-limit{frames:D10}") + suffix;
        File.Move(staging,bounded,overwrite:false);
        staging = bounded;
        stagingLimit = frames;
    }

    public async Task SealAsync(int frames)
    {
        if (staging == null || frames <= 0) throw new InvalidOperationException("没有可保存的画面。");
        if (stagingLimit == null) { await Commit(staging,frames); return; }
        if (stagingLimit != frames) throw new InvalidDataException("录制片段与已确认的画面数不符。");
        string original = staging;
        string trimmed = Path.Combine(root,Guid.NewGuid().ToString("N")+".layout.mkv");
        try
        {
            await WindowsRecordingLayout.Trim(original,trimmed,frames);
            await Commit(trimmed,frames);
            // Only a flushed and successfully renamed clip can replace
            // the original. A failed seal leaves its capped slot available.
            File.Delete(original);
        }
        finally { if (File.Exists(trimmed)) File.Delete(trimmed); }
    }

    private async Task Commit(string source,int frames)
    {
        int total = checked(Frames + frames);
        var name = FormattableString.Invariant($"clip-{Count:D6}-{frames:D10}.mkv");
        // The concat demuxer must see exactly one segment worth of PCM,
        // even if the encoder was interrupted between audio and video packets.
        string candidate = audio ? Path.Combine(root, Guid.NewGuid().ToString("N") + ".sync.mkv") : source;
        if (audio)
        {
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                UseShellExecute = false, CreateNoWindow = OperatingSystem.IsWindows(),
                ArgumentList = { "-nostdin", "-n", "-v", "error", "-xerror", "-f", "matroska",
                    "-i", source, "-map", "0:v:0", "-map", "0:a:0", "-c:v", "copy",
                    "-af", AlignAudio(frames),
                    "-c:a", "pcm_s16le", "-ac", ChannelCount, candidate }
            };
            using var sync = Process.Start(info) ?? throw new IOException("Cannot align audio");
            try
            {
                await RecorderProcess.WaitForOutput(sync, candidate);
                if (sync.ExitCode != 0) throw new IOException("Cannot align recorded audio");
            }
            finally { if (!sync.HasExited) { sync.Kill(); sync.WaitForExit(); } }
        }
        using (var file = File.Open(candidate, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            if (file.Length == 0) throw new InvalidDataException("空的录制片段。");
            file.Flush(true);
        }
        File.Move(candidate, Path.Combine(root, name));
        clips.Add((name, frames));
        Frames = total;
        staging = null;
        stagingLimit = null;
        InterruptedClip = null;
        InterruptedLimit = null;
        if (audio) File.Delete(source);
    }

    // Align each clip before concat. A final trim cannot repair an earlier cut.
    private static string AlignAudio(int frames)
    {
        long samples = (long)frames * 48000 / RecordingExport.Fps;
        return $"aresample=48000,apad=whole_len={samples},atrim=end_sample={samples},asetpts=N/SR/TB";
    }

    // Different FFV1 encoders may use incompatible global headers. Decode each
    // clip independently before concat, keeping the original sealed files intact.
    private async Task<string> NormalizeAsync(string name, int frames, List<string> temporary)
    {
        var normalized = Guid.NewGuid().ToString("N") + ".normalized.mkv";
        string target = Path.Combine(root, normalized);
        temporary.Add(target);
        var info = new ProcessStartInfo(RecorderProcess.Encoder)
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = OperatingSystem.IsWindows(),
            ArgumentList = { "-nostdin", "-n", "-v", "error", "-xerror", "-progress", "pipe:1",
                "-protocol_whitelist", "file", "-f", "matroska", "-c:v", "ffv1", "-i", Path.Combine(root, name),
                "-map", "0:v:0", "-c:v", "ffv1", "-pix_fmt", "yuv420p", "-fps_mode", "passthrough" }
        };
        if (audio)
            foreach (var option in new[] { "-map", "0:a:0", "-af", AlignAudio(frames), "-c:a", "pcm_s16le", "-ar", "48000", "-ac", ChannelCount })
                info.ArgumentList.Add(option);
        info.ArgumentList.Add(target);
        using var process = Process.Start(info) ?? throw new IOException("Cannot normalize clip");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            await RecorderProcess.WaitForOutput(process, target);
            var last = (await output).Split('\n').LastOrDefault(line => line.StartsWith("frame="));
            if (process.ExitCode != 0) throw new IOException("无法转换录制片段。");
            if (last == null || !int.TryParse(last[6..], out int actual) || actual != frames)
                throw new InvalidDataException("录屏片段不完整，原件已保留。");
            return normalized;
        }
        finally { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } }
    }

    public async Task<string> WriteManifestAsync(List<string>? temporary)
    {
        if (staging != null || Count == 0) throw new InvalidOperationException("请暂停录制后再导出。");
        var text = new StringBuilder("ffconcat version 1.0\n");
        foreach (var clip in clips)
        {
            var duration = (clip.Frames / (double)RecordingExport.Fps).ToString("0.########", CultureInfo.InvariantCulture);
            var name = temporary != null
                ? await NormalizeAsync(clip.Name, clip.Frames, temporary) : clip.Name;
            text.Append("file ").Append(name).Append("\nduration ").Append(duration).Append('\n');
        }
        string manifest = Path.Combine(root, "session.ffconcat");
        string temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
            File.Move(temp, manifest, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return manifest;
    }

    public void Dispose() => lease.Dispose();
}
