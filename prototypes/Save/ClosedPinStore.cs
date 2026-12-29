using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using Item = FlyPin.Desktop.PinWindow.ReopenData;

namespace FlyPin.Desktop;

internal static class ClosedPinStore
{
    internal const int MaxRecords = 20;
    internal const long MaxBytes = 64L << 20;
    // 1.0.1 always retained the newest image. A single PNG can exceed the
    // shared 64 MiB quota. Bound that exception like the legacy importer.
    private const long SingleImageBytes = 144L << 20;
    private static long ContentLimit(int count) => count == 1 ? SingleImageBytes : MaxBytes;
    private static long Capacity(int count) => ContentLimit(count) + Header + count * (Overhead + BodyHeader + MaxPlacement);
    private const int MaxPlacement = 4096, MaxInk = 8 << 20, MaxGif = 32 << 20;
    private const int MaxText = 12000, MaxFiles = 4096, MaxPaths = 4 << 20;
    private const int Header = 8 + sizeof(int), BodyHeader = 1 + 3 * sizeof(int);
    private const int HashSize = 32, Overhead = sizeof(int) + HashSize;
    private static ReadOnlySpan<byte> Magic => "FPCLOSE1"u8;
    private static readonly UnicodeEncoding Text = new(false, false, true);
    private static readonly object Gate = new();
    private static readonly ConditionalWeakTable<Item, byte[]> Validated = new();
    private enum Kind : byte { Png, Gif, Text, Files }

    // The legacy 64 MiB threshold applies to the content. JSON placement
    // and binary framing are bounded separately; do not evict a picture just
    // because the new format stores checksums or a longer title.
    // No JSON parsing, image decoding or byte-array copies while trimming.
    internal static bool Fits(IReadOnlyList<Item> records)
    {
        if (records.Count > MaxRecords) return false;
        long total = 0;
        foreach (var item in records)
        {
            if (item == null || item.Placement is not { Length: > 0 and <= MaxPlacement } ||
                item.Ink is { Length: 0 or > MaxInk } ||
                (item.Pixels != null ? 1 : 0) + (item.Text != null ? 1 : 0) + (item.Files != null ? 1 : 0) != 1 ||
                item.Gif && item.Pixels is not { Length: > 0 and <= MaxGif } ||
                item.Ink != null && (item.Pixels == null || item.Gif) ||
                item.Pixels is { Length: 0 } || item.Text is { Length: 0 or > MaxText }) return false;
            if (item.Files is { } paths && (paths.Length is 0 or > MaxFiles ||
                paths.Any(s => s is not { Length: > 0 and <= 32767 }) ||
                paths.Sum(s => 2L * s.Length + 4) > MaxPaths)) return false;
            total += item.Bytes - item.Placement.Length + 4L * (item.Files?.Length ?? 0);
            if (total > ContentLimit(records.Count)) return false;
        }
        return true;
    }

    private static InvalidDataException Invalid() => new("关闭贴图记录损坏或超出容量限制。");

    private static string QueuePath(string data)
    {
        if (string.IsNullOrWhiteSpace(data) || !Path.IsPathFullyQualified(data)) throw Invalid();
        var directory = new DirectoryInfo(Path.Combine(data, "closed-pins"));
        for (DirectoryInfo? parent = directory; parent != null; parent = parent.Parent)
            if (parent.LinkTarget != null || parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("关闭贴图目录不能包含链接。");
        var file = new FileInfo(Path.Combine(directory.FullName, "queue-v1.bin"));
        if (file.LinkTarget != null || file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            Directory.Exists(file.FullName)) throw new IOException("关闭贴图存储位置异常。");
        return file.FullName;
    }

    internal static List<Item> Load(string data) => ReadQueue(data, null);

    // Foreign paths can only be converted after the original record's digest
    // has been checked. Ordinary startup never applies a migration transform.
    internal static List<Item> LoadForImport(string data, Func<Item, Item> convertCard) =>
        ReadQueue(data, convertCard);

    private static List<Item> ReadQueue(string data, Func<Item, Item>? convertCard)
    {
        lock (Gate)
        {
            string path = QueuePath(data);
            var info = new FileInfo(path);
            if (!info.Exists) return [];
            if (info.Length is <= Header or > SingleImageBytes) throw Invalid();
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != info.Length) throw Invalid();
            using var input = new BinaryReader(file);
            if (!input.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) throw Invalid();
            int count = input.ReadInt32();
            if (count is < 1 or > MaxRecords || info.Length > Capacity(count)) throw Invalid();
            var result = new List<Item>(count);
            for (int i = 0; i < count; i++)
            {
                int length = input.ReadInt32();
                if (length <= BodyHeader || length > info.Length - file.Position - HashSize) throw Invalid();
                byte[] body = input.ReadBytes(length);
                byte[] hash = SHA256.HashData(body);
                if (body.Length != length || !hash.AsSpan().SequenceEqual(input.ReadBytes(HashSize))) throw Invalid();
                var source = ReadRecord(body);
                var item = source.Files != null && convertCard != null ? convertCard(source) : source;
                result.Add(item);
                if (!Fits([item])) throw Invalid();
                Validate(item, ReferenceEquals(item, source) ? hash : SHA256.HashData(Encode(item)));
            }
            if (file.Position != info.Length || file.ReadByte() != -1 || !Fits(result)) throw Invalid();
            return result;
        }
    }

