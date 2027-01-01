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
        // A four-pixel row can make the 60-sample scan tie 64 with 65.
        const int h = 240;
        var rows = new byte[(h + 64) * ScrollAlignment.RowBytes];
        var rng = new Random(90604);
        for (int y=0; y<h+64; y+=4)
        {
            var line = new byte[ScrollAlignment.RowBytes];
            rng.NextBytes(line);
            for (int i=0; i<4; i++) line.CopyTo(rows,(y+i)*line.Length);
        }
        var a = rows[..(h * ScrollAlignment.RowBytes)];
        var b = rows[(64 * ScrollAlignment.RowBytes)..];
        if (!new ScrollAlignment(h,a).TryMatch(b,out int down,out _,out _) || down!=64 ||
            !new ScrollAlignment(h,b).TryMatch(a,out int up,out _,out _) || up!=-64)
            throw new Exception("Four-pixel rows did not match both ways");
        Console.WriteLine("PASS 240 rows, four-pixel blocks, shifts +64 and -64");
        // 160px viewport, 20px shift. In a sampled tie, one-code-value
        // channel differences prevent exact row hashes from breaking the tie.
        const int stride=ScrollAlignment.RowBytes;
        var original=rows[..(160*stride)];
        var shifted=rows[(20*stride)..(180*stride)];
        for (int i=0;i<shifted.Length;i+=2) shifted[i]^=1;
        var before=new ScrollAlignment(160,original);
        var after=new ScrollAlignment(160,shifted);
        if (!before.TryMatch(shifted,out int forward,out _,out _) || forward!=20 ||
            !after.TryMatch(original,out int reverse,out _,out _) || reverse!=-20)
            throw new Exception("Missed near-identical four-pixel rows at 20px");
        var pattern=(byte[])original.Clone();
        for(int i=12*stride;i<pattern.Length;i++) pattern[i]=pattern[i%(12*stride)];
        var ambiguous=(byte[])pattern.Clone();
        for(int i=0;i<ambiguous.Length;i++) ambiguous[i]=(byte)(pattern[(i+4*stride)%(12*stride)]^(i%2));
        if (new ScrollAlignment(160,pattern).TryMatch(ambiguous,out _,out _,out _))
            throw new Exception("Ambiguous near-identical repeated pattern");
        Console.WriteLine("PASS 160 rows, noisy 4px blocks, shifts +20 and -20, noisy periodic ambiguity rejected");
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
