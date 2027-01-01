using FlyPin.Core;

internal static class DifferenceChecks
{
    internal static void Run()
    {
        const int width = 43, height = 21;
        var before = new byte[width * height * 4];
        var after = new byte[before.Length];
        foreach (int y in new[] { 0, 20 })
            foreach (int x in new[] { 0, 20, 40 })
                for (int channel = 0; channel < 3; channel++)
                    after[(y * width + x + channel) * 4 + channel] = 20;
        // Two hits plus a sub-threshold pixel with a large alpha change are still noise.
        after[42 * 4 + 2] = 19;
        after[42 * 4 + 3] = 255;
        var diff = new PixelDifference(width, height, before, after, [new PixelBox(20, 20, 1, 5)]);
        PixelBox[] expected = [new(0, 0, 40, 20), new(0, 20, 20, 1), new(40, 20, 3, 1)];
        if (!diff.Regions([]).SequenceEqual(expected))
            throw new InvalidOperationException("Difference thresholds, grouping or clipped edge mismatch");
        if (!diff.Regions([new(-1, -1, 2, 22)]).SequenceEqual([new PixelBox(20, 0, 20, 20), expected[2]])
            || !diff.Regions([]).SequenceEqual(expected))
            throw new InvalidOperationException("Temporary mask clipping or undo mismatch");
        try
        {
            diff.Regions([], new CancellationToken(true));
            throw new InvalidOperationException("Ignored cancellation during comparison");
        }
        catch (OperationCanceledException) { }
    }
}
