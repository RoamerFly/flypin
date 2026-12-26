using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed record ChatImage(bool Vertical, IReadOnlyList<string> Tiles)
{
    internal int EncodedLength => Tiles.Sum(tile => tile.Length);
    private const int Edge = 2048, Overlap = 96, MaxTiles = 8, MaxEncodedSize = 14_000_000;

    internal static ChatImage Encode(SKBitmap image)
    {
        var vertical = image.Height > image.Width;
        var length = Math.Max(image.Width, image.Height);
        var breadth = Math.Min(image.Width, image.Height);
        if (breadth == 0) throw new InvalidDataException("图片为空。");
        bool split = length > Edge && length >= 2.5 * breadth;
        int spanLimit = split ? Edge + (MaxTiles - 1) * (Edge - Overlap) : Edge;
        double scale = Math.Min(1, Math.Min((double)spanLimit / length, (double)Edge / breadth));
        for (int attempt = 0; attempt < 6; attempt++, scale *= .7)
        {
            int span = Math.Max(1, (int)(length * scale));
            int across = Math.Max(1, (int)(breadth * scale));
            int total = 0;
            var tiles = new List<string>();
            for (int start = 0; start < span; start += Edge - Overlap)
            {
                int end = Math.Min(start + Edge, span);
                int from = (int)Math.Round((double)start * length / span);
                int to = (int)Math.Round((double)end * length / span);
                var bounds = vertical ? new SKRectI(0,from,breadth,to) : new SKRectI(from,0,to,breadth);
                using var part = new SKBitmap();
                if (!image.ExtractSubset(part,bounds)) throw new IOException("无法读取长图。");
                int width = vertical ? across : end-start;
                int height = vertical ? end-start : across;
                using var png = EncodePng(part,width,height);
                total += checked(22 + (int)((png.Size + 2) / 3 * 4));
                if (total > MaxEncodedSize) break;
                tiles.Add("data:image/png;base64," + Convert.ToBase64String(png.AsSpan()));
                if (end == span) return new ChatImage(vertical,tiles);
            }
        }
        throw new IOException("长图过大，请缩小选区。");
    }

    internal static SKData EncodePng(SKBitmap image, int width, int height)
    {
        using var resized = image.Width == width && image.Height == height ? null :
            image.Resize(new SKImageInfo(width,height), new SKSamplingOptions(SKFilterMode.Linear))
            ?? throw new IOException("无法缩放图片。");
        return (resized ?? image).Encode(SKEncodedImageFormat.Png,100) ?? throw new IOException("无法编码图片。");
    }
}
