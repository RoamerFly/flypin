namespace FlyPin.Core;

// Pixel coordinates describe half-open intervals. Shared edges must map to the
// same integer on both sides of a monitor, crop or snapped control.
public readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public int Right => checked(X + Width);
    public int Bottom => checked(Y + Height);

    public static PixelBox Bounds(ReadOnlySpan<PixelBox> displays)
    {
        if (displays.IsEmpty) throw new ArgumentException("没有可用的显示器。", nameof(displays));
        int x = int.MaxValue, y = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var display in displays)
        {
            if (display.Width <= 0 || display.Height <= 0) throw new ArgumentException("显示器尺寸无效。", nameof(displays));
            x = Math.Min(x, display.X);
            y = Math.Min(y, display.Y);
            right = Math.Max(right, display.Right);
            bottom = Math.Max(bottom, display.Bottom);
        }
        return new(x, y, checked(right - x), checked(bottom - y));
    }

    // A bounding rectangle can include holes between monitors. Check each
    // horizontal band at which coverage can decrease, including overlapping screens.
    public bool CoveredBy(ReadOnlySpan<PixelBox> displays)
    {
        if (Width <= 0 || Height <= 0) return false;
        int right = Right, bottom = Bottom;
        for (int y = Y; y < bottom;)
        {
            int edge = X, next = bottom;
            while (edge < right)
            {
                int start = edge;
                foreach (var d in displays)
                {
                    if (d.Y > y || d.Bottom <= y || d.X > edge || d.Right <= edge) continue;
                    edge = d.Right;
                    next = Math.Min(next, d.Bottom);
                }
                if (edge == start) return false;
            }
            y = next;
        }
        return true;
    }
}

// The source may be a fractional UI rectangle or a virtual desktop with a
// negative origin. The destination is always an image in physical pixels.
public readonly struct PixelTransform
{
    readonly double left, top, width, height;
    readonly int columns, rows;

    public PixelTransform(double x, double y, double width, double height, int columns, int rows)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) ||
            !double.IsFinite(height) || width <= 0 || height <= 0 || columns <= 0 || rows <= 0)
            throw new ArgumentException("选区坐标或图片尺寸无效。");
        (left, top, this.width, this.height, this.columns, this.rows) = (x, y, width, height, columns, rows);
    }

    // An explicit placement must fail outside the frame instead of silently
    // moving the user's selection. Pointer and drag operations may clamp.
    public int X(double value) => checked((int)Math.Round((value - left) * columns / width));
    public int Y(double value) => checked((int)Math.Round((value - top) * rows / height));
    public int ClipX(double value) => checked((int)Math.Round(Math.Clamp((value - left) * columns / width, 0, columns)));
    public int ClipY(double value) => checked((int)Math.Round(Math.Clamp((value - top) * rows / height, 0, rows)));

    public PixelBox Drag(double x1, double y1, double x2, double y2)
    {
        int a = ClipX(x1), b = ClipX(x2), c = ClipY(y1), d = ClipY(y2);
        return new(Math.Min(a, b), Math.Min(c, d), Math.Abs(a - b), Math.Abs(c - d));
    }

    public PixelBox Snap(PixelBox target, PixelBox parent)
    {
        if (target.Width <= 0 || target.Height <= 0 || parent.Width < 2 || parent.Height < 2) return default;
        int x = Math.Max(parent.X, ClipX(target.X)), y = Math.Max(parent.Y, ClipY(target.Y));
        int w = Math.Min(parent.Right, ClipX((double)target.X + target.Width)) - x;
        int h = Math.Min(parent.Bottom, ClipY((double)target.Y + target.Height)) - y;
        return w < 2 || h < 2 ? default : new(x, y, w, h);
    }

    // Sample pixel centres, never edges. Mapping the full frame before slicing
    // keeps a cropped window identical to a crop of its resized full image.
    public static int[] SampleIndices(int source, int output)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(output);
        var result = new int[output];
        for (int i = 0; i < output; i++) result[i] = (int)((2L*i+1)*source/(2L*output));
        return result;
    }
}
