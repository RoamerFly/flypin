using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    // The caller owns the staging directory and commits the complete profile
    // only after all assets and layouts have been validated.
    internal static (int Open, string Notice) ImportLegacyPins(string sourceData, string data,
        ProfileTransfer.Draft draft, CancellationToken cancel)
    {
        var session = new PinImport(data, draft, cancel);
        session.StageDesktop(sourceData);
        StageWindowsPins(sourceData, session, cancel);
        return session.Finish();
    }

    private static void StageWindowsPins(string sourceData, PinImport session, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string source = Path.Combine(sourceData, "pins.flypins");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(source); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("旧贴图会话不能是目录或链接。");
        // 1.0.1 saved the entire session under one preference. Its open
        // records are automatic, not individually pinned across restarts.
        if (!session.AllowSession()) return;
        using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("贴图会话包含重复条目。");
        byte[] Read(string key, int maxBytes)
        {
            if (!entries.TryGetValue(key, out var entry) || entry.Length <= 0 || entry.Length > maxBytes)
                throw new InvalidDataException("贴图会话缺少数据或文件过大。");
            using var stream = entry.Open();
            var bytes = new byte[(int)entry.Length];
            for (int i = 0; i < bytes.Length; i += 65536)
            {
                cancel.ThrowIfCancellationRequested();
                stream.ReadExactly(bytes.AsSpan(i, Math.Min(65536, bytes.Length - i)));
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException("贴图条目大小异常。");
            return bytes;
        }

        using var xml = XmlReader.Create(new MemoryStream(Read("pins.xml", 32*1024*1024)), new XmlReaderSettings {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 32*1024*1024
        });
        var root = XElement.Load(xml);
        if (root.Name != "ArrayOfPinRecord") throw new InvalidDataException("无法识别旧版贴图会话。");
        var records = root.Elements().ToArray();
        // Both versions pop from the end. Visit the newest legacy records first
        // and prepend those that fit, leaving the local queue intact at the end.
        for (int number = records.Length - 1; number >= 0; number--)
        {
            cancel.ThrowIfCancellationRequested();
            var record = records[number];
            if (record.Name != "PinRecord" || record.Elements().GroupBy(x => x.Name).Any(g => g.Count() > 1))
                throw new InvalidDataException("旧贴图记录结构异常。");
            bool Flag(string name, bool fallback = false) => (bool?)record.Element(name) ?? fallback;
            bool closed = Flag("Closed");
            var photo = Read($"{number}.png", 144*1024*1024);
            var gif = entries.ContainsKey($"{number}.gif") ? Read($"{number}.gif", 32*1024*1024) : null;
            var id = closed ? Guid.Empty : LegacyPinId(number, record, photo, gif);
            if (!closed && !session.Reserve(id)) continue;
            var size = DecodeLegacyPhoto(photo);
            int? pausedFrame = null;
            if (gif != null)
            {
                int count = CheckLegacyGif(gif, size, cancel);
                if (Flag("AnimationPaused"))
                {
                    pausedFrame = (int?)record.Element("AnimationFrame") ?? 0;
                    if (pausedFrame < 0 || pausedFrame >= count)
                        throw new InvalidDataException("旧贴图动图帧号超出范围。");
                }
            }

            string extension = gif == null ? ".png" : ".gif";
            byte[] content = gif ?? photo;
            string[] Strings(string name) => record.Element(name)?.Elements("string").Select(x => x.Value).ToArray() ?? [];
            string[] files = Strings("Files");
            string? color = (string?)record.Element("ColorText");
            string? encoded = (string?)record.Element("TextUtf8");
            int selectedFile = 0;
            if (files.Length > 0)
            {
                // Foreign absolute paths cannot be opened by this OS. Retain
                // their original rendered card instead of probing the paths.
                if (files.All(p => Path.IsPathFullyQualified(p) && !p.Contains('\0')))
                {
                    extension = ".files";
                    content = JsonSerializer.SerializeToUtf8Bytes(files);
                    if (content.Length > MaxCardBytes) throw new InvalidDataException("旧贴图文件列表过长。");
                    selectedFile = Math.Clamp((int?)record.Element("SelectedFile") ?? 0, 0, files.Length - 1);
                }
            }
            else if (color != null && PinColor.TryParse(color, out _))
            {
                extension = ".text";
                content = StrictUtf8.GetBytes(CheckedText(color));
            }
            else if (!string.IsNullOrEmpty(encoded))
            {
                extension = ".text";
                content = Convert.FromBase64String(encoded);
                CheckedText(StrictUtf8.GetString(content));
            }
            if (gif != null && extension != ".gif") throw new InvalidDataException("旧贴图类型不一致。");

            var marks = record.Element("Marks")?.Elements().Take(4097)
                .Select(item => LegacyReview.ConvertMark(item, size)).ToArray() ?? [];
            if (marks.Length != 0 && (extension != ".png" ||
                !FlyPin.Core.AnnotationData.ValidLayers(marks, size.Width, size.Height)))
                throw new InvalidDataException("旧贴图标注超出可编辑范围。");
            PinMark.Renumber(marks);
            byte[]? ink = marks.Length == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(new InkData(marks, Flag("MarksHidden")));
            if (ink?.Length > MaxInkBytes) throw new InvalidDataException("旧贴图标注过大。");

            var transform = new PinTransform(((int?)record.Element("Rotation") ?? 0) & 3,
                Flag("Mirror"), Flag("Gray"), Flag("Inverse"), Math.Clamp((int?)record.Element("Brightness") ?? 0, -10, 10));
            var oriented = transform.Oriented(size);
            if (record.Element("Crop") is { } crop)
            {
                var region = new PinCrop((int?)crop.Element("X") ?? 0, (int?)crop.Element("Y") ?? 0,
                    (int?)crop.Element("Width") ?? 0, (int?)crop.Element("Height") ?? 0);
                if (region != default)
                {
                    if (!region.Fits(oriented)) throw new InvalidDataException("旧贴图裁切范围无效。");
                    transform = transform with { Crop = region };
                }
            }
            var groups = Strings("Groups").Distinct(StringComparer.Ordinal).ToArray();
            if (groups.Length > 12 || !groups.All(GroupName)) throw new InvalidDataException("旧贴图分组超出范围。");
            var bounds = record.Element("Bounds");
            int width = (int?)bounds?.Element("Width") ?? 0;
            double scale = width > 0 ? width / (double)(transform.Crop?.Width ?? oriented.Width) : 1;
            var layout = new Layout((int?)bounds?.Element("X") ?? 0, (int?)bounds?.Element("Y") ?? 0,
                scale, selectedFile, pausedFrame, transform, groups, !Flag("Visible", true),
                CleanTitle((string?)record.Element("Title")), NormalOpacity((double?)record.Element("Opacity") ?? 1),
                Flag("Locked"), Flag("Shadow", true), Flag("Through"), Flag("TopMost", true));
            if (closed) layout = layout with { GroupHidden = false, Scale = Math.Min(8, scale),
                Effects = extension == ".files" ? default : transform };
            var metadata = JsonSerializer.SerializeToUtf8Bytes(layout);
            if (metadata.Length > 4096) throw new InvalidDataException("旧贴图布局过大。");
            cancel.ThrowIfCancellationRequested();
            if (closed)
            {
                var item = new ReopenData(extension is ".png" or ".gif" ? content : null, gif != null,
                    extension == ".text" ? StrictUtf8.GetString(content) : null, extension == ".files" ? files : null,
                    metadata, ink);
                session.Prepend(item);
                continue;
            }
            session.StageOpen(id, true, extension, content, metadata, ink);
        }
    }

    private static bool SameClosedPin(ReopenData a, ReopenData b) =>
        a.Gif == b.Gif && a.Text == b.Text && a.Files.AsSpan().SequenceEqual(b.Files) &&
        a.Placement.AsSpan().SequenceEqual(b.Placement) && a.Ink.AsSpan().SequenceEqual(b.Ink) &&
        a.Pixels.AsSpan().SequenceEqual(b.Pixels);

    private static Guid LegacyPinId(int number, XElement record, byte[] photo, byte[]? gif)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> sizes = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(sizes, number);
        BinaryPrimitives.WriteInt32LittleEndian(sizes[4..], photo.Length);
        BinaryPrimitives.WriteInt32LittleEndian(sizes[8..], gif?.Length ?? 0);
        hash.AppendData(sizes);
        hash.AppendData(photo);
        if (gif != null) hash.AppendData(gif);
        hash.AppendData(StrictUtf8.GetBytes(record.ToString(SaveOptions.DisableFormatting)));
        return new Guid(hash.GetHashAndReset().AsSpan(0, 16));
    }

    private static PixelSize DecodeLegacyPhoto(byte[] photo)
    {
        using var codec = SKCodec.Create(new MemoryStream(photo));
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png)
            throw new InvalidDataException("旧贴图原图格式异常。");
        DesktopCapture.CheckImageSize(codec.Info.Width, codec.Info.Height);
        using var decoded = new SKBitmap(codec.Info);
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("旧贴图原图不完整。");
        return new PixelSize(codec.Info.Width, codec.Info.Height);
    }

    private static int CheckLegacyGif(byte[] bytes, PixelSize? expected, CancellationToken cancel)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes));
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Gif ||
            codec.FrameCount is < 2 or > 4096)
            throw new InvalidDataException("动图贴图格式或帧数异常。");
        var size = new PixelSize(codec.Info.Width, codec.Info.Height);
        DesktopCapture.CheckImageSize(size.Width, size.Height);
        if (expected != null && size != expected.Value || (long)size.Width*size.Height > 16_000_000)
            throw new InvalidDataException("动图贴图尺寸异常。");
        using var surface = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var frames = codec.FrameInfo;
        for (int i = 0; i < frames.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            bool reuse = i > 0 && frames[i].RequiredFrame >= 0 &&
                frames[i - 1].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious;
            var options = reuse ? new SKCodecOptions(i, i - 1) : new SKCodecOptions(i);
            if (codec.GetPixels(surface.Info, surface.GetPixels(), surface.RowBytes, options) != SKCodecResult.Success)
                throw new InvalidDataException("旧贴图动图帧不完整。");
        }
        return frames.Length;
    }
}
