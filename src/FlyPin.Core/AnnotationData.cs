using System.Globalization;
using System.Text.Json.Serialization;

namespace FlyPin.Core;

// IDs are persisted numerically in .ink files and editable pin.json documents.
public enum PinTool
{
    Box = 0, Ellipse = 1, Arrow = 2, Pen = 3, Highlight = 4, Cover = 5,
    Select = 6, Erase = 7, Mosaic = 8, Spotlight = 9, Magnify = 10,
    Text = 11, Number = 12, Watermark = 13, Polyline = 14, Curve = 15,
    HighlightBox = 16, Ignore = 17
}

public readonly record struct MarkPoint(float X, float Y);

public sealed record PinLabel(string Text, int Size, int Orientation, int Style, int Shape, int Opacity)
{
    // Keep the integer value for readers of older editable documents. A new
    // optional field retains subpixel text sizes without changing badge sizes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? PreciseSize { get; init; }
    [JsonIgnore] public float EffectiveSize => PreciseSize ?? Size;
    public PinLabel WithSize(float pixels)
    {
        int rounded = checked((int)MathF.Round(pixels));
        return this with { Size = rounded, PreciseSize = rounded == pixels ? null : pixels };
    }

    public bool Valid(PinTool tool) => Size >= 8 && Size <= (tool == PinTool.Number ? 96 : 128) &&
        (PreciseSize == null || tool != PinTool.Number && PreciseSize is >= 8 and <= 128 &&
            MathF.Round(PreciseSize.Value) == Size) &&
        Orientation is >= 0 and <= 7 && Style is >= 0 and <= 2 && Shape is >= 0 and <= 2 &&
        Opacity is >= 5 and <= 100 && Text is { Length: > 0 and <= 2048 } && !string.IsNullOrWhiteSpace(Text);

    public static string Sequence(int n, int style)
    {
        if (style == 0) return n.ToString(CultureInfo.InvariantCulture);
        string s = "";
        while (n > 0)
        {
            n--;
            s = (char)((style == 1 ? 'A' : 'a') + n % 26) + s;
            n /= 26;
        }
        return s;
    }

    // The editor supplies measured glyph bounds. Rotation is in quarter-turns,
    // bit 2 mirrors the horizontal axis before rotation.
    public MarkPoint[] Corners(MarkPoint anchor, float width, float height, bool centered)
    {
        MarkPoint Corner(float x, float y)
        {
            if (centered) { x -= width / 2; y -= height / 2; }
            if ((Orientation & 4) != 0) x = -x;
            (x, y) = (Orientation & 3) switch { 1 => (y, -x), 2 => (-x, -y), 3 => (-y, x), _ => (x, y) };
            return new(anchor.X + x, anchor.Y + y);
        }
        return [Corner(0, 0), Corner(width, height)];
    }
}

// Coordinates stay in original image pixels. Color is straight 0xAARRGGBB.
public record AnnotationData(PinTool Tool, uint Color, int Width, MarkPoint[] Points)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ArrowStyle { get; init; }
    public int Factor { get; init; } = 2;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PinLabel? Label { get; init; }

    [JsonIgnore] public bool Samples => Tool is PinTool.Mosaic or PinTool.Magnify;
    [JsonIgnore] public bool HasNodes => Tool is PinTool.Polyline or PinTool.Curve;
    [JsonIgnore] public int StrokeWidth => Tool == PinTool.Highlight ? Width * 4 : Width;

    // Covers are always opaque. Text uses the stored alpha, with a separate
    // multiplier for watermarks. Derived paint properties never enter the file.
    [JsonIgnore] public uint StrokeArgb => (Color & 0x00ffffffu) | (Tool switch
    {
        PinTool.Highlight => 96u << 24,
        PinTool.HighlightBox => 94u << 24,
        _ => 0xff000000u
    });
    [JsonIgnore] public double LabelOpacity => Tool == PinTool.Watermark && Label != null ? Label.Opacity / 100d : 1;
    [JsonIgnore] public bool BlackContrast =>
        ((Color >> 16) & 255) * 299 + ((Color >> 8) & 255) * 587 + (Color & 255) * 114 > 152000;

    public bool IsValid(int width, int height)
    {
        if (Tool is PinTool.Text or PinTool.Number or PinTool.Watermark)
        {
            if (Label?.Valid(Tool) != true) return false;
        }
        else if (Label != null || Tool is not (>= PinTool.Box and <= PinTool.Cover or PinTool.Mosaic
            or PinTool.Spotlight or PinTool.Magnify or PinTool.Polyline or PinTool.Curve
            or PinTool.HighlightBox or PinTool.Ignore)) return false;
        return ArrowStyle is >= 0 and <= 2 && Factor is >= 2 and <= 5 && Width is >= 1 and <= 128 &&
            Points is { Length: >= 2 and <= 65536 } &&
            Points.All(p => p.X >= 0 && p.X <= width && p.Y >= 0 && p.Y <= height);
    }

    public static bool ValidLayers(AnnotationData[]? marks, int width, int height)
    {
        if (marks is not { Length: <= 4096 }) return false;
        int total = 0;
        foreach (var mark in marks)
        {
            if (mark == null || !mark.IsValid(width, height)) return false;
            total += mark.Points.Length;
            if (total > 262144) return false;
        }
        return true;
    }

    // Preserve point arrays held by undo records, including identity for a no-op.
    public MarkPoint[] MovedPoints(float x, float y, int width, int height, int node = -1)
    {
        if (node >= 0 && HasNodes)
        {
            var p = Points[node];
            var moved = new MarkPoint(Math.Clamp(p.X + x, 0, width), Math.Clamp(p.Y + y, 0, height));
            if (p == moved) return Points;
            var points = Points.ToArray();
            points[node] = moved;
            return points;
        }
        float dx = Math.Clamp(x, -Points.Min(p => p.X), width - Points.Max(p => p.X));
        float dy = Math.Clamp(y, -Points.Min(p => p.Y), height - Points.Max(p => p.Y));
        if (dx == 0 && dy == 0) return Points;
        return Points.Select(p => new MarkPoint(p.X + dx, p.Y + dy)).ToArray();
    }
}
