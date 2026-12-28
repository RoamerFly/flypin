using System.Globalization;
using System.Text;

namespace FlyPin.Core;

// These numeric values appear in existing history and review files.
// A plain rectangle has no shape string.
public enum CaptureShapeMode { Rectangle = 0, Ellipse = 1, Freehand = 2, Polygon = 3, Blocks = 4 }

public readonly record struct ShapeVertex(int X, int Y);

// Store coordinates relative to the original bounding box, even after a resized retake.
public sealed record ShapeData(CaptureShapeMode Mode, int Width, int Height, ShapeVertex[] Points)
{
    public const int MaxPoints = 8192;
    public const int MaxText = 140_000;
    private const int MaxSide = 1_000_000;

    private static IOException Invalid() => new("选区形状损坏，请重新框选。");

    private static bool ValidHeader(CaptureShapeMode mode, int width, int height, int count)
    {
        if (width is < 2 or > MaxSide || height is < 2 or > MaxSide || count > MaxPoints) return false;
        return mode switch
        {
            CaptureShapeMode.Ellipse => count == 0,
            CaptureShapeMode.Blocks => count >= 2 && count % 2 == 0,
            CaptureShapeMode.Polygon or CaptureShapeMode.Freehand => count >= 3,
            _ => false
        };
    }

    private bool ValidVertices()
    {
        for (int i = 0; i < Points.Length; i++)
        {
            var p = Points[i];
            if (p.X < 0 || p.X > Width || p.Y < 0 || p.Y > Height) return false;
            if (Mode == CaptureShapeMode.Blocks && i % 2 == 1 &&
                (p.X <= Points[i - 1].X || p.Y <= Points[i - 1].Y)) return false;
        }
        return true;
    }

    public string Encode()
    {
        if (Points == null || !ValidHeader(Mode, Width, Height, Points.Length) || !ValidVertices())
            throw Invalid();
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{(int)Mode}:{Width}:{Height}");
        foreach (var point in Points)
            text.Append(CultureInfo.InvariantCulture, $":{point.X}:{point.Y}");
        return text.ToString();
    }

    public static ShapeData Decode(string value) => Parse(value) ?? throw Invalid();
    public static bool IsValid(string value) => Parse(value) != null;

    private static ShapeData? Parse(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxText) return null;
        var fields = value.Split(':', 4 + 2 * MaxPoints);
        if (fields.Length < 3 || fields.Length % 2 == 0) return null;
        bool Read(int index, out int n) =>
            int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out n);
        if (!Read(0, out int id) || !Read(1, out int width) || !Read(2, out int height)) return null;
        var mode = (CaptureShapeMode)id;
        int count = (fields.Length - 3) / 2;
        if (!ValidHeader(mode, width, height, count)) return null;
        var points = new ShapeVertex[count];
        for (int i = 0; i < count; i++)
        {
            if (!Read(3 + 2 * i, out int x) || !Read(4 + 2 * i, out int y)) return null;
            points[i] = new(x, y);
        }
        var shape = new ShapeData(mode, width, height, points);
        return shape.ValidVertices() ? shape : null;
    }
}
