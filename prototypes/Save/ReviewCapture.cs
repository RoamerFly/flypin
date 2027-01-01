using System.IO.Compression;
using System.Xml.Linq;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

// Desktop units and capture pixels may differ on Retina and portal screenshots.
internal sealed record ReviewAnchor(PixelRect Display, PixelSize Frame, PixelRect Selection, string Backend, string? Shape = null)
{
    // Live targets are transient. The XML representation never serializes
    // a native handle or restores authorization from a previous process.
    internal LivePinTarget? ActiveWindow { get; init; }
    internal bool NeedsWindow { get; init; }
    internal RetakeWindow? SavedWindow { get; init; }

    internal static string CurrentBackend => DesktopCapture.UsesPortal ? "portal" :
        OperatingSystem.IsMacOS() ? "mac" : OperatingSystem.IsWindows() ? "win" : "x11";
    internal sealed class LayoutChangedException() : IOException("屏幕布局、缩放或截图来源已变化，请使用重新框选。") { }

    // Screenshot returns an authorized image, not the desktop origin or a stable source ID.
    internal static PixelRect ImageArea(PixelRect display,PixelSize frame) =>
        DesktopCapture.UsesPortal ? new PixelRect(frame) : display;

    internal PixelRect Resolve(PixelRect[] displays)
    {
        if (NeedsWindow && ActiveWindow == null)
            throw new IOException("这条记录绑定了原窗口，重新打开后需重新定位复拍。");
        if (Backend == "window") throw new IOException("该记录来自窗口共享，请点“窗口复拍”重新选择窗口。");
        if (Backend != CurrentBackend) throw new LayoutChangedException();
        if (Backend=="portal")
        {
            Region(Frame);
            return new PixelRect(Frame);
        }
        if (displays.Length == 0) throw new LayoutChangedException();
        if (displays.Contains(Display)) return Display;
        if (Backend == "mac" && MacPointer.CombinedFrame(displays) == Frame &&
            DesktopCapture.Combined(displays) == Display)
        {
            var space = new RegionSpace(Display, Frame, displays, Backend);
            if (space.Local(space.Entry(Region(Frame))) != null) return Display;
        }
        if (!OperatingSystem.IsMacOS() && !DesktopCapture.UsesPortal &&
            DesktopCapture.Combined(displays) == Display && Frame == Display.Size)
        {
            // A rearranged desktop may keep the same bounds but put a gap
            // inside the old crop. Reuse the placement rules before retaking.
            var space = new RegionSpace(Display, Frame, displays, Backend);
            if (space.Local(space.Entry(Region(Frame))) != null) return Display;
        }
        throw new LayoutChangedException();
    }

    internal PixelRect Region(PixelSize actual)
    {
        if (actual != Frame || Selection.X < 0 || Selection.Y < 0 || Selection.Width < 1 || Selection.Height < 1 ||
            Selection.X > Frame.Width - Selection.Width || Selection.Y > Frame.Height - Selection.Height)
            throw new LayoutChangedException();
        return Selection;
    }

    internal XElement Xml()
    {
        static XElement Box(string name, PixelRect r) => new(name, new XElement("X", r.X), new XElement("Y", r.Y),
            new XElement("Width", r.Width), new XElement("Height", r.Height));
        string source = Shape != null ? "shape-" + Backend :
            ActiveWindow != null || NeedsWindow ? "bound-" + Backend : Backend;
        var anchor = new XElement("Anchor", new XElement("CaptureSource", source), Box("Display", Display),
            Box("Frame", new PixelRect(Frame)), Box("Selection", Selection));
        if (ActiveWindow != null || NeedsWindow)
            (ActiveWindow?.Geometry ?? SavedWindow)?.Write(anchor.Element("Selection")!);
        if (Shape != null) anchor.Add(new XElement("Shape", Shape));
        else if (Frame == Display.Size && Backend is not ("portal" or "window") && ActiveWindow == null && !NeedsWindow)
            anchor.Add(Box("Area", new PixelRect(Display.X + Selection.X, Display.Y + Selection.Y,
                Selection.Width, Selection.Height)));
        return anchor;
    }

    internal static ReviewAnchor Read(XElement info, PixelRect[] displays)
    {
        const string missing = "这条记录没有可用的屏幕位置，请使用重新框选。";
        var node = info.Element("Anchor") ?? throw new IOException(missing);
        PixelRect Box(string name)
        {
            var r = node.Element(name) ?? throw new IOException(missing);
            int Value(string key) => (int?)r.Element(key) ?? throw new IOException(missing);
            return new(Value("X"), Value("Y"), Value("Width"), Value("Height"));
        }
        if ((string?)node.Element("CaptureSource") is string backend)
        {
            bool shaped = backend.StartsWith("shape-", StringComparison.Ordinal);
            bool bound = backend.StartsWith("bound-", StringComparison.Ordinal);
            if (node.Elements("Shape").Count() != (shaped ? 1 : 0)) throw new IOException(missing);
            string? shape = node.Element("Shape")?.Value;
            if (shape != null) CaptureShape.Decode(shape);
            return new(Box("Display"), Box("Frame").Size, Box("Selection"), shaped || bound ? backend[6..] : backend, shape)
                { NeedsWindow = bound, SavedWindow = bound ? RetakeWindow.Read(node.Element("Selection")!) : null };
        }
        if (node.Element("Shape") != null) throw new IOException(missing);
        // A legacy live window handle cannot be treated as a fixed desktop region.
        if (DesktopCapture.UsesPortal || OperatingSystem.IsMacOS()) throw new IOException(missing);
        var area = Box("Area");
        if ((long?)node.Element("Handle") is not (null or 0))
        {
            // A legacy handle is never reused. Only the relative geometry is
            // useful when the user explicitly clicks a matching window.
            var window = Box("Window");
            if (area.Width < 1 || area.Height < 1 || !window.Contains(area)) throw new IOException(missing);
            return new(window,window.Size,new(area.X-window.X,area.Y-window.Y,area.Width,area.Height),"win") {
                NeedsWindow = true,
                SavedWindow = new(window.Size,new(area.X-window.X,area.Y-window.Y),(uint?)node.Element("Dpi") ?? 0)
            };
        }
        foreach (var display in displays)
        {
            long x = (long)area.X - display.X, y = (long)area.Y - display.Y;
            if (x < 0 || y < 0 || area.Width < 1 || area.Height < 1 ||
                x + area.Width > display.Width || y + area.Height > display.Height) continue;
            return new(display, display.Size, new((int)x, (int)y, area.Width, area.Height), CurrentBackend);
        }
        throw new IOException(missing);
    }
}

