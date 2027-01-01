internal static class ScrollChecks
{
    internal static void Run()
    {
        const int height = 180, shift = 41, start = 12, stop = 168, stride = ScrollAlignment.RowBytes;
        var random = new Random(913);
        var a = new byte[height * stride];
        random.NextBytes(a);
        var b = (byte[])a.Clone();
        Array.Copy(a, (start + shift) * stride, b, start * stride, (stop - start - shift) * stride);
        random.NextBytes(b.AsSpan((stop - shift) * stride, shift * stride));
        if (!new ScrollAlignment(height, a).TryMatch(b, out int step, out int top, out int bottom) ||
            step != shift || top != start || bottom != stop ||
            !new ScrollAlignment(height, b).TryMatch(a, out int reverse, out _, out _) || reverse != -shift)
            throw new IOException("Scroll direction or fixed bars changed");
    }
}
