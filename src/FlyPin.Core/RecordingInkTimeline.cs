using System.Globalization;

namespace FlyPin.Core;

// The drawing controls stay independent of the encoder. Each published snapshot
// fully describes the overlay until the next timestamp; an empty PNG clears it.
internal sealed class RecordingInkTimeline(string session, Func<byte[]> blank)
{
    private const int CountLimit = 2048;
    private const long SizeLimit = 256L << 20;
    private readonly SortedDictionary<int, int> sizes = new();
    private long bytes;
    private byte[]? pending;
    private bool ready;

    internal bool HasInk => sizes.Count != 0;
    internal static bool IsSnapshot(string name) =>
        name.Length == 18 && name.StartsWith("ink-", StringComparison.Ordinal) &&
        name.EndsWith(".png", StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan(4, 10), NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private string FileAt(int index) =>
        Path.Combine(session, "ink-" + index.ToString("D10", CultureInfo.InvariantCulture) + ".png");

    // Drawing before starting must not leave an orphan recording on cancellation.
    internal void Attach()
    {
        if (ready) return;
        ready = true;
        if (pending == null) return;
        Write(0, pending);
        pending = null;
    }

    internal void Publish(int frame, byte[] png)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        if (png.Length is 0 or > (256 << 20)) throw new IOException("录屏标注图层过大。");
        if (!ready) { pending = png; return; }
        if (frame > 0 && sizes.Count == 0) Write(0, blank());
        Write(frame, png);
    }

    // An input cue ends at a known frame. Reserve all its transitions before
    // making it visible so reaching the limit cannot leave a permanent cue.
    internal void Project(int first, IReadOnlyList<(int Frame, byte[] Image)> layers)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        if (!ready || layers.Count == 0 || layers[0].Frame != first)
            throw new InvalidOperationException("录屏提示时间轴未就绪。");
        long total = bytes;
        int count = sizes.Count;
        foreach (var item in sizes.Reverse())
        {
            if (item.Key < first) break;
            total -= item.Value;
            count--;
        }
        byte[]? start = first > 0 && count == 0 ? blank() : null;
        if (start != null) { total += start.Length; count++; }
        int previous = first - 1;
        foreach (var (frame, image) in layers)
        {
            if (frame <= previous || image.Length == 0) throw new IOException("录屏提示时间无效。");
            previous = frame;
            total += image.Length;
            count++;
        }
        if (count > CountLimit || total > SizeLimit)
            throw new IOException("录制提示已达容量上限。请保存后分段录制。");
        CheckSession();
        // Stage the complete change before replacing any existing layer. A full disk
        // during encoding or staging leaves the previous drawing and its expiry intact.
        var staged = new Dictionary<int, (string Path, int Length)>();
        void Stage(int frame, byte[] data)
        {
            string temp = Path.Combine(session, Guid.NewGuid().ToString("N") + ".tmp");
            using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            staged.Add(frame, (temp, data.Length));
            stream.Write(data);
        }
        try
        {
            if (start != null) Stage(0, start);
            for (int i = layers.Count - 1; i >= 0; i--)
                Stage(layers[i].Frame, layers[i].Image);
            foreach (var (frame, file) in staged)
            {
                File.Move(file.Path, FileAt(frame), overwrite: sizes.ContainsKey(frame));
                bytes += file.Length - sizes.GetValueOrDefault(frame);
                sizes[frame] = file.Length;
            }
            // A second click may cancel one or both scheduled transitions.
            foreach (var index in sizes.Keys.Where(k => k > first && !staged.ContainsKey(k)).ToArray())
            {
                File.Delete(FileAt(index));
                bytes -= sizes[index];
                sizes.Remove(index);
            }
        }
        finally
        {
            foreach (var file in staged.Values) File.Delete(file.Path);
        }
    }

    private void CheckSession()
    {
        var dir = new DirectoryInfo(session);
        if (!dir.Exists || dir.LinkTarget != null || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("录屏目录发生变化，标注未保存。");
    }

    private void Write(int frame, byte[] png)
    {
        CheckSession();
        bool replace = sizes.TryGetValue(frame, out var previous);
        if ((!replace && sizes.Count >= CountLimit) || bytes - previous + png.Length > SizeLimit)
            throw new IOException("本次标注已达到容量上限。请保存当前录屏后分段录制。");
        string path = FileAt(frame);
        string temp = Path.Combine(session, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(png);
            File.Move(temp, path, overwrite: replace);
            sizes[frame] = png.Length;
            bytes += png.Length - previous;
        }
        finally { File.Delete(temp); }
    }

    // A live clock can be slightly ahead of a delayed encoder. Collapse only
    // the not-yet-recorded changes to the start of the next sealed segment.
    internal void Pause(int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (!HasInk || sizes.Last().Key <= frames) return;
        CheckSession();
        int last = sizes.Last().Key;
        File.Move(FileAt(last), FileAt(frames), overwrite: sizes.ContainsKey(frames));
        sizes[frames] = sizes[last];
        sizes.Remove(last);
        foreach (int index in sizes.Keys.Where(n => n > frames).ToArray())
        {
            File.Delete(FileAt(index));
            sizes.Remove(index);
        }
        bytes = sizes.Values.Sum(v => (long)v);
    }

    internal static FileInfo[] RecoveryInputs(DirectoryInfo folder)
    {
        var files = folder.GetFiles("ink-*.png");
        if (files.Length == 0) return files;
        long total = 0;
        if (files.Length > CountLimit || !files.Any(f => f.Name == "ink-0000000000.png") ||
            files.Any(f => !IsSnapshot(f.Name) || f.LinkTarget != null ||
                (f.Attributes & FileAttributes.ReparsePoint) != 0 || f.Length == 0 ||
                (total += f.Length) > SizeLimit))
            throw new IOException("标注时间轴文件不完整或大小异常，录屏原件已保留。");
        return files;
    }

    internal void RemoveWrittenFiles()
    {
        if (!HasInk) return;
        CheckSession();
        foreach (int frame in sizes.Keys) File.Delete(FileAt(frame));
        sizes.Clear();
    }
}
