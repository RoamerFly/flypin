using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class InvalidInkException(string message) : IOException(message) { }

// Each PNG is a complete transparent layer, including changes that clear the canvas.
// The session lease covers discovery, manifest generation and the encoder's reads.
internal sealed class RecordingInkTrack : IDisposable
{
    private const int MaxChanges = 2048;
    private const long MaxBytes = 256L * 1024 * 1024;
    private readonly string manifest;

    private RecordingInkTrack(string path) => manifest = path;

    internal static RecordingInkTrack? Prepare(string directory, int width, int height, int frames, bool required)
    {
        var changes = new SortedSet<int>();
        long bytes = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(path);
            if (!name.StartsWith("ink-", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            var match = Regex.Match(name, @"^ink-([0-9]{10})\.png\z", RegexOptions.CultureInvariant);
            if (!match.Success) throw new InvalidInkException("录屏标注文件名无效，需要十位帧序号。");
            long frame = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (frame >= frames) continue; // The last unsealed clip may have been interrupted.
            if (!changes.Add((int)frame)) throw new InvalidInkException("录屏标注帧重复。");
            if (changes.Count > MaxChanges) throw new InvalidInkException("录屏标注超过 2048 张。");
            try
            {
                if (changes.Count == 1 && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidInkException("录屏标注目录不能是链接。");
                var file = new FileInfo(path);
                if (file.LinkTarget != null || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new InvalidInkException("录屏标注不能是链接或目录。");
                if (file.Length > MaxBytes - bytes) throw new InvalidInkException("录屏标注合计超过 256 MiB。");
                bytes += file.Length;
                if (file.Length < 57 || !ValidPng(file, width, height))
                    throw new InvalidInkException($"标注 {name} 需要与选区尺寸一致的单帧 8 位 RGBA PNG。");
            }
            catch (Exception error) when (error is UnauthorizedAccessException || error is IOException and not InvalidInkException)
            {
                throw new InvalidInkException($"无法读取录屏标注 {name}，请检查图片是否完整。");
            }
        }
        if (changes.Count == 0 && !required) return null;
        if (!changes.Contains(0)) throw new InvalidInkException("录屏标注缺少首帧 ink-0000000000.png。");

        var text = new StringBuilder("ffconcat version 1.0\n");
        int start = 0;
        foreach (int end in changes.Skip(1).Append(frames))
        {
            // Concat adds durations as integer microseconds. Differencing rounded
            // absolute times prevents accumulated error over thousands of changes.
            var duration = (Micros(end) - Micros(start)) / 1_000_000m;
            text.Append(CultureInfo.InvariantCulture, $"file ink-{start:D10}.png\nduration {duration:0.000000}\n");
            start = end;
        }
        var manifest = new FileInfo(Path.Combine(directory, "ink.ffconcat"));
        if (manifest.LinkTarget != null || (manifest.Exists && manifest.Attributes.HasFlag(FileAttributes.ReparsePoint)) ||
            Directory.Exists(manifest.FullName))
            throw new InvalidInkException("录屏标注清单不能是链接或目录。");
        // Never reuse a stale manifest from a killed worker, or follow its contents.
        if (manifest.Exists) manifest.Delete();
        var track = new RecordingInkTrack(manifest.FullName);
        var stream = new FileStream(track.manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
            return track;
        }
        catch
        {
            track.Dispose();
            throw;
        }
    }

    private static long Micros(int frame) =>
        (frame * 1_000_000L + RecordingExport.Fps / 2) / RecordingExport.Fps;

    private static bool ValidPng(FileInfo file, int width, int height)
    {
        using var input = file.OpenRead();
        if (input.Length != file.Length) return false;
        Span<byte> header = stackalloc byte[33];
        input.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504e470d0a1a0aUL ||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 13 || !header[12..16].SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(header[16..]) != width ||
            BinaryPrimitives.ReadInt32BigEndian(header[20..]) != height ||
            header[24] != 8 || header[25] != 6 || header[26] != 0 || header[27] != 0 || header[28] > 1)
            return false;

        // Reject APNG and trailing images. FFmpeg validates CRC and compressed data
        // when decoding, without needing a second in-memory copy of every bitmap.
        var chunk = header[..8];
        bool pixels = false;
        while (input.Length - input.Position >= 12)
        {
            input.ReadExactly(chunk);
            int length = BinaryPrimitives.ReadInt32BigEndian(chunk);
            if (length < 0 || length > input.Length - input.Position - 4) return false;
            var type = chunk[4..];
            if (type.SequenceEqual("IHDR"u8) || type.SequenceEqual("acTL"u8) ||
                type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8)) return false;
            if (type.SequenceEqual("IDAT"u8) && length > 0) pixels = true;
            if (type.SequenceEqual("IEND"u8)) return pixels && length == 0 && input.Position + 4 == input.Length;
            input.Seek(length + 4L, SeekOrigin.Current);
        }
        return false;
    }

    public void Dispose() => File.Delete(manifest);
}
