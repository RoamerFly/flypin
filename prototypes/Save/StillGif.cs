using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static class StillGif
{
    // Use an exact palette for small screenshots. Larger images are split
    // along the widest channel of a bounded, frequency-weighted histogram.
    private sealed class Bin(int key)
    {
        internal readonly int Key = key;
        internal int Count;
        internal long R, G, B;
        internal int Channel(int shift) => (Key >> shift) & 31;
    }

    private static int Key(uint pixel) =>
        (int)(((pixel >> 9) & 0x7c00) | ((pixel >> 6) & 0x3e0) | ((pixel >> 3) & 31));

    private static byte[] Palette(ReadOnlySpan<uint> pixels, byte[] indices, CancellationToken token)
    {
        var palette = new byte[768];
        var colors = new Dictionary<uint, byte>();
        int start = pixels.Contains(0u) ? 1 : 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            uint value = pixels[i];
            if (value == 0) continue;
            if (!colors.TryGetValue(value, out byte index))
            {
                if (colors.Count + start == 256)
                {
                    Quantize(pixels, indices, palette, start, token);
                    return palette;
                }
                index = (byte)(start + colors.Count);
                colors.Add(value, index);
                palette[index * 3] = (byte)(value >> 16);
                palette[index * 3 + 1] = (byte)(value >> 8);
                palette[index * 3 + 2] = (byte)value;
            }
            indices[i] = index;
        }
        return palette;
    }

    private static void Quantize(ReadOnlySpan<uint> pixels, byte[] indices, byte[] palette, int start, CancellationToken token)
    {
        var bins = new Bin?[32768];
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            uint pixel = pixels[i];
            if (pixel == 0) continue;
            var key = Key(pixel);
            var bin = bins[key] ??= new Bin(key);
            bin.Count++;
            bin.R += (byte)(pixel >> 16);
            bin.G += (byte)(pixel >> 8);
            bin.B += (byte)pixel;
        }
        var queue = new PriorityQueue<(Bin[] Values, int Shift), long>();
        void Add(Bin[] values)
        {
            int axis = 0, range = 0;
            for (int shift = 0; shift <= 10; shift += 5)
            {
                int span = values.Max(b => b.Channel(shift)) - values.Min(b => b.Channel(shift));
                if (span > range) (axis, range) = (shift, span);
            }
            queue.Enqueue((values, axis), -(long)range * range * values.Sum(b => b.Count));
        }
        Add(bins.OfType<Bin>().ToArray());
        while (queue.Count < 256 - start && queue.Peek().Values.Length > 1)
        {
            token.ThrowIfCancellationRequested();
            var (values, shift) = queue.Dequeue();
            Array.Sort(values, (a,b) => a.Channel(shift).CompareTo(b.Channel(shift)));
            int half = values.Sum(b => b.Count) / 2, split = 0;
            do { half -= values[split++].Count; } while (half > 0 && split < values.Length - 1);
            Add(values[..split]);
            Add(values[split..]);
        }
        var map = new byte[bins.Length];
        for (int index = start; queue.Count != 0; index++)
        {
            var values = queue.Dequeue().Values;
            int count = values.Sum(b => b.Count);
            palette[index * 3] = (byte)((values.Sum(b => b.R) + count / 2) / count);
            palette[index * 3 + 1] = (byte)((values.Sum(b => b.G) + count / 2) / count);
            palette[index * 3 + 2] = (byte)((values.Sum(b => b.B) + count / 2) / count);
            foreach (var value in values) map[value.Key] = (byte)index;
        }
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            indices[i] = pixels[i] == 0 ? (byte)0 : map[Key(pixels[i])];
        }
    }

    internal static byte[] Encode(SKBitmap bitmap, CancellationToken token = default)
    {
        // The editor allocates tightly packed premultiplied BGRA. Treat alpha
        // below 50% as transparent and composite other translucent pixels on white.
        var pixels = MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
        for (int i = 0; i < pixels.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            uint alpha = pixels[i] >> 24;
            if (alpha != 255) pixels[i] = alpha < 128 ? 0 : pixels[i] + (255 - alpha) * 0x01010101u;
        }
        var indices = new byte[pixels.Length];
        var palette = Palette(pixels, indices, token);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("GIF89a"u8);
        writer.Write((ushort)bitmap.Width);
        writer.Write((ushort)bitmap.Height);
        writer.Write((byte)0xf7);
        writer.Write((ushort)0);
        writer.Write(palette);
        if (pixels.Contains(0u)) writer.Write(new byte[] { 0x21, 0xf9, 4, 1, 0, 0, 0, 0 });
        writer.Write((byte)0x2c);
        writer.Write(0);
        writer.Write((ushort)bitmap.Width);
        writer.Write((ushort)bitmap.Height);
        writer.Write((byte)0);
        Compress(indices, writer, token);
        writer.Write((byte)0x3b);
        return output.ToArray();
    }

    private static void Compress(byte[] indices, BinaryWriter writer, CancellationToken token)
    {
        const int clear = 256, end = 257;
        writer.Write((byte)8);
        var block = new byte[255];
        int used = 0, pending = 0, bits = 0, width = 9, next = 258;
        void Flush()
        {
            writer.Write((byte)used);
            writer.Write(block, 0, used);
            used = 0;
        }
        void Emit(int code)
        {
            pending |= code << bits;
            bits += width;
            while (bits >= 8)
            {
                block[used++] = (byte)pending;
                if (used == block.Length) Flush();
                pending >>= 8;
                bits -= 8;
            }
            // The decoder adds one dictionary entry after consuming this code.
            if (next == 1 << width && width < 12) width++;
        }
        Emit(clear);
        var codes = new Dictionary<int, int>(4096);
        int prefix = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int key = (prefix << 8) | indices[i];
            if (codes.TryGetValue(key, out int longer)) { prefix = longer; continue; }
            Emit(prefix);
            if (next < 4096) codes.Add(key, next++);
            else
            {
                Emit(clear);
                codes.Clear();
                width = 9;
                next = 258;
            }
            prefix = indices[i];
        }
        Emit(prefix);
        Emit(end);
        if (bits > 0) block[used++] = (byte)pending;
        if (used > 0) Flush();
        writer.Write((byte)0);
    }
}
