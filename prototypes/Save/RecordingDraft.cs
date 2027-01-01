using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

// The paused worker owns session.lock throughout editing. Read the sealed FFV1
// clips directly. Do not make an intermediate MP4 or expose it as the result.
internal sealed class RecordingDraft
{
    private readonly string session;
    private readonly PixelSize size;
    private readonly bool audio, hasInk;
    private readonly List<(string Path, int Start, int Frames)> clips = [];
    private readonly List<(string Path, int Start)> ink = [];
    internal int Frames { get; }
    internal double Duration => Frames / (double)RecordingExport.Fps;
    internal string Folder { get; }
    internal string Suggested => Path.Combine(Folder, $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}.mp4");

    internal RecordingDraft(string directory, PixelSize size, int frames, bool audio, bool hasInk, string? destination = null)
    {
        session = Path.GetFullPath(directory);
        Folder = destination == null ? Path.GetDirectoryName(session)! :
            RecordingDestination.InitialFolder(destination) ?? string.Empty;
        this.size = size;
        this.audio = audio;
        this.hasInk = hasInk;
        CheckFolder();
        foreach (var file in new DirectoryInfo(session).GetFiles("clip-*.mkv").OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            Match match = Regex.Match(file.Name, @"^clip-([0-9]{6})-([0-9]{10})\.mkv\z");
            if (!match.Success || int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) != clips.Count ||
                !int.TryParse(match.Groups[2].Value, out int count) || count <= 0 || !Usable(file))
                throw new IOException("缺失录屏片段，请通过恢复录屏检查原件。");
            clips.Add((file.FullName, Frames, count));
            Frames = checked(Frames + count);
        }
        if (frames <= 0 || Frames != frames) throw new IOException("片段总帧数与录制时长不符，原件已保留。");
        if (hasInk)
        {
            foreach (var f in RecordingInkTimeline.RecoveryInputs(new(session)).OrderBy(f => f.Name, StringComparer.Ordinal))
                ink.Add((f.FullName, int.Parse(f.Name.AsSpan(4, 10), CultureInfo.InvariantCulture)));
            if (ink.Count == 0) throw new IOException("录屏标注文件缺失，已保留原片段。");
        }
    }

    private static bool Usable(FileInfo f) =>
        f is { Exists: true, Length: > 0, LinkTarget: null } && !f.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private void CheckFolder()
    {
        var root = new DirectoryInfo(session);
        if (!root.Exists || root.LinkTarget != null || root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("录屏临时目录不可用。");
    }

    internal readonly record struct PreviewEffects(bool Clock, bool Progress, int First, int After, double Speed);

    internal Task<VideoPreview> Preview(double at, CancellationToken token, PreviewEffects? effects = null)
    {
        int frame = Math.Clamp((int)Math.Round(at * RecordingExport.Fps), 0, Frames - 1);
        var clip = clips.Last(c => c.Start <= frame);
        var layer = ink.LastOrDefault(i => i.Start <= frame).Path;
        CheckFolder();
        if (!Usable(new(clip.Path)) || layer != null && !Usable(new(layer)))
            throw new IOException("预览片段或标注不可读。");
        // Matroska timestamps are rounded to the nearest millisecond.
        double seek = Math.Max(0, (frame - clip.Start) / (double)RecordingExport.Fps - .001);
        string? filters = null;
        if (effects is { } paint)
        {
            // The source seek is clip-local. Timer and progress use the
            // absolute source frame relative to the first retained frame,
            // even after seeking over a pause or outside the retained range.
            int elapsed = Math.Max(0, frame - paint.First);
            double rate = RecordingExport.Fps * paint.Speed;
            var decorations = VideoExport.Decorations(paint.Clock, paint.Progress,
                (paint.After - paint.First) / rate, elapsed);
            filters = FormattableString.Invariant($"settb=expr=1/{rate},setpts=N+{elapsed}") +
                decorations + ",setpts=PTS-STARTPTS,";
        }
        return VideoPreview.ReadAsync(clip.Path, seek, token, Duration, sessionClip: true, layer, filters);
    }

    internal async Task Export(string ffmpeg, string output, double start, double? end, double speed,
        bool clock, bool progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int first = (int)Math.Round(start * RecordingExport.Fps);
        int last = end.HasValue ? (int)Math.Round(end.Value * RecordingExport.Fps) : Frames;
        if (first < 0 || first >= last || last > Frames) throw new IOException("请至少保留一帧。");
        string ext = Path.GetExtension(output).ToLowerInvariant();
        if (ext is not (".mp4" or ".gif" or ".webp") || !Path.IsPathFullyQualified(output))
            throw new IOException("请选择本地 MP4、GIF 或 WebP 文件。");
        if (Path.Exists(output) || new FileInfo(output).LinkTarget != null)
            throw new IOException("同名文件已存在，请更换文件名。");
        CheckFolder();
        var text = new StringBuilder("ffconcat version 1.0\n");
        foreach (var clip in clips)
        {
            if (!Usable(new(clip.Path))) throw new IOException("录屏片段已改变。");
            text.Append(CultureInfo.InvariantCulture, $"file {Path.GetFileName(clip.Path)}\nduration {clip.Frames / (double)RecordingExport.Fps:0.########}\n");
        }
        string manifest = Guid.NewGuid().ToString("N") + ".ffconcat";
        string temp = Guid.NewGuid().ToString("N") + ext;
        string list = Path.Combine(session, manifest), file = Path.Combine(session, temp);
        var decorations = VideoExport.Decorations(clock, progress, (last - first) / (speed * RecordingExport.Fps));
        try
        {
            using (var writer = new FileStream(list, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await writer.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), token);
            using var track = await Task.Run(() => RecordingInkTrack.Prepare(session, size.Width, size.Height, Frames, hasInk), token);
            token.ThrowIfCancellationRequested();
            string arguments = RecordingExport.Arguments(manifest, temp, first, last, speed, audio, decorations, false, track != null);
            var info = new ProcessStartInfo(ffmpeg, "-nostdin -n -v error -xerror -abort_on empty_output_stream " + arguments)
            {
                WorkingDirectory = session, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            if (!await VideoExport.Encode(info, token) || !Usable(new(file))) throw new IOException("无法导出片段，请检查文件和剩余空间后重试。");
            token.ThrowIfCancellationRequested();
            await Task.Run(() => File.Move(file, output, overwrite: false), token);
        }
        finally { File.Delete(file); File.Delete(list); }
    }

    internal async Task<string?> FinishEditing(SaveWindow owner, RecordingCueTrack timeline, Func<Task> quitWorker,
        IReadOnlyList<FileInfo>? repaired = null)
    {
        // The dialog only returns null after an explicit discard. Keep the
        // worker's lease while editing, and leave the source recoverable if
        // the chosen output volume disappears while the worker is stopping.
        string? output = await owner.EditStoppedRecording(this);
        await quitWorker();
        if (output != null) VerifyOutput(output);
        Cleanup(session,timeline,repaired);
        return output;
    }

    internal static void VerifyOutput(string output)
    {
        if (!Usable(new FileInfo(output)))
            throw new IOException("导出文件不可用，原始片段已保留。");
    }

    // Only remove data produced by this one live session after successful
    // export or an explicit discard. A failed export remains recoverable.
    // Only called for a newly allocated, rejected replacement after its
    // worker exited. Never remove a sealed clip or an unfamiliar file.
    internal static void RemoveUncommittedTake(string directory)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var entries = root.GetFileSystemInfos();
        if (entries.Any(f => f is not FileInfo || f.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            f.Name is not ("session.lock" or "size.txt" or "format.txt" or "session.ffconcat") &&
            !Regex.IsMatch(f.Name,@"^pending-000000-[0-9a-f]{32}\.part\.mkv\z"))) return;
        foreach (var entry in entries) entry.Delete();
        root.Delete();
    }

    internal static FileInfo KeepUnconfirmed(string directory, int slot)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("无法访问原录制目录。");
        using var lease = File.Open(Path.Combine(directory,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        var pending = root.GetFiles(FormattableString.Invariant($"pending-{slot:D6}-*.part.mkv"));
        if (pending.Length != 1 || !Usable(pending[0]) ||
            !Regex.IsMatch(pending[0].Name,@"^pending-[0-9]{6}-[0-9a-f]{32}-limit0000000000\.part\.mkv\z"))
            throw new IOException("无法唯一确认未完成的录制片段。");
        // Keep the untrusted bytes until export or explicit discard. The next
        // recording must be able to reuse this slot, including after a crash.
        string kept = pending[0].FullName + ".unconfirmed";
        File.Move(pending[0].FullName,kept,overwrite:false);
        var saved = new FileInfo(kept);
        if (!Usable(saved)) throw new IOException("无法保留未完成的录制片段。");
        return saved;
    }

    internal static void Cleanup(string directory, RecordingCueTrack timeline, IReadOnlyList<FileInfo>? repaired = null)
    {
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return;
        // An in-place repair creates a sealed clip beside the original. Only
        // remove this session's known, unchanged fragments on commit/discard.
        // A pending fragment needs both the earlier clips and the session
        // metadata. Check the whole set before deleting even one file.
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (repaired != null)
        {
            foreach (var original in repaired)
            {
                var check = new FileInfo(original.FullName);
                if (!string.Equals(check.DirectoryName,Path.GetFullPath(directory),StringComparison.Ordinal) ||
                    !Regex.IsMatch(check.Name,@"^pending-[0-9]{6}-[0-9a-f]{32}(?:(?:-limit[0-9]{10})?\.part\.mkv|-limit0000000000\.part\.mkv\.unconfirmed)\z") ||
                    !Usable(check) || check.Length != original.Length ||
                    check.CreationTimeUtc != original.CreationTimeUtc ||
                    check.LastWriteTimeUtc != original.LastWriteTimeUtc || !known.Add(check.Name)) return;
            }
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            if (entry.EndsWith(".part.mkv",StringComparison.OrdinalIgnoreCase) &&
                !known.Contains(Path.GetFileName(entry))) return;
        if (repaired != null)
            foreach (var original in repaired) original.Delete();
        timeline.RemoveWrittenFiles();
        foreach (var path in Directory.EnumerateFiles(directory))
            if (Path.GetFileName(path) is "session.lock" or "session.ffconcat" or "size.txt" or "format.txt" ||
                Regex.IsMatch(Path.GetFileName(path), @"^clip-[0-9]{6}-[0-9]{10}\.mkv\z"))
                File.Delete(path);
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }
}
