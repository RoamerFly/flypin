using SkiaSharp;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial record LegacyReview
{
    private long Bytes { get; init; }
    private DateTime Modified { get; init; }

    private void Verify()
    {
        var file = new FileInfo(Path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            file.Length != Bytes || file.LastWriteTimeUtc != Modified)
            throw new IOException("文件已变动，请重新读取目录。");
    }

    private void VerifyLocal(string folder)
    {
        if (System.IO.Path.GetDirectoryName(Path) != folder ||
            !Path.EndsWith(".flypin", StringComparison.OrdinalIgnoreCase))
            throw new IOException("只允许更改本机历史。");
        Verify();
    }

    private static bool AutomaticName(string name) => name.Length == 56 + AutoSuffix.Length &&
        name.EndsWith(AutoSuffix, StringComparison.OrdinalIgnoreCase) && name[23] == '_' &&
        Guid.TryParseExact(name.AsSpan(24, 32), "N", out _);

    private static bool AutomaticStem(string name) => name.Length > 58 && name[23] == '_' &&
        name.AsSpan(56,2).SequenceEqual("--") && Guid.TryParseExact(name.AsSpan(24,32), "N", out _);

    internal string Label
    {
        get
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(Path);
            int split = stem.IndexOf("--", StringComparison.Ordinal);
            return split < 0 ? stem : stem[(split + 2)..];
        }
    }

    internal async Task<LegacyReview> RenameLocal(string value, CancellationToken cancel)
    {
        string label = value.Trim().Normalize();
        if (label.Length is 0 or > 72 || label.EndsWith('.') || label.Any(char.IsControl) ||
            label.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new IOException("名称限 1–72 个字符，请勿包含路径符号或以点结尾。");
        string stem = System.IO.Path.GetFileNameWithoutExtension(Path);
        int split = stem.IndexOf("--", StringComparison.Ordinal);
        string name = (split < 0 ? stem : stem[..split]) + "--" + label + ".flypin";
        if (!OperatingSystem.IsWindows() && System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            throw new IOException("文件名过长，请缩短名称。");
        // A restored or renamed record may still contain its original
        // AutomaticFile marker. Never recreate that automatic filename.
        if (AutomaticName(name)) throw new IOException("“自动截图”是自动保存的保留名称，请换一个名称。");
        string home = System.IO.Path.Combine(Portable.Data, "history");
        using var writer = await AcquireWriter(home, cancel);
        if (new DirectoryInfo(home).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("无法更改链接目录中的记录。");
        VerifyLocal(home);
        string target = System.IO.Path.Combine(home, name);
        if (target == Path) return this;
        cancel.ThrowIfCancellationRequested();
        try { File.Move(Path, target); }
        catch (IOException) when (System.IO.Path.Exists(target)) { throw new IOException("同名记录已存在，请换一个名称。"); }
        return this with { Path = target };
    }

    internal static async Task<int> MoveLocal(LegacyReview[] items, bool restore, CancellationToken cancel)
    {
        var home = System.IO.Path.Combine(Portable.Data, "history");
        var trash = home + "-trash";
        var (from, to) = restore ? (trash, home) : (home, trash);
        Directory.CreateDirectory(to);
        using var writer = await AcquireWriter(home, cancel);
        if (new DirectoryInfo(from).Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            new DirectoryInfo(to).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("无法安全移动链接目录中的记录。");
        int protectedCount = 0, failed = 0;
        string? firstError = null;
        foreach (var item in items)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                item.VerifyLocal(from);
                string name = System.IO.Path.GetFileName(item.Path);
                bool protect = restore && AutomaticStem(name);
                // Keep the archive itself byte-identical, including notes and
                // layers. A manual restore must survive the next history trim.
                // Use a manual record's short identity so subsequent renames
                // cannot put an intentionally restored archive back on expiry.
                if (protect) name = name[..32] + (AutomaticName(name) ? "--自动截图（已还原）.flypin" : name[56..]);
                MoveNew(item.Path, to, name);
                if (protect) protectedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                firstError ??= System.IO.Path.GetFileName(item.Path) + "  " + ex.Message;
            }
        }
        if (failed > 0)
            throw new IOException($"已{(restore ? "还原" : "移走")} {items.Length - failed} / {items.Length} 条，{failed} 条未移动。{firstError}");
        return protectedCount;
    }

    private static void MoveNew(string source, string folder, string name)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(name);
        var ext = System.IO.Path.GetExtension(name);
        for (int i = 0; ; i++)
        {
            // HistoryWindow.ExportTo uses ImageOutput.SaveFile's numeric
            // suffix for PNGs. Recycle-bin names keep their separate convention.
            string next = i == 0 ? name : ext.Equals(".png",StringComparison.OrdinalIgnoreCase) ?
                $"{stem}_{i}{ext}" : $"{stem} ({i}){ext}";
            string target = System.IO.Path.Combine(folder,next);
            try { File.Move(source, target); return; }
            catch (IOException) when (i < 999 && File.Exists(target)) { }
        }
    }

    private async Task<byte[]> Sheet(CancellationToken cancel)
    {
        if (!Retake)
        {
            var image = await Task.Run(() => { Verify(); return Load(Path, false); }, cancel);
            cancel.ThrowIfCancellationRequested();
            return PinWindow.Flatten(image.Png, image.Marks);
        }
        var diff = await Task.Run(() => Difference(cancel), cancel);
        var regions = await Task.Run(() => diff.Regions([], cancel), cancel);
        var marked = await Task.Run(() => diff.Highlight(regions), cancel);
        cancel.ThrowIfCancellationRequested();
        return Compare(PinWindow.Flatten(diff.Before, diff.Marks), PinWindow.Flatten(marked, diff.Marks),
            Description(diff, regions.Length));
    }

    internal static async Task ExportPdf(LegacyReview[] items, string folder, CancellationToken cancel,
                                         Action<int> progress, string? destination = null)
    {
        if (items.Length == 0) throw new IOException("请选择截图记录。");
        if (destination != null && (!System.IO.Path.IsPathFullyQualified(destination) ||
            System.IO.Path.GetDirectoryName(destination) != folder ||
            !System.IO.Path.GetExtension(destination).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("请指定 PDF 文件。");
        cancel.ThrowIfCancellationRequested();
        var temp = System.IO.Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            {
                using (var document = SKDocument.CreatePdf(stream) ?? throw new IOException("无法创建 PDF。"))
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        progress(i + 1);
                        var png = await items[i].Sheet(cancel);
                        await Task.Run(() => {
                            using var image = SKBitmap.Decode(png) ?? throw new IOException("无法解码 PDF 页面。");
                            using var page = document.BeginPage(image.Width, image.Height);
                            page.Clear(SKColors.White);
                            page.DrawBitmap(image, 0, 0);
                            document.EndPage();
                        }, cancel);
                    }
                    await Task.Run(document.Close, cancel);
                }
                stream.Flush(true);
            }
            cancel.ThrowIfCancellationRequested();
            if (destination == null) MoveNew(temp, folder, "FlyPin.pdf");
            else File.Move(temp,destination,overwrite:true);
        }
        finally { File.Delete(temp); }
    }

    internal async Task Export(string folder, CancellationToken cancel)
    {
        var png = await Sheet(cancel);
        await Task.Run(() => {
            var temp = System.IO.Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (stream)
                {
                    stream.Write(png);
                    stream.Flush(true);
                }
                cancel.ThrowIfCancellationRequested();
                MoveNew(temp, folder, System.IO.Path.GetFileNameWithoutExtension(Path) + ".png");
            }
            finally { File.Delete(temp); }
        }, cancel);
    }

    internal string Description(ReviewDiff diff, int count)
    {
        string first = Captured == default ? "" : $"  基准 {Captured:yyyy-MM-dd HH:mm}";
        string last = diff.Repeated is DateTime time && time != default ? $"  复拍 {time:yyyy-MM-dd HH:mm}" : "";
        string result = count == 0 ? "未检出显著差异" : $"橙色标出变化区域（{count} 条）";
        return $"前后对照 · {diff.Size.Width} × {diff.Size.Height} px{first}{last}  ·  {result}\n{Note}".TrimEnd();
    }

    internal static byte[] Compare(byte[] before, byte[] after, string description)
    {
        using var a = new Bitmap(new MemoryStream(before));
        using var b = new Bitmap(new MemoryStream(after));
        if (a.PixelSize != b.PixelSize) throw new IOException("两张截图尺寸不同，无法生成对照图。");
        var size = a.PixelSize;
        var scale = Math.Min(1, Math.Min(1900d / size.Width, 2000d / size.Height));
        int w = Math.Max(1, (int)(size.Width * scale)), h = Math.Max(1, (int)(size.Height * scale));
        int width = Math.Max(420, w * 2 + 36);
        FormattedText Label(string text) => new(text, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 15, Brushes.Black) { MaxTextWidth = width - 24 };
        var caption = Label(description);
        int height = h + 62 + (int)Math.Ceiling(caption.Height);
        DesktopCapture.CheckImageSize(width, height);
        using var sheet = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        using (var context = sheet.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.White, new Rect(0, 0, width, height));
            context.DrawText(Label("基准"), new Point(12, 5));
            context.DrawText(Label("复拍"), new Point(w + 24, 5));
            context.DrawImage(a, new Rect(12, 32, w, h));
            context.DrawImage(b, new Rect(w + 24, 32, w, h));
            context.DrawText(caption, new Point(12, h + 42));
        }
        using var stream = new MemoryStream();
        sheet.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }
}

internal sealed partial class PinWindow
{
    internal static byte[] Flatten(byte[] png, PinMark[] marks)
    {
        var pin = FromReview(png, marks, _ => { });
        try { return pin.Png(); }
        finally { pin.ExitSession(false); }
    }
}
