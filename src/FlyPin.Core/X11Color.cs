using System.Buffers.Binary;
using System.Numerics;

namespace FlyPin.Core;

/// <summary>Converts packed XImage TrueColor rows to opaque BGRA.</summary>
public readonly struct X11Color
{
    private readonly int bytesPerPixel;
    private readonly bool littleEndian;
    private readonly Channel red, green, blue;

    private readonly struct Channel
    {
        private readonly int shift;
        private readonly uint maximum;

        public Channel(nuint mask)
        {
            shift = BitOperations.TrailingZeroCount((uint)mask);
            maximum = (uint)mask >> shift;
        }

        public byte Read(uint pixel)
        {
            uint value = (pixel >> shift) & maximum;
            return maximum == 255 ? (byte)value : (byte)((value * 255 + maximum / 2) / maximum);
        }
    }

    public static bool Supports(int depth, nuint red, nuint green, nuint blue)
    {
        if (depth is not (15 or 16 or 24 or 30 or 32) || ((ulong)(red | green | blue) >> depth) != 0 ||
            (red & green) != 0 || (red & blue) != 0 || (green & blue) != 0) return false;
        // After removing trailing zeros, a contiguous channel is exactly 2^width - 1.
        static uint Range(nuint mask) => (uint)mask >> BitOperations.TrailingZeroCount((uint)mask);
        return (depth, Range(red), Range(green), Range(blue)) switch
        {
            (15, 31, 31, 31) or (16, 31, 63, 31) => true,
            (24 or 32, 255, 255, 255) or (30 or 32, 1023, 1023, 1023) => true,
            _ => false
        };
    }

    public X11Color(int depth, int bits, int byteOrder, nuint red, nuint green, nuint blue)
    {
        if (bits is not (16 or 24 or 32) || bits < depth || byteOrder is not (0 or 1) ||
            !Supports(depth, red, green, blue))
            throw new ArgumentException("此 X11 像素格式暂不支持。");
        bytesPerPixel = bits / 8;
        littleEndian = byteOrder == 0;
        this.red = new Channel(red);
        this.green = new Channel(green);
        this.blue = new Channel(blue);
    }

    public void ConvertRow(ReadOnlySpan<byte> packed, Span<byte> bgra)
    {
        if (bytesPerPixel == 0) throw new InvalidOperationException("尚未设置 X11 像素格式。");
        int count = bgra.Length / 4;
        if (bgra.Length % 4 != 0 || packed.Length < count * bytesPerPixel)
            throw new ArgumentException("X11 像素行长度不正确。");

        // Count only the requested pixels, ignoring stride padding. Reading from
        // the end also permits in-place expansion at the same starting address.
        for (int x = count - 1; x >= 0; x--)
        {
            var source = packed[(x * bytesPerPixel)..];
            uint pixel = bytesPerPixel switch
            {
                2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(source)
                                  : BinaryPrimitives.ReadUInt16BigEndian(source),
                3 => littleEndian ? (uint)(source[0] | source[1] << 8 | source[2] << 16)
                                  : (uint)(source[2] | source[1] << 8 | source[0] << 16),
                _ => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(source)
                                  : BinaryPrimitives.ReadUInt32BigEndian(source)
            };
            int offset = x * 4;
            bgra[offset] = blue.Read(pixel);
            bgra[offset + 1] = green.Read(pixel);
            bgra[offset + 2] = red.Read(pixel);
            bgra[offset + 3] = 255;
        }
    }
}
