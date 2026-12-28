global using CaptureShapeMode = FlyPin.Core.CaptureShapeMode;
using Avalonia;
using Avalonia.Media;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// Locations stay relative to the original bounding box. Repeated keyboard
// adjustments and scaled retakes never round the original vertices.
internal sealed record CaptureShape(CaptureShapeMode Mode, PixelSize Original, PixelPoint[] Points)
{
    internal const int MaxPoints = ShapeData.MaxPoints;
    internal const int MaxText = ShapeData.MaxText;

    internal string Encode() => new ShapeData(Mode, Original.Width, Original.Height,
        Array.ConvertAll(Points, p => new ShapeVertex(p.X, p.Y))).Encode();

    internal static CaptureShape Decode(string value)
    {
        var shape = ShapeData.Decode(value);
        return new(shape.Mode, new(shape.Width, shape.Height),
            Array.ConvertAll(shape.Points, p => new PixelPoint(p.X, p.Y)));
    }

    private IEnumerable<PixelPoint[]> Contours()
    {
        if (Mode != CaptureShapeMode.Blocks) { yield return Points; yield break; }
        for (int i = 0; i < Points.Length; i += 2)
        {
            var a = Points[i];
            var b = Points[i+1];
            yield return [a, new(b.X,a.Y), b, new(a.X,b.Y)];
        }
    }

    internal Geometry Preview(Rect box)
    {
        if (Mode == CaptureShapeMode.Ellipse) return new EllipseGeometry(box);
        Point Map(PixelPoint p) => new(box.X + p.X * box.Width / Original.Width,
            box.Y + p.Y * box.Height / Original.Height);
        var geometry = new StreamGeometry();
        using var pen = geometry.Open();
        pen.SetFillRule(FillRule.NonZero);
        foreach (var contour in Contours())
        {
            pen.BeginFigure(Map(contour[0]), true);
            for (int i = 1; i < contour.Length; i++) pen.LineTo(Map(contour[i]));
            pen.EndFigure(true);
        }
        return geometry;
    }

    internal SKBitmap Apply(SKBitmap part)
    {
        using var path = new SKPath { FillType = SKPathFillType.Winding };
        if (Mode == CaptureShapeMode.Ellipse) path.AddOval(new SKRect(0,0,part.Width,part.Height));
        else
        {
            SKPoint Map(PixelPoint p) => new(p.X * (float)part.Width / Original.Width,
                p.Y * (float)part.Height / Original.Height);
            foreach (var contour in Contours()) path.AddPoly(contour.Select(Map).ToArray(), true);
        }
        var result = new SKBitmap(part.Width, part.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.Transparent);
            canvas.ClipPath(path, SKClipOperation.Intersect, false);
            if (canvas.IsClipEmpty) throw new IOException("选区没有有效像素，请重新框选。");
            canvas.DrawBitmap(part, 0, 0);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
