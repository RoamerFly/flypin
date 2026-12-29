using System.Xml.Linq;
using Avalonia;
using Avalonia.Input;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Only geometry survives a restart. A new window identity must always
// originate in the current native hit list and an explicit pointer click.
internal sealed record RetakeWindow(PixelSize Size, PixelPoint Offset, uint Dpi)
{
    internal void Write(XElement box) => box.Add(
        new XAttribute("windowWidth",Size.Width), new XAttribute("windowHeight",Size.Height),
        new XAttribute("offsetX",Offset.X),new XAttribute("offsetY",Offset.Y),new XAttribute("dpi",Dpi));

    internal static RetakeWindow? Read(XElement box)
    {
        if (box.Attribute("windowWidth") == null) return null;
        int Field(string key) => int.TryParse((string?)box.Attribute(key),out var value) && value >= 0
            ? value : throw new IOException("基准窗口位置无效。");
        return new(new(Field("windowWidth"),Field("windowHeight")),new(Field("offsetX"),Field("offsetY")),
            (uint)Field("dpi"));
    }

    internal PixelRect? Match(PixelRect frame, uint dpi, PixelSize selection)
    {
        if (Size != frame.Size || Dpi != dpi || Offset.X < 0 || Offset.Y < 0 ||
            Offset.X > Size.Width-selection.Width || Offset.Y > Size.Height-selection.Height) return null;
        return new PixelRect(frame.X+Offset.X,frame.Y+Offset.Y,selection.Width,selection.Height);
    }
}

internal sealed partial class LivePinTarget
{
    internal RetakeWindow? Geometry => proof is { } identity
        ? new(frame.Size,new(selected.X-frame.X,selected.Y-frame.Y),identity.Dpi) : null;

    internal PixelRect? Reposition(RetakeWindow expected, PixelSize size) =>
        proof is { } identity ? expected.Match(frame,identity.Dpi,size) : null;
}

internal sealed record RetakePlacement(PixelSize Size, RetakeWindow? Window)
{
    internal static RetakePlacement Create(PixelSize size, ReviewAnchor? source)
    {
        if (source?.ActiveWindow == null && source?.NeedsWindow != true) return new(size,null);
        var geometry = source.ActiveWindow?.Geometry ?? source.SavedWindow;
        if (geometry == null || DesktopCapture.UsesPortal || source.Backend != ReviewAnchor.CurrentBackend)
            throw new IOException("原窗口信息不可用，请重新截图设为基准。");
        return new(size,geometry);
    }

    internal string Hint => Window == null ? "点击新选区左上角   ·   Esc 取消" : "点击同尺寸窗口以复拍   ·   Esc 取消";

    internal PixelRect? At(PixelPoint point, PixelSize frame, SnapTargets? scene, PixelRect[] monitors)
    {
        PixelRect? area = Window == null ? new PixelRect(point,Size) :
            scene?.LiveTarget(point,new PixelRect(point,new PixelSize(1,1)))?.Reposition(Window,Size);
        if (area is not { } box || box.X < 0 || box.Y < 0 || box.X > frame.Width-Size.Width ||
            box.Y > frame.Height-Size.Height || monitors.Length != 0 && !box.Box().CoveredBy(monitors.Select(x=>x.Box()).ToArray()))
            return null;
        if (Window != null && scene?.LiveTarget(point,box)?.Geometry != Window) return null;
        return box;
    }
}

internal sealed partial class RegionPicker
{
    private RetakePlacement? relocation;

    private void PreviewRetake()
    {
        notice = null;
        hover = ContentRect().Contains(cursor) ? relocation!.At(Pixel(cursor),selectionSize,targets,monitorAreas) : null;
        InvalidateVisual();
    }

    private void ChooseRetake()
    {
        PreviewRetake();
        if (draftPointer?.Captured == this) draftPointer.Capture(null);
        if (hover is not { } area)
        {
            notice = relocation!.Window == null ? "选区超出屏幕，请移动选区后再试。" :
                "窗口尺寸或缩放不一致，请点击同尺寸窗口以复拍。";
            InvalidateVisual();
            return;
        }
        if (relocation!.Window != null) snapHit = (Pixel(cursor),area);
        confirm(area);
    }
}
