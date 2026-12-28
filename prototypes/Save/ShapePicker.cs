using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private Action<CaptureShape?>? picked;
    private CaptureShape? shape;
    private CaptureShapeMode mode;
    private readonly List<PixelPoint> vertices = [];
    private IPointer? draftPointer;
    private static readonly string[] Modes = ["矩形 / 窗口", "椭圆", "自由选区", "多边形", "多区域 / 多窗口"];

    private void ResetShape(CaptureShapeMode next)
    {
        anchor = null;
        if (draftPointer?.Captured == this) draftPointer.Capture(null);
        draftPointer = null;
        mode = next;
        targets?.CancelControls();
        hover = null;
        vertices.Clear();
        recalled = null;
        shape = null;
        regionIndex = -1;
        notice = null;
        if (hasPointer && CanSnap) Hover(cursor);
        InvalidateVisual();
    }

    private PixelPoint Pixel(Point point) => ToPixels(ContentRect(), selectionSize, point, point).Position;

    private void Append(Point point)
    {
        var pixel = Pixel(point);
        if (vertices.Count > 0 && vertices[^1] == pixel) return;
        if (vertices.Count < CaptureShape.MaxPoints) vertices.Add(pixel);
        else notice = "已达到选区点数上限，请撤销或重新绘制";
    }

    private PixelRect BoundsOfPath()
    {
        int left = vertices.Min(p => p.X), top = vertices.Min(p => p.Y);
        return new(left, top, vertices.Max(p => p.X) - left, vertices.Max(p => p.Y) - top);
    }

    private void FinishPath(bool adjust)
    {
        if (vertices.Count < (mode == CaptureShapeMode.Blocks ? 2 : 3)) return;
        var box = BoundsOfPath();
        if (box.Width < 2 || box.Height < 2) return;
        shape = new(mode, box.Size, vertices.Select(p => new PixelPoint(p.X-box.X, p.Y-box.Y)).ToArray());
        vertices.Clear();
        notice = null;
        if (adjust) recalled = box;
        else confirm(box);
        InvalidateVisual();
    }

    private bool ShapeKey(KeyEventArgs e)
    {
        if (picked == null || recalled != null) return false;
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            ResetShape((CaptureShapeMode)(((int)mode + (e.KeyModifiers == KeyModifiers.None ? 1 : Modes.Length-1)) % Modes.Length));
            return true;
        }
        if (anchor != null) return false;
        if (e.KeyModifiers == KeyModifiers.None && e.Key is >= Key.D1 and <= Key.D5)
        {
            ResetShape((CaptureShapeMode)(e.Key - Key.D1));
            return true;
        }
        if (mode == CaptureShapeMode.Rectangle) return false;
        if (e.Key == Key.Back && vertices.Count > 0)
        {
            int count = mode == CaptureShapeMode.Blocks ? 2 : 1;
            vertices.RemoveRange(vertices.Count-count, count);
            notice = null;
            InvalidateVisual();
            return true;
        }
        if (e.Key != Key.Enter) return false;
        // An incomplete shape must never fall back to a full screen capture.
        if (mode is CaptureShapeMode.Polygon or CaptureShapeMode.Blocks)
            FinishPath(KeepSelection(e.KeyModifiers));
        return true;
    }

    private void Reveal(DrawingContext context, Rect area, Geometry geometry)
    {
        using (context.PushGeometryClip(geometry)) context.DrawImage(image, area);
        if (recalled == null || custom || confirmPortal) context.DrawGeometry(null, border, geometry);
    }

    private void DrawDraft(DrawingContext context, Rect area)
    {
        Point Map(PixelPoint p) => new(area.X + p.X * area.Width / selectionSize.Width,
            area.Y + p.Y * area.Height / selectionSize.Height);
        if (mode == CaptureShapeMode.Blocks && vertices.Count != 0)
        {
            var preview = new CaptureShape(mode, selectionSize, vertices.ToArray());
            Reveal(context, area, preview.Preview(area));
        }
        else if (vertices.Count > 0)
        {
            for (int i = 1; i < vertices.Count; i++)
                context.DrawLine(border, Map(vertices[i-1]), Map(vertices[i]));
            context.DrawLine(border, Map(vertices[^1]), cursor);
            if (vertices.Count > 1) context.DrawLine(border, cursor, Map(vertices[0]));
            context.DrawEllipse(border.Brush, null, Map(vertices[0]), 3, 3);
        }
    }
}
