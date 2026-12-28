using Avalonia;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private const double EraserRadius = 8;
    private EraseStroke? eraser;

    // Keep the original layers intact until release. Even repeatedly passing
    // over a cover must not erase the annotations underneath that cover.
    private sealed class EraseStroke(PinMark[] layers, Point cursor)
    {
        internal readonly PinMark[] Layers = layers;
        internal readonly HashSet<int> Hits = [];
        internal readonly Rect[] Bounds = layers.Select(BoundsOf).ToArray();
        internal Point Cursor = cursor;

        private static Rect BoundsOf(PinMark mark)
        {
            // Measure labels once per gesture, not at every pointer sample.
            var points = mark.SelectionPoints();
            float left = points[0].X, right = left, top = points[0].Y, bottom = top;
            foreach (var point in points)
            {
                left = Math.Min(left, point.X);
                right = Math.Max(right, point.X);
                top = Math.Min(top, point.Y);
                bottom = Math.Max(bottom, point.Y);
            }
            return new Rect(left, top, right - left, bottom - top);
        }

        internal void Track(MarkPoint point, float tolerance)
        {
            for (int i = Layers.Length - 1; i >= 0; i--)
            {
                var mark = Layers[i];
                var box = Bounds[i];
                float reach = tolerance + (mark.Label == null ? mark.StrokeWidth * .5f : 0);
                // Cardinal spline control points may extend 1/6 of the span
                // beyond the nodes. Exclude distant curves before stroking them.
                if (mark.Tool == PinTool.Curve) reach += (float)Math.Max(box.Width, box.Height) / 6;
                if (point.X < box.X - reach || point.X > box.Right + reach ||
                    point.Y < box.Y - reach || point.Y > box.Bottom + reach) continue;
                if (mark.Label == null && !mark.Hit(point, tolerance)) continue;
                Hits.Add(i);
                break;
            }
        }
    }

    private void BeginErase(Point start)
    {
        activeMark = -1;
        eraser = new EraseStroke(marks, start);
        SweepErase(start);
    }

    private void SweepErase(Point end)
    {
        if (eraser is not { } stroke || stroke.Layers != marks) return;
        var area = PictureBounds();
        if (area.Width <= 0 || area.Height <= 0) return;
        // Interpolate sparse pointer events in view coordinates. Original()
        // then accounts for crop, zoom, mirror and rotation for each sample.
        var start = stroke.Cursor;
        double dx = end.X - start.X, dy = end.Y - start.Y;
        int steps = (int)Math.Clamp(Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 4), 1, 8192);
        float tolerance = (float)(EraserRadius * SnapshotSize.Width / area.Width);
        for (int i = 1; i <= steps; i++)
        {
            var sample = new Point(start.X + dx * i / steps, start.Y + dy * i / steps);
            if (area.Contains(sample)) stroke.Track(Original(sample), tolerance);
        }
        stroke.Cursor = end;
        preview?.InvalidateVisual();
    }

    private void EndErase(Point end)
    {
        SweepErase(end);
        var stroke = eraser;
        eraser = null;
        preview?.InvalidateVisual();
        if (stroke == null || stroke.Layers != marks || stroke.Hits.Count == 0) return;
        CommitInk(marks.Where((_, i) => !stroke.Hits.Contains(i)).ToArray());
    }

    private void DrawEraser(DrawingContext context)
    {
        if (eraser is not { } stroke) return;
        using var clip = context.PushClip(PictureBounds());
        var edge = new Pen(Brushes.White, 3);
        var dashed = new Pen(Brushes.Teal, 1.5, DashStyle.Dash);
        foreach (int i in stroke.Hits)
        {
            var box = stroke.Bounds[i];
            var a = OnPin(new((float)box.X, (float)box.Y));
            var b = OnPin(new((float)box.Right, (float)box.Bottom));
            var view = new Rect(a, b).Normalize();
            var outline = new Rect(view.X - 3, view.Y - 3, view.Width + 6, view.Height + 6);
            context.DrawRectangle(null, edge, outline);
            context.DrawRectangle(null, dashed, outline);
        }
        context.DrawEllipse(null, edge, stroke.Cursor, EraserRadius, EraserRadius);
        context.DrawEllipse(null, new Pen(Brushes.Teal, 1.5), stroke.Cursor, EraserRadius, EraserRadius);
    }
}