internal sealed record ReviewSeed(XElement Info, byte[] Baseline, PixelSize Size);

internal sealed partial class ReviewCapture(ReviewSeed? seed, ReviewAnchor? fixedArea)
{
    internal ReviewAnchor? Fixed { get; private set; } = fixedArea;
    internal RetakePlacement? Relocation { get; init; }
    internal ReviewAnchor? Anchor { get; private set; }
    internal byte[]? Png { get; private set; }
    internal DateTime Taken { get; private set; }
    internal bool Resized => seed != null && seed.Size != Anchor?.Selection.Size;

    internal void Capture(SKBitmap part, PixelRect display, PixelSize frame, PixelRect region, bool window = false,
        CaptureShape? shape = null, LivePinTarget? liveTarget = null)
    {
        if (!window && seed != null && region.Size != seed.Size)
            throw new IOException($"请重新框选 {seed.Size.Width} × {seed.Size.Height} px 的区域，复拍尺寸需与基准一致。");
        if (Relocation?.Window is { } expected && (liveTarget?.Selected != region ||
            liveTarget.Geometry is not { } current || expected != current))
            throw new IOException("窗口尺寸或缩放已变化，请重新定位复拍。");
        Taken = DateTime.Now;
        Anchor = new(window ? display : ReviewAnchor.ImageArea(display,frame), frame, region,
            window ? "window" : ReviewAnchor.CurrentBackend, shape?.Encode())
            { ActiveWindow = shape == null ? liveTarget ?? Fixed?.ActiveWindow : null };
        Anchor.Region(frame);
        if (region.Width != part.Width || region.Height != part.Height) throw new IOException("选区不完整。");
        DesktopCapture.CheckImageSize(part.Width, part.Height);
        using var masked = shape?.Apply(part);
        using var data = ChatImage.EncodePng(masked ?? part, seed?.Size.Width ?? part.Width, seed?.Size.Height ?? part.Height);
        Png = data.ToArray();
    }

    internal async Task<LegacyReview> Save(string folder, CancellationToken cancel)
    {
        if (Anchor == null || Png == null) throw new IOException("没有选中截图。");
        var info = seed == null ? new XElement("ReviewInfo", new XElement("Captured", Taken),
            new XElement("Note", ""), new XElement("Marks")) : new XElement(seed.Info);
        info.Elements("Anchor").Remove();
        info.Elements("AutomaticFile").Remove();
        info.AddFirst(Anchor.Xml());
        if (seed != null) info.SetElementValue("Repeated", Taken);
        return await LegacyReview.Store(folder, Taken, info, seed?.Baseline ?? Png, seed == null ? null : Png, cancel);
    }
}

internal sealed partial record LegacyReview
{
    internal ReviewSeed Seed()
    {
        Verify();
        using var zip = Open(Path);
        var info = Metadata(zip);
        var baseline = Decode(zip, info, false);
        PinWindow.CheckInkSize(baseline.Marks);
        using var codec = SKCodec.Create(new MemoryStream(baseline.Png));
        using var image = new SKBitmap(codec.Info);
        if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
            throw new IOException("基准图解码不完整。");
        info.Elements("PinVersion").Remove();
        return new(info, baseline.Png, new(image.Width, image.Height));
    }

    internal static async Task<LegacyReview> Store(string folder, DateTime taken, XElement info, byte[] baseline,
        byte[]? repeat, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        using var writer = await AcquireWriter(folder, cancel);
        return WriteArchive(folder, taken, info, baseline, repeat, cancel);
    }

    private static LegacyReview WriteArchive(string folder, DateTime taken, XElement info, byte[] baseline,
        byte[]? repeat, CancellationToken cancel, bool automatic = false)
    {
        string id = Guid.NewGuid().ToString("N");
        string stamp = taken.ToString("yyyy-MM-dd_HH-mm-ss-fff", System.Globalization.CultureInfo.InvariantCulture);
        string name = automatic ? $"{stamp}_{id}{AutoSuffix}" :
            $"{stamp}_{id[..8]}--{(repeat == null ? "基准" : "复拍")}.flypin";
        if (automatic) info.SetElementValue("AutomaticFile", name);
        string path = System.IO.Path.Combine(folder, name);
        string temp = System.IO.Path.Combine(folder, $".{id}.tmp");
        var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
                {
                    using (var xml = zip.CreateEntry("review.xml").Open()) info.Save(xml);
                    void Write(string name, byte[] data)
                    {
                        cancel.ThrowIfCancellationRequested();
                        using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                        stream.Write(data);
                    }
                    Write("baseline.png", baseline);
                    if (repeat != null) Write("retake.png", repeat);
                }
                file.Flush(true);
            }
            var result = Inspect(temp);
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, path);
            return result with { Path = path };
        }
        finally { File.Delete(temp); }
    }
}
