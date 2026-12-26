using System;
using System.IO;

// The GTK driver captures a full-size reference before shrinking the viewport.
// Positions are test oracles only. Derive every seam from the two visible frames.
internal static class TableAlignment
{
    static byte[] Sample(byte[] frame, int width, int height)
    {
        var samples = new byte[height * ScrollAlignment.RowBytes];
        var row = new byte[4 * width];
        if (frame.Length != height * row.Length) throw new InvalidDataException("Wrong frame size");
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(frame, row.Length * y, row, 0, row.Length);
            ScrollAlignment.SampleRow(row, width, samples, y);
        }
        return samples;
    }

    internal static void Run(string path)
    {
        var lines = File.ReadAllLines(Path.Combine(path, "positions.txt"));
        var size = lines[0].Split(' ');
        int width = int.Parse(size[0]), height = int.Parse(size[1]), stride = width * 4;
        var expected = File.ReadAllBytes(Path.Combine(path, "reference.rgba"));
        int middle = (lines.Length - 2) / 2;
        if (middle < 2 || lines.Length != 2 * middle + 2) throw new InvalidDataException("Incomplete scroll");
        foreach (int start in new[] { 0, middle })
        {
            var merged = File.ReadAllBytes(Path.Combine(path, start + ".rgba"));
            var previous = Sample(merged, width, height);
            for (int i = start + 1; i <= start + middle; i++)
            {
                var frame = File.ReadAllBytes(Path.Combine(path, i + ".rgba"));
                var current = Sample(frame, width, height);
                int step = int.Parse(lines[i+1]) - int.Parse(lines[i]);
                if (!new ScrollAlignment(height, previous).TryMatch(current, out int delta, out int top, out int end)
                    || delta != step || delta == 0)
                    throw new IOException($"{path} frame {i}, expected {step}, detected {delta}, body {top}..{end}");
                int inset = ScrollAlignment.SeamInset(top, end, delta);
                top += inset;
                end -= inset;
                var result = new byte[merged.Length + Math.Abs(delta) * stride];
                if (delta > 0)
                {
                    int seam = merged.Length - (height - end) * stride;
                    Buffer.BlockCopy(merged, 0, result, 0, seam);
                    Buffer.BlockCopy(frame, (end - delta) * stride, result, seam, result.Length - seam);
                }
                else
                {
                    int seam = (top - delta) * stride;
                    Buffer.BlockCopy(frame, 0, result, 0, seam);
                    Buffer.BlockCopy(merged, top * stride, result, seam, result.Length - seam);
                }
                merged = result;
                previous = current;
            }
            if (merged.Length != expected.Length) throw new IOException("Changed output dimensions");
            for (int n = 0; n < merged.Length; n++)
                if (merged[n] != expected[n])
                    throw new IOException($"{path} start {start} pixel {n/4%width},{n/stride}, got {merged[n]} expected {expected[n]}");
            Console.WriteLine($"P04 PASS {Path.GetFileName(path)} GTK start={start} {merged.Length / 4} pixels");
        }
    }
}
