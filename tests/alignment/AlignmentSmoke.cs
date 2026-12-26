using System;

internal static class AlignmentSmoke
{
    const int Height = 194, Width = 330, Top = 20, End = 176;

    static byte[] Frame(int offset, int sidebar, int salt = 0, bool stripes = false)
    {
        var samples = new byte[Height * ScrollAlignment.RowBytes];
        var row = new byte[Width * 4];
        for (int y = 0; y < Height; y++)
        {
            bool fixedBar = y < Top || y >= End;
            int source = fixedBar ? y : y + offset;
            if (stripes && !fixedBar) source %= 6;
            for (int x = 0; x < Width; x++)
            {
                int value = source * 73 + x * 19 + salt;
                if (!fixedBar && x < 32) value += sidebar;
                row[x * 4] = (byte)value;
                row[x * 4 + 1] = (byte)(value / 7);
                row[x * 4 + 2] = (byte)(value * 31);
                row[x * 4 + 3] = 255;
            }
            ScrollAlignment.SampleRow(row, Width, samples, y);
        }
        return samples;
    }

    static void Verify(byte[] previous, byte[] next, int? expected)
    {
        int delta, top, end;
        bool matched = new ScrollAlignment(Height, previous).TryMatch(next, out delta, out top, out end);
        if (matched != expected.HasValue || (matched && delta != expected.Value) ||
            (matched && delta != 0 && (top != Top || end != End)))
            throw new Exception(string.Format("Expected {0}, got matched={1} shift={2} moving={3}..{4}",
                                              expected, matched, delta, top, end));
    }

    public static void Main(string[] args)
    {
        foreach (string directory in args)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(directory, "positions.txt"))) TableAlignment.Run(directory);
            else BrowserAlignment.Run(directory);
        }
        var first = Frame(0, 0);
        Verify(first, first, 0);
        Verify(first, Frame(0, 0, 89937), null);
        Verify(Frame(0, 0, 0, true), Frame(2, 0, 0, true), null);
        for (int distance = 1; distance <= 112; distance++)
        {
            var next = Frame(distance, distance * 17);
            Verify(first, next, distance);
            Verify(next, first, -distance);
        }
        Console.WriteLine("P04 PASS 224 bidirectional shifts with dynamic sidebar and fixed bars, duplicate, obstruction and ambiguity");
    }
}
