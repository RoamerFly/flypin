namespace FlyPin.Core;

/// <summary>Reusable change map for two packed, straight-alpha RGBA or BGRA frames.</summary>
public sealed class PixelDifference
{
    // Keep Review.Compare's thresholds and horizontal-only grouping.
    private const int Tile = 20, ChannelThreshold = 20, MinimumHits = 3;
    private readonly int width, height;
    private readonly byte[] changed;

    public PixelDifference(int width, int height, ReadOnlySpan<byte> before, ReadOnlySpan<byte> after,
        IEnumerable<PixelBox> exclusions, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(exclusions);
        int length = checked(width * height * 4);
        if (before.Length != length || after.Length != length)
            throw new ArgumentException("需要两张尺寸相同且每像素占四个字节的图像。");
        cancel.ThrowIfCancellationRequested();
        (this.width, this.height) = (width, height);
        changed = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            int row = y * width;
            for (int x = 0, i = row * 4; x < width; x++, i += 4)
                if (Math.Abs(before[i] - after[i]) >= ChannelThreshold ||
                    Math.Abs(before[i + 1] - after[i + 1]) >= ChannelThreshold ||
                    Math.Abs(before[i + 2] - after[i + 2]) >= ChannelThreshold)
                    changed[row + x] = 1;
        }
        foreach (var box in exclusions) Exclude(changed, box, cancel);
    }

    private void Exclude(byte[] pixels, PixelBox box, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        int left = Math.Max(0, box.X), top = Math.Max(0, box.Y);
        long right = Math.Min(width, (long)box.X + box.Width);
        long bottom = Math.Min(height, (long)box.Y + box.Height);
        if (right <= left || bottom <= top) return;
        for (int y = top; y < bottom; y++)
        {
            cancel.ThrowIfCancellationRequested();
            Array.Clear(pixels, y * width + left, (int)right - left);
        }
    }

    /// <summary>Apply temporary exclusions without modifying the stored map, allowing undo.</summary>
    public PixelBox[] Regions(ReadOnlySpan<PixelBox> masks, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var pixels = masks.IsEmpty ? changed : (byte[])changed.Clone();
        foreach (var mask in masks) Exclude(pixels, mask, cancel);
        var result = new List<PixelBox>();
        for (int y = 0; y < height; y += Tile)
        {
            cancel.ThrowIfCancellationRequested();
            int end = Math.Min(y + Tile, height);
            int start = -1;
            for (int x = 0; x < width; x += Tile)
            {
                int count = 0, right = Math.Min(x + Tile, width);
                for (int j = y; j < end && count < MinimumHits; j++)
                    for (int i = j * width + x, stop = j * width + right; i < stop; i++)
                        count += pixels[i];
                if (count >= MinimumHits)
                {
                    if (start < 0) start = x;
                }
                else if (start >= 0)
                {
                    result.Add(new(start, y, x - start, end - y));
                    start = -1;
                }
            }
            if (start >= 0) result.Add(new(start, y, width - start, end - y));
        }
        return result.ToArray();
    }
}
