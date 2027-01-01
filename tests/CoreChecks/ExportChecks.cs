using FlyPin.Core;

internal static class ExportChecks
{
    internal static void Run()
    {
        // Padded source rows, no trailing bytes after the last pixel.
        byte[] bgra = [
            0, 0, 0, 0, 32, 64, 128, 128, 99, 99, 99, 99,
            3, 7, 11, 255, 101, 33, 63, 255
        ];
        byte[] bmp = RasterEncoder.Bmp(bgra, 2, 2, 12);
        byte[] bgr = [
            3, 7, 11, 101, 33, 63, 0, 0,
            255, 255, 255, 159, 191, 255, 0, 0
        ];
        if (!bmp.AsSpan().StartsWith("BM"u8) || !bmp.AsSpan(54).SequenceEqual(bgr))
            throw new InvalidDataException("BMP row direction, white background or padding");

        byte[] tiff = RasterEncoder.Tiff(bgra, 2, 2, 12);
        byte[] straight = [
            0, 0, 0, 0, 255, 128, 64, 128,
            11, 7, 3, 255, 63, 33, 101, 255
        ];
        using var file = new MemoryStream(tiff);
        if (RasterEncoder.ReadTiffHeader(file) != (2, 2) || file.Position != 198 ||
            !tiff.AsSpan(198).SequenceEqual(straight))
            throw new InvalidDataException("TIFF layout or straight alpha");
        byte[] rgba = new byte[20];
        rgba.AsSpan().Fill(77);
        RasterEncoder.ReadTiffPixels(file, rgba, 2, 2, 12);
        byte[] premultiplied = [
            0, 0, 0, 0, 128, 64, 32, 128, 77, 77, 77, 77,
            11, 7, 3, 255, 63, 33, 101, 255
        ];
        if (!rgba.AsSpan().SequenceEqual(premultiplied))
            throw new InvalidDataException("TIFF premultiplied RGBA or stride");

        using var truncated = new MemoryStream(tiff, 0, tiff.Length - 1);
        Reject<IOException>(() => RasterEncoder.ReadTiffHeader(truncated));
        tiff[0] = 0;
        file.Position = 0;
        Reject<IOException>(() => RasterEncoder.ReadTiffHeader(file));
        Reject<ArgumentException>(() => RasterEncoder.Bmp(bgra, 2, 2, 7));
        Reject<ArgumentException>(() => RasterEncoder.Tiff(bgra, 2, int.MaxValue, 12));
        var cancelled = new CancellationToken(true);
        Reject<OperationCanceledException>(() => RasterEncoder.Tiff(bgra, 2, 2, 12, cancelled));
        Reject<OperationCanceledException>(() => RasterEncoder.Bmp(bgra, 2, 2, 12, cancelled));
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
