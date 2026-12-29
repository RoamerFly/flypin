using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record LegacyReview(string Path, string Note, bool Retake, DateTime Captured)
{
    public override string ToString()
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(Path);
        int split = name.IndexOf("--", StringComparison.Ordinal);
        if (split >= 0) name = name[(split+2)..];
        else if (name.Length == 88 && name[23] == '_' && name[24..].All(Uri.IsHexDigit))
            name = "截图 " + name.Substring(24, 8);
        return $"{(Captured == default ? "" : Captured.ToString("yyyy-MM-dd HH:mm:ss"))}  " +
            name + (Retake ? "  ·  有复拍" : "") +
            (Note.Length == 0 ? "" : "  ·  " + Note.ReplaceLineEndings(" "));
    }

    private static byte[] Read(ZipArchive zip, string name, int limit)
    {
        var entry = zip.GetEntry(name);
        if (entry == null || entry.Length < 1 || entry.Length > limit)
            throw new InvalidDataException($"记录缺少 {name} 或内容过大。");
        var bytes = new byte[checked((int)entry.Length)];
        using var input = entry.Open();
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("记录长度异常。");
        return bytes;
    }

    private const long MaxArchive = 320L * 1024 * 1024;

    // Keep the same lock file across imports, including on shared portable volumes.
    private static async Task<FileStream> AcquireWriter(string destination, CancellationToken cancel)
    {
        string path = destination + ".import.lock";
        for (int attempt = 0; ; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { await Task.Delay(40, cancel); }
        }
    }

    internal static async Task<bool> Import(string source, string destination, CancellationToken cancel,
        HashSet<string>? known = null, Func<int,Task>? copyProgress = null)
    {
        Directory.CreateDirectory(destination);
        string temp = System.IO.Path.Combine(destination, $".{Guid.NewGuid():N}.tmp");
        try
        {
            byte[] hash;
            long size;
            await using var writer = await AcquireWriter(destination, cancel);
            await using (var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                size = input.Length;
                if (size == 0) throw new InvalidDataException("记录文件为空。");
                if (size > MaxArchive) throw new InvalidDataException("记录文件过大。");
                hash = await SHA256.HashDataAsync(input, cancel);
                input.Position = 0;
                await using var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (copyProgress == null) await input.CopyToAsync(output, cancel);
                else
                {
                    // Report only complete blocks actually written to the private
                    // copy. Validation and atomic publication still follow.
                    byte[] block = new byte[64 * 1024];
                    int reported = 0;
                    int read;
                    while ((read = await input.ReadAsync(block.AsMemory(), cancel)) > 0)
                    {
                        await output.WriteAsync(block.AsMemory(0, read), cancel);
                        int percent = (int)(output.Position * 100 / size);
                        if (percent > reported && percent < 100)
                        {
                            await copyProgress(percent);
                            reported = percent;
                            cancel.ThrowIfCancellationRequested();
                        }
                    }
                }
                cancel.ThrowIfCancellationRequested();
                output.Flush(true);
            }
            async Task<bool> Matches(string path)
            {
                if (new FileInfo(path).Length != size) return false;
                await using var file = File.OpenRead(path);
                byte[] actual = await SHA256.HashDataAsync(file, cancel);
                return hash.SequenceEqual(actual);
            }
            if (!await Matches(temp)) throw new IOException("复制校验失败。");
            var record = Inspect(temp);
            foreach (bool repeat in record.Retake ? new[] { false, true } : new[] { false })
            {
                cancel.ThrowIfCancellationRequested();
                var data = Load(temp, repeat);
                using var codec = SKCodec.Create(new MemoryStream(data.Png));
                using var image = new SKBitmap(codec.Info);
                if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
                    throw new InvalidDataException("记录图片解码不完整。");
                PinWindow.CheckInkSize(data.Marks);
            }
            string fingerprint = Convert.ToHexString(hash);
            if (known != null && known.Contains(fingerprint)) return false;
            if (known == null)
            {
                foreach (var path in Directory.EnumerateFiles(destination, "*.flypin", ScanOptions()))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (await Matches(path)) return false;
                }
            }
            string stamp = record.Captured.ToString("yyyy-MM-dd_HH-mm-ss-fff", System.Globalization.CultureInfo.InvariantCulture);
            string oldName = System.IO.Path.GetFileNameWithoutExtension(source);
            int split = oldName.IndexOf("--", StringComparison.Ordinal);
            string label = split >= 0 && oldName.Length - split <= 74 ? oldName[split..] : "";
            if (known != null && label == "--自动截图") label = "--导入截图";
            // Keep the full user label across migration, including long CJK
            // names. Content comparisons above still use the complete hash.
            string name = $"{stamp}_{fingerprint}{label}.flypin";
            if (System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            {
                int room = 255 - System.Text.Encoding.UTF8.GetByteCount($"{stamp}_{label}.flypin");
                name = room >= 8 ? $"{stamp}_{fingerprint[..room]}{label}.flypin" : $"{fingerprint[..24]}{label}.flypin";
            }
            string target = System.IO.Path.Combine(destination, name);
            cancel.ThrowIfCancellationRequested();
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target))
            {
                if (await Matches(target)) return false;
                throw new IOException("本机同名记录已变化，未覆盖。");
            }
            known?.Add(fingerprint);
            return true;
        }
        finally { File.Delete(temp); }
    }

    private static EnumerationOptions ScanOptions() => new() {
        MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    private static ZipArchive Open(string path)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            if (file.Length > MaxArchive) throw new InvalidDataException("记录文件过大。");
            return new ZipArchive(file, ZipArchiveMode.Read);
        }
        catch { file.Dispose(); throw; }
    }

    private static XElement Metadata(ZipArchive zip)
    {
        bool layered = zip.Entries.Count == 4 && zip.GetEntry("pin.json") != null && zip.GetEntry("original.png") != null;
        if (!layered && zip.Entries.Count is < 2 or > 3 ||
            zip.Entries.Select(e => e.FullName).Distinct().Count() != zip.Entries.Count ||
            zip.GetEntry("baseline.png") == null || (zip.Entries.Count == 3 && zip.GetEntry("retake.png") == null))
            throw new InvalidDataException("截图记录结构异常。");
        using var input = new MemoryStream(Read(zip, "review.xml", 8 * 1024 * 1024));
        using var reader = XmlReader.Create(input, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8388608
        });
        var info = XElement.Load(reader);
        if (layered != (info.Element("PinVersion") != null) ||
            layered && (info.Elements("PinVersion").Count() != 1 || info.Element("PinVersion")!.Value != "1" ||
                info.Element("Marks")?.HasElements != false))
            throw new InvalidDataException("无法识别可编辑贴图版本。");
        // The original serializer initializes Marks to an empty list when omitted.
        if (info.Name == "ReviewInfo" && !info.Elements("Marks").Any() &&
            info.Elements().All(e => e.Name == "Anchor" || e.Name == "Note" ||
                e.Name == "Captured" || e.Name == "Repeated") &&
            !info.Descendants().Any(e => e.Name.LocalName is "Mark" or "Kind" or "Marks"))
            info.Add(new XElement("Marks"));
        if (info.Name != "ReviewInfo" || info.Elements("Marks").Count() != 1)
            throw new InvalidDataException("无法识别截图记录。");
        return info;
    }

    internal static LegacyReview[] Search(List<LegacyReview> items, string? term) =>
        items.Where(item => item.ToString().Contains(term?.Trim() ?? "", StringComparison.OrdinalIgnoreCase) ||
            System.IO.Path.GetFileName(item.Path).Contains(term?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static (List<LegacyReview>, int) Scan(string folder, CancellationToken cancel)
    {
        List<LegacyReview> items = [];
        int errors = 0;
        if (!Directory.Exists(folder)) return (items, errors);
        foreach (string file in Directory.EnumerateFiles(folder, "*.flypin", ScanOptions()))
        {
            cancel.ThrowIfCancellationRequested();
            try { items.Add(Inspect(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or XmlException or FormatException or OverflowException or ArgumentException) { errors++; }
        }
        return (items.OrderByDescending(item => System.IO.Path.GetFileName(item.Path), StringComparer.Ordinal).ToList(), errors);
    }

    internal static LegacyReview Inspect(string path)
    {
        using var zip = Open(path);
        var info = Metadata(zip);
        string note = (string?)info.Element("Note") ?? "";
        if (note.Length > 16384) note = note[..16384];
        var file = new FileInfo(path);
        return new(path, note, zip.GetEntry("retake.png") != null,
            (DateTime?)info.Element("Captured") ?? default) { Bytes = file.Length, Modified = file.LastWriteTimeUtc };
    }

    internal static (byte[] Png, PinMark[] Marks, bool HasRetake) Load(string path, bool retake)
    {
        using var zip = Open(path);
        var info = Metadata(zip);
        if (info.Element("PinVersion") != null) ReadLayers(zip);
        return Decode(zip, info, retake);
    }

    private static (byte[] Png, PinMark[] Marks, bool HasRetake) Decode(ZipArchive zip, XElement info, bool retake)
    {
        var png = Read(zip, retake ? "retake.png" : "baseline.png", 144 * 1024 * 1024);
        using var codec = SKCodec.Create(new MemoryStream(png)) ?? throw new InvalidDataException("记录图片损坏。");
        if (codec.EncodedFormat != SKEncodedImageFormat.Png) throw new InvalidDataException("记录图片格式异常。");
        var size = new PixelSize(codec.Info.Width, codec.Info.Height);
        DesktopCapture.CheckImageSize(size.Width, size.Height);
        var elements = info.Element("Marks")?.Elements().Take(4097).ToArray() ?? [];
        if (elements.Length > 4096) throw new InvalidDataException("标注数量超出上限。");
        var marks = elements.Select(m => ConvertMark(m, size)).ToArray();
        if (marks.Sum(m => (long)m.Points.Length) > 262144)
            throw new InvalidDataException("标注节点过多，无法完整恢复。");
        PinMark.Renumber(marks);
        return (png, marks, zip.GetEntry("retake.png") != null);
    }

    internal static PinMark ConvertMark(XElement mark, PixelSize size)
    {
        if (mark.Name != "Mark" || mark.Elements().GroupBy(e => e.Name).Any(g => g.Count() > 1))
            throw new InvalidDataException("标注结构异常。");
        int Int(string name, int fallback) => (int?)mark.Element(name) ?? fallback;
        static MarkPoint Point(XElement? p)
        {
            if (p == null || p.Elements("X").Count() != 1 || p.Elements("Y").Count() != 1)
                throw new InvalidDataException("标注缺少坐标。");
            // Old readers use the rounded integer pair. Preserve sub-pixel
            // coordinates for new edits without changing that representation.
            return new((float?)p.Attribute("fx") ?? (int)p.Element("X")!,
                (float?)p.Attribute("fy") ?? (int)p.Element("Y")!);
        }
        var kind = (string?)mark.Element("Kind");
        var tool = kind switch {
            "ignore" => PinTool.Ignore, "box" => PinTool.Box, "ellipse" => PinTool.Ellipse, "pen" => PinTool.Pen,
            "arrow" => PinTool.Arrow, "polyline" => PinTool.Polyline, "curve" => PinTool.Curve,
            "mosaic" => PinTool.Mosaic, "cover" => PinTool.Cover, "highlight" => PinTool.HighlightBox,
            "spotlight" => PinTool.Spotlight, "magnify" => PinTool.Magnify,
            "text" => PinTool.Text, "watermark" => PinTool.Watermark, "number" => PinTool.Number,
            _ => throw new InvalidDataException($"暂不支持此标注（{kind}），已保留原记录。")
        };
        MarkPoint[] points;
        if (tool == PinTool.Pen && (bool?)mark.Attribute("highlighter") == true)
            tool = PinTool.Highlight;
        if (tool is PinTool.Pen or PinTool.Highlight or PinTool.Polyline or PinTool.Curve)
        {
            points = mark.Element("Stroke")?.Elements("Point").Take(65537).Select(Point).ToArray() ?? [];
            if (tool == PinTool.Pen && points.Length == 1) points = [points[0], points[0]];
        }
        else points = [Point(mark.Element("A")), Point(mark.Element("B"))];
        uint color = unchecked((uint)Int("ColorArgb", unchecked((int)0xffd84a2f)));
        if ((bool?)mark.Element("CustomFill") != true)
        {
            if (tool == PinTool.Cover) color = 0xff000000;
            if (tool == PinTool.HighlightBox) color = 0xff55ff7f;
        }
        if (tool == PinTool.Ignore) color = 0xff4682b4;
        int width = Int("Width", 0);
        if (width == 0) width = tool == PinTool.Arrow ? 8 : 5;
        if (tool == PinTool.Mosaic) width = Int("BlockSize", 12);
        PinLabel? label = null;
        if (tool is PinTool.Text or PinTool.Watermark or PinTool.Number)
        {
            float pixels = tool == PinTool.Number ? Int("NumberSize", 14) :
                (float?)mark.Element("TextSize") ?? 16.603f;
            label = new PinLabel((string?)mark.Element("Text") ?? "", 14, Int("NumberOrientation", 0),
                Int("NumberStyle", 0), Int("NumberShape", 0), Int("OpacityPercent", 45)).WithSize(pixels);
        }
        var result = new PinMark(tool, color, width, points) { Label = label, Factor = Int("Magnification", 2),
            ArrowStyle = tool == PinTool.Arrow ? Int("ArrowStyle", 0) : 0 };
        if (!result.Valid(size)) throw new InvalidDataException("标注超出范围，无法完整恢复。");
        return result;
    }
}
