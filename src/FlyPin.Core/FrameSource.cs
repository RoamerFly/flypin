namespace FlyPin.Core;

/// <summary>
/// Capture a desktop region in physical pixels. A system picker can return its
/// own selection or null on refusal. The caller owns each returned frame.
/// </summary>
public interface IFrameSource<TFrame> where TFrame : class
{
    Task<TFrame?> CaptureAsync(PixelBox region, CancellationToken token);
}

public static class FrameLimits
{
    public const int MaxPixels = 32_000_000;

    public static void CheckRegion(PixelBox region)
    {
        if (region.Width <= 0 || region.Height <= 0 || (long)region.Width * region.Height > MaxPixels)
            throw new IOException("截取范围超出 3200 万像素。");
        if ((long)region.X + region.Width > int.MaxValue || (long)region.Y + region.Height > int.MaxValue)
            throw new IOException("截取范围坐标无效。");
    }
}

/// <summary>
/// Immutable premultiplied BGRA desktop for headless work. The factory receives
/// width, height and an independent tightly packed crop in top-down order.
/// </summary>
public sealed class MemoryFrameSource<TFrame> : IFrameSource<TFrame> where TFrame : class
{
    private readonly PixelBox bounds;
    private readonly byte[] pixels;
    private readonly Func<int, int, byte[], TFrame> create;

    public MemoryFrameSource(PixelBox bounds, ReadOnlySpan<byte> bgra, int stride,
        Func<int, int, byte[], TFrame> create)
    {
        FrameLimits.CheckRegion(bounds);
        ArgumentNullException.ThrowIfNull(create);
        int rowBytes = bounds.Width * 4;
        if (stride < rowBytes || (long)(bounds.Height - 1) * stride + rowBytes > bgra.Length)
            throw new ArgumentException("取帧源的行宽或像素数据无效。", nameof(bgra));
        this.bounds = bounds;
        this.create = create;
        pixels = new byte[rowBytes * bounds.Height];
        for (int y = 0; y < bounds.Height; y++)
            bgra.Slice(y * stride, rowBytes).CopyTo(pixels.AsSpan(y * rowBytes));
    }

    public Task<TFrame?> CaptureAsync(PixelBox region, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        FrameLimits.CheckRegion(region);
        if (region.X < bounds.X || region.Y < bounds.Y || region.Right > bounds.Right || region.Bottom > bounds.Bottom)
            throw new IOException("屏幕范围已变化，请重新截图。");
        int start = ((region.Y - bounds.Y) * bounds.Width + (region.X - bounds.X)) * 4;
        int rowBytes = region.Width * 4;
        var output = new byte[rowBytes * region.Height];
        for (int y = 0; y < region.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            pixels.AsSpan(start + y * bounds.Width * 4, rowBytes).CopyTo(output.AsSpan(y * rowBytes));
        }
        token.ThrowIfCancellationRequested();
        return Task.FromResult<TFrame?>(create(region.Width, region.Height, output));
    }
}