    internal static void Save(string data, IReadOnlyList<Item> records)
    {
        lock (Gate)
        {
            if (!Fits(records)) throw Invalid();
            if (records.Count == 0) { Clear(data); return; }
            string path = QueuePath(data);
            var directory = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            QueuePath(data);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            bool created = false;
            try
            {
                using (var file = new FileStream(temp, options))
                using (var output = new BinaryWriter(file))
                {
                    created = true;
                    output.Write(Magic);
                    output.Write(records.Count);
                    foreach (var item in records)
                    {
                        byte[] body = Encode(item);
                        byte[] hash = SHA256.HashData(body);
                        Validate(item, hash);
                        output.Write(body.Length);
                        output.Write(body);
                        output.Write(hash);
                    }
                    if (file.Position > Capacity(records.Count)) throw Invalid();
                    file.Flush(true);
                }
                QueuePath(data);
                File.Move(temp, path, overwrite: true);
                created = false;
            }
            finally
            {
                if (created) { QueuePath(data); File.Delete(temp); }
            }
        }
    }

    internal static void Clear(string data)
    {
        lock (Gate)
        {
            string path = QueuePath(data);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static byte[] Encode(Item item)
    {
        byte[] bytes = new byte[checked((int)item.Bytes + BodyHeader + 4 * (item.Files?.Length ?? 0))];
        using var stream = new MemoryStream(bytes, true);
        using var output = new BinaryWriter(stream);
        Kind kind = item.Text != null ? Kind.Text : item.Files != null ? Kind.Files : item.Gif ? Kind.Gif : Kind.Png;
        output.Write((byte)kind);
        output.Write(item.Placement.Length);
        output.Write(item.Ink?.Length ?? 0);
        output.Write(item.Pixels?.Length ?? item.Files?.Length ?? 2 * item.Text!.Length);
        output.Write(item.Placement);
        if (item.Ink != null) output.Write(item.Ink);
        if (item.Pixels != null) output.Write(item.Pixels);
        else if (item.Text != null) output.Write(Text.GetBytes(item.Text));
        else foreach (string name in item.Files!)
        {
            output.Write(2 * name.Length);
            output.Write(Text.GetBytes(name));
        }
        if (stream.Position != bytes.Length) throw Invalid();
        return bytes;
    }

    private static Item ReadRecord(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        using var input = new BinaryReader(stream);
        byte[] Block(int length, long max)
        {
            if (length <= 0 || length > max || length > stream.Length - stream.Position) throw Invalid();
            return input.ReadBytes(length);
        }
        Kind kind = (Kind)input.ReadByte();
        int placementSize = input.ReadInt32(), inkSize = input.ReadInt32(), size = input.ReadInt32();
        var placement = Block(placementSize, MaxPlacement);
        var ink = inkSize == 0 ? null : Block(inkSize, MaxInk);
        byte[]? pixels = null;
        string? text = null;
        string[]? files = null;
        switch (kind)
        {
            case Kind.Png: pixels = Block(size, SingleImageBytes); break;
            case Kind.Gif: pixels = Block(size, MaxGif); break;
            case Kind.Text: text = Text.GetString(Block(size, MaxText * 2)); break;
            case Kind.Files:
                if (size is < 1 or > MaxFiles || stream.Length - stream.Position > MaxPaths) throw Invalid();
                files = new string[size];
                for (int i = 0; i < size; i++) files[i] = Text.GetString(Block(input.ReadInt32(), 65534));
                break;
            default: throw Invalid();
        }
        if (stream.Position != stream.Length) throw Invalid();
        return new(pixels, kind == Kind.Gif, text, files, placement, ink);
    }

    private static void Validate(Item item, byte[] hash)
    {
        // Closed snapshots retain their backing arrays. Only skip validation
        // when the exact encoded bytes are still those previously checked.
        if (Validated.TryGetValue(item, out var previous) && hash.AsSpan().SequenceEqual(previous)) return;
        if (item.Text?.Contains('\0') == true) throw Invalid();
        if (item.Files != null)
            foreach (string path in item.Files)
            {
                // File cards carry names only. Never resolve or open a target.
                if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
                    path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
                    path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(p => p is "." or "..") ||
                    OperatingSystem.IsWindows() && (path.Length < 3 || path[1] != ':' ||
                        path.AsSpan(2).IndexOfAny(":*?\"<>|") >= 0)) throw Invalid();
            }
        if (item.Pixels is { } pixels)
        {
            if (item.Gif ? pixels.Length < 14 || pixels[^1] != 0x3b ||
                    !(pixels.AsSpan().StartsWith("GIF87a"u8) || pixels.AsSpan().StartsWith("GIF89a"u8))
                : pixels.Length < 57 || !pixels.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
                    !pixels.AsSpan(pixels.Length - 8, 4).SequenceEqual("IEND"u8)) throw Invalid();
            using var codec = SKCodec.Create(new MemoryStream(pixels, false));
            if (codec == null || codec.EncodedFormat != (item.Gif ? SKEncodedImageFormat.Gif : SKEncodedImageFormat.Png) ||
                codec.Info.Width is < 1 or > 32768 || codec.Info.Height is < 1 or > 32768 ||
                (long)codec.Info.Width * codec.Info.Height > (item.Gif ? 16_000_000 : 32_000_000) ||
                item.Gif && codec.FrameCount is < 2 or > 4096) throw Invalid();
        }
        PinWindow.ValidateReopenData(item);
        Validated.AddOrUpdate(item, hash);
    }
}
