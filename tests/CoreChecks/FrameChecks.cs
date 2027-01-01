using FlyPin.Core;

internal static class FrameChecks
{
    internal static void Run()
    {
        byte[] pixels = [
            1, 2, 3, 255, 4, 5, 6, 128, 0, 0, 0, 0, 77, 77, 77, 77,
            7, 8, 9, 255, 10, 11, 12, 255, 13, 14, 15, 255
        ];
        IFrameSource<byte[]> source = new MemoryFrameSource<byte[]>(new(-2, -1, 3, 2), pixels, 16,
            (w, h, packed) => w == 2 && h == 2 ? packed : throw new InvalidDataException("Crop dimensions"));
        Array.Clear(pixels);
        PixelBox selection = new(-1, -1, 2, 2);
        byte[] expected = [4, 5, 6, 128, 0, 0, 0, 0, 10, 11, 12, 255, 13, 14, 15, 255];
        byte[] Capture(PixelBox region, CancellationToken token = default) =>
            source.CaptureAsync(region, token).GetAwaiter().GetResult() ?? throw new IOException("No frame");
        var frame = Capture(selection);
        if (!frame.AsSpan().SequenceEqual(expected)) throw new InvalidDataException("Frame origin, alpha or stride");
        frame[0] = 254;
        if (!Capture(selection).AsSpan().SequenceEqual(expected)) throw new InvalidDataException("Aliased frame");

        foreach (var bad in new PixelBox[] {
            new(-3, -1, 2, 2), new(0, -1, 2, 2), new(-2, 0, 2, 2), new(-2, -1, 0, 2),
            new(int.MaxValue, -1, 2, 2), new(0, 0, int.MaxValue, int.MaxValue)
        })
        {
            try { Capture(bad); }
            catch (IOException) { continue; }
            throw new InvalidOperationException("Accepted invalid capture region");
        }
        try { Capture(selection, new CancellationToken(true)); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Cancelled capture returned pixels");
    }
}
