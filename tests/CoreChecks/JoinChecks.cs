using FlyPin.Core;

internal static class JoinChecks
{
    internal static void Run()
    {
        var sizes = new[] { (7, 4), (4, 6), (3, 5) };
        var stack = ImageJoin.Arrange(sizes, false, JoinAlignment.Center, 2);
        if (stack.Width != 7 || stack.Height != 19 ||
            !stack.Placements.SequenceEqual([new PixelBox(0, 0, 7, 4), new(1, 6, 4, 6), new(2, 14, 3, 5)]))
            throw new InvalidOperationException("Vertical image placement changed");
        var row = ImageJoin.Arrange(sizes, true, JoinAlignment.End, 1);
        if (row.Width != 16 || row.Height != 6 ||
            !row.Placements.SequenceEqual([new PixelBox(0, 2, 7, 4), new(8, 0, 4, 6), new(13, 1, 3, 5)]))
            throw new InvalidOperationException("Horizontal image placement changed");
        ImageJoin.Arrange([(4000, 8000)], false, JoinAlignment.Start, 0);
        static void Reject((int, int)[] images, int gap = 0)
        {
            try { ImageJoin.Arrange(images, true, JoinAlignment.Start, gap); }
            catch (Exception e) when (e is ArgumentException or IOException) { return; }
            throw new InvalidOperationException("Invalid image layout accepted");
        }
        Reject([]);
        Reject([(10, 10)], -1);
        Reject([(32768, 1), (1, 1)]);
        Reject([(4000, 8000), (1, 1)]);
        Reject([(int.MaxValue, int.MaxValue), (2, 2)]);
    }
}
