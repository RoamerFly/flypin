namespace FlyPin.Core;

public enum JoinAlignment { Start, Center, End }

// All coordinates are native image pixels. Alignment only moves the shorter
// side across the join axis, so no source ever needs scaling or cropping.
public sealed record ImageJoin(int Width, int Height, PixelBox[] Placements)
{
    public const int MaxImages = 128;
    public const int MaxGap = 2048;

    public static ImageJoin Arrange(ReadOnlySpan<(int Width, int Height)> images, bool horizontal,
        JoinAlignment alignment, int gap)
    {
        if (images.Length is < 1 or > MaxImages) throw new ArgumentException($"请选择 1 至 {MaxImages} 张图片。");
        if (gap is < 0 or > MaxGap) throw new ArgumentException($"图片间距应为 0 至 {MaxGap} 像素。");
        if (alignment is < JoinAlignment.Start or > JoinAlignment.End)
            throw new ArgumentOutOfRangeException(nameof(alignment));
        long length = (images.Length - 1) * gap;
        int across = 0;
        foreach (var (w, h) in images)
        {
            if (w <= 0 || h <= 0) throw new ArgumentException("图片尺寸无效。");
            length += horizontal ? w : h;
            across = Math.Max(across, horizontal ? h : w);
        }
        if (length > 32768 || across > 32768 || length * across > FrameLimits.MaxPixels)
            throw new IOException("拼图超出 3200 万像素或单边 32768 像素，请减少图片、缩小间距或切换方向。");

        var placements = new PixelBox[images.Length];
        int offset = 0;
        for (int i = 0; i < images.Length; i++)
        {
            var (w, h) = images[i];
            int spare = across - (horizontal ? h : w);
            int shift = alignment switch { JoinAlignment.Start => 0, JoinAlignment.Center => spare / 2, _ => spare };
            placements[i] = horizontal ? new(offset, shift, w, h) : new(shift, offset, w, h);
            offset += (horizontal ? w : h) + gap;
        }
        return horizontal ? new((int)length, across, placements) : new(across, (int)length, placements);
    }
}
