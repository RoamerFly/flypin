using System.Buffers.Binary;

namespace FlyPin.Core;

/// <summary>Portable codecs for FlyPin's 24-bit BMP and single-strip RGBA TIFF.</summary>
public static class RasterEncoder
{
    // The last row may end immediately after its pixels, e.g. a bitmap subset.
    private static int RowLength(int w, int h, int rowBytes, int available)
    {
        if (w <= 0 || w > int.MaxValue / 4) throw new ArgumentOutOfRangeException(nameof(w));
        if (h <= 0) throw new ArgumentOutOfRangeException(nameof(h));
        int length = w * 4;
        if (rowBytes < length) throw new ArgumentOutOfRangeException(nameof(rowBytes));
        if ((long)(h - 1) * rowBytes + length > available)
            throw new ArgumentException("图片像素数据不完整。");
        return length;
    }

    private static byte[] Allocate(int headerSize, int stride, int rows)
    {
        long size = headerSize + (long)stride * rows;
        if (size > Array.MaxLength) throw new IOException("图片超出可导出的大小。");
        return new byte[(int)size];
    }

    /// <summary>Flatten premultiplied BGRA on white and write bottom-up BGR rows.</summary>
    public static byte[] Bmp(ReadOnlySpan<byte> bgra, int w, int h, int rowBytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int length = RowLength(w, h, rowBytes, bgra.Length);
        int stride = (w * 3 + 3) & ~3;
        var output = Allocate(54, stride, h);
        using var writer = new BinaryWriter(new MemoryStream(output));
        writer.Write("BM"u8);
        writer.Write(output.Length);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(w);
        writer.Write(h);
        writer.Write((ushort)1);
        writer.Write((ushort)24);
        writer.Write(0);
        writer.Write(stride * h);
        writer.Write(3780);
        writer.Write(3780);
        writer.Write(0L);
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            int at = 54 + (h - 1 - y) * stride;
            var row = bgra.Slice(y * rowBytes, length);
            for (int i = 0; i < row.Length; i += 4)
            {
                int white = 255 - row[i + 3];
                output[at++] = (byte)(row[i] + white);
                output[at++] = (byte)(row[i + 1] + white);
                output[at++] = (byte)(row[i + 2] + white);
            }
        }
        return output;
    }

    private const ushort count = 14;
    private const int bits = 8 + 2 + count * 12 + 4;
    private const int resolution = bits + 8;
    private const int offset = resolution + 8;

    private static void TiffHeader(byte[] output, int w, int h)
    {
        using var writer = new BinaryWriter(new MemoryStream(output));
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8);
        writer.Write(count);
        void Field(ushort tag, ushort type, int value, int length = 1)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(length);
            writer.Write(value);
        }
        Field(256, 4, w);
        Field(257, 4, h);
        Field(258, 3, bits, 4);
        Field(259, 3, 1); // no compression
        Field(262, 3, 2); // RGB
        Field(273, 4, offset);
        Field(277, 3, 4);
        Field(278, 4, h);
        Field(279, 4, w * h * 4);
        Field(282, 5, resolution);
        Field(283, 5, resolution);
        Field(284, 3, 1);
        Field(296, 3, 2);
        Field(338, 3, 2); // unassociated alpha
        writer.Write(0);
        for (int i = 0; i < 4; i++) writer.Write((ushort)8);
        writer.Write(96);
        writer.Write(1);
    }

    /// <summary>Convert premultiplied BGRA to RGBA with unassociated alpha.</summary>
    public static byte[] Tiff(ReadOnlySpan<byte> bgra, int w, int h, int rowBytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int length = RowLength(w, h, rowBytes, bgra.Length);
        var output = Allocate(offset, length, h);
        TiffHeader(output, w, h);
        int to = offset;
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = bgra.Slice(y * rowBytes, length);
            for (int i = 0; i < row.Length; i += 4)
            {
                byte a = row[i + 3];
                output[to++] = Straight(row[i + 2], a);
                output[to++] = Straight(row[i + 1], a);
                output[to++] = Straight(row[i], a);
                output[to++] = a;
            }
        }
        return output;
    }

    // Accept only the exact single-strip layout written above. Validate every
    // tag and the entire payload length before callers allocate an image.
    public static (int Width, int Height) ReadTiffHeader(Stream file)
    {
        const string unsupported = "目前仅支持重新打开 FlyPin 导出的未压缩 RGBA TIFF 图片。";
        if (file.Length - file.Position < offset) throw new IOException(unsupported);
        var header = new byte[offset];
        file.ReadExactly(header);
        int w = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(18));
        int h = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(30));
        if (w <= 0 || h <= 0 || (long)w * h > (Array.MaxLength - offset) / 4 ||
            file.Length - file.Position != (long)w * h * 4)
            throw new IOException(unsupported);
        var expected = new byte[offset];
        TiffHeader(expected, w, h);
        if (!header.AsSpan().SequenceEqual(expected)) throw new IOException(unsupported);
        return (w, h);
    }

    /// <summary>Read the validated strip into premultiplied RGBA, leaving row padding untouched.</summary>
    public static void ReadTiffPixels(Stream file, Span<byte> rgba, int w, int h, int rowBytes,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int length = RowLength(w, h, rowBytes, rgba.Length);
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = rgba.Slice(y * rowBytes, length);
            file.ReadExactly(row);
            for (int i = 0; i < length; i += 4)
            {
                int alpha = row[i + 3];
                if (alpha == 255) continue;
                for (int j = i; j < i + 3; j++) row[j] = (byte)((row[j] * alpha + 127) / 255);
            }
        }
    }

    private static byte Straight(byte value, byte alpha) => alpha switch
    {
        0 => 0,
        255 => value,
        _ => (byte)Math.Min(255, (value * 255 + alpha / 2) / alpha)
    };
}
