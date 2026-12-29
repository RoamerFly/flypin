using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // SelectionGuides uses Aurora.Mint with alpha 213 for the dashed
    // extensions and the opaque theme colour for the magnifier.
    private static readonly Pen DayGuide = new(0xD514684Fu, 1, DashStyle.Dash);
    private static readonly Pen NightGuide = new(0xD57CEEC0u, 1, DashStyle.Dash);
    private static readonly Pen ThirdLine = new(0xDEFFFFFFu, 1, DashStyle.Dash);
    // Dot uses a zero-length stroke with flat caps on Skia. Explicit
    // one-pixel dashes match the visible dotted cross in the old overlay.
    private static readonly Pen CrosshairLine = new(0xEBFFFFFFu, 1, new DashStyle([1d,1d],0));
    private static readonly Pen DayLens = new(0xFF14684Fu, 1);
    private static readonly Pen NightLens = new(0xFF7CEEC0u, 1);

    private void DrawGuides(DrawingContext context, Rect area)
    {
        bool active = guides.GuideMode == 1 || guides.GuideMode == 0 && showAltGuides;
        if (!active && !magnify) return;
        if (area.Width <= 0 || area.Height <= 0 || !hasPointer || !area.Contains(cursor)) return;
        using var clip = context.PushClip(area);
        if (active && (guides.GuideEdges || guides.GuideCenter || guides.GuideThirds))
        {
            var box = GuideSelection(area);
            var line = Dark ? NightGuide : DayGuide;
            if (box.Width > 0 && box.Height > 0)
            {
                if (guides.GuideEdges)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        double x = i == 0 ? box.Left : box.Right;
                        double y = i == 0 ? box.Top : box.Bottom;
                        context.DrawLine(line, new(x, area.Top), new(x, box.Top));
                        context.DrawLine(line, new(x, box.Bottom), new(x, area.Bottom));
                        context.DrawLine(line, new(area.Left, y), new(box.Left, y));
                        context.DrawLine(line, new(box.Right, y), new(area.Right, y));
                    }
                }
                if (guides.GuideCenter) DrawCross(line, box.Center);
                if (guides.GuideThirds && box.Width >= 3 && box.Height >= 3)
                {
                    for (int i = 1; i <= 2; i++)
                    {
                        double x = box.Left + box.Width * i / 3;
                        double y = box.Top + box.Height * i / 3;
                        context.DrawLine(ThirdLine, new(x, box.Top), new(x, box.Bottom));
                        context.DrawLine(ThirdLine, new(box.Left, y), new(box.Right, y));
                    }
                }
            }
        }

        if (Child is { IsVisible: true } bar && bar.Bounds.Contains(cursor)) return;
        var monitor = MonitorBounds(area,byPointer:true).Intersect(area);
        if (!monitor.Contains(cursor)) return;
        using var clipped = context.PushClip(monitor);
        if (active && guides.GuideCursor) DrawCross(CrosshairLine, cursor);
        if (magnify || guides.GuideMagnifier) DrawMagnifier(context,area,monitor);

        void DrawCross(Pen pen, Point at)
        {
            context.DrawLine(pen, new(area.Left, at.Y), new(area.Right, at.Y));
            context.DrawLine(pen, new(at.X, area.Top), new(at.X, area.Bottom));
        }
    }

    private Rect GuideSelection(Rect area)
    {
        if (anchor is Point start && mode != CaptureShapeMode.Freehand)
            return new Rect(start, cursor).Normalize().Intersect(area);
        PixelRect? selection = recalled ?? (CanSnap ? hover : null);
        if (selection == null && vertices.Count >= 2) selection = BoundsOfPath();
        if (selection is not PixelRect box) return default;
        double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
        return new Rect(area.X + box.X * sx, area.Y + box.Y * sy,
            box.Width * sx, box.Height * sy).Intersect(area);
    }

    private Rect LensBounds(Rect monitor)
    {
        double side = Math.Floor(Math.Min(113, Math.Min(monitor.Width, monitor.Height)));
        if (side < 3) return default;
        double x = cursor.X + 18;
        if (x + side > monitor.Right) x = cursor.X - side - 18;
        double above = cursor.Y - side - 8, below = cursor.Y + 48;
        bool lower = above < monitor.Top;
        Rect Place(double y) => new(Math.Clamp(x, monitor.Left, Math.Max(monitor.Left, monitor.Right - side)),
            Math.Clamp(y, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - side)), side, side);
        var lens = Place(lower ? below : above);
        if (Child is { IsVisible: true } bar && bar.Bounds.Intersects(lens))
        {
            var alternate = Place(lower ? above : below);
            if (!bar.Bounds.Intersects(alternate)) lens = alternate;
        }

        return lens;
    }

    private void DrawMagnifier(DrawingContext context,Rect area,Rect monitor)
    {
        var lens = LensBounds(monitor);
        double side = lens.Width;
        if (side < 3) return;

        // Sample the unshaded bitmap, not the selection grid or a render of this control.
        var size = image.PixelSize;
        var sample = SamplePoint(area, size);
        int px = sample.X, py = sample.Y;
        double cell = Math.Clamp((double)guides.MagnifierZoom, 1, Math.Min(100, side));
        int radius = (int)Math.Ceiling(side / (2 * cell));
        int left = Math.Max(0, px - radius), top = Math.Max(0, py - radius);
        int width = Math.Min(size.Width, px + radius + 1) - left;
        int height = Math.Min(size.Height, py + radius + 1) - top;
        // DrawImage takes logical source units even when the source has a non-96 DPI.
        double dx = image.Size.Width / size.Width, dy = image.Size.Height / size.Height;
        var source = new Rect(left * dx, top * dy, width * dx, height * dy);
        double cx = lens.X + Math.Floor((side - cell) / 2);
        double cy = lens.Y + Math.Floor((side - cell) / 2);
        var destination = new Rect(cx + (left - px) * cell, cy + (top - py) * cell,
            width * cell, height * cell);

        using var clip = context.PushClip(lens);
        context.FillRectangle(Brushes.Black, lens);
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            context.DrawImage(image, source, destination);
        double edge = Math.Max(1, cell - 1);
        var border = Dark ? NightLens : DayLens;
        context.DrawRectangle(null, border, new Rect(cx + .5, cy + .5, edge, edge));
        context.DrawRectangle(null, border, new Rect(lens.X + .5, lens.Y + .5, side - 1, side - 1));
    }
}
