using System;
using System.IO;

internal static class BrowserAlignment
{
    const int Width = 330, Height = 194, Stride = Width * 4;

    static byte[] Sample(byte[] frame)
    {
        if (frame.Length != Height * Stride) throw new InvalidDataException("Frame size");
        var result = new byte[Height * ScrollAlignment.RowBytes];
        var row = new byte[Stride];
        for (int y = 0; y < Height; y++)
        {
            Buffer.BlockCopy(frame, Stride * y, row, 0, Stride);
            ScrollAlignment.SampleRow(row, Width, result, y);
        }
        return result;
    }

    internal static void Run(string folder)
    {
        var first = File.ReadAllBytes(Path.Combine(folder, "0.rgba"));
        var expected = File.ReadAllBytes(Path.Combine(folder, "reference.rgba"));
        var actual = new byte[expected.Length];
        first.CopyTo(actual, 0);
        int length = first.Length, previous = 0;
        var prior = Sample(first);
        foreach (int position in new[] {93, 186, 279, 372, 464})
        {
            var frame = File.ReadAllBytes(Path.Combine(folder, position + ".rgba"));
            var next = Sample(frame);
            int delta, top, end;
            if (!new ScrollAlignment(Height, prior).TryMatch(next, out delta, out top, out end)
                || delta != position - previous || top != 20 || end != 176)
                throw new Exception(string.Format("At {0}: delta {1}, body {2}..{3}", position, delta, top, end));
            int footer = Height - end;
            Buffer.BlockCopy(frame, (end - delta) * Stride, actual, length - footer * Stride,
                             (delta + footer) * Stride);
            length += delta * Stride;
            prior = next;
            previous = position;
        }
        if (length != expected.Length) throw new Exception("Wrong output length");
        for (int i = 0; i < length; i++)
            if (actual[i] != expected[i]) throw new Exception("Pixel mismatch at row " + (i / Stride));
        Console.WriteLine("P04 PASS browser stitching, 217140 pixels with single sticky header and footer");
    }
}
