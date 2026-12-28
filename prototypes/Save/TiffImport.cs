using System.Buffers.Binary;
using SkiaSharp;

namespace FlyPin.Desktop;

// Classic TIFF, first image, contiguous strips. Read only image tags. In
// particular do not allocate metadata from EXIF or follow nested directories.
internal sealed partial class TiffImport
{
    private const int MaxInput = 160 * 1024 * 1024;
    private readonly int width, height, samples, bits, photo, alpha, compression, rows, rowBytes;
    private readonly bool predict;
    private readonly uint[] offsets, lengths;
    private readonly uint[]? palette;
    // 1.0.1 opens the stored pixels through GDI+ without auto-rotating tag 274.
    internal (int Width, int Height) Dimensions => (width,height);

    private static IOException Damaged() => new("TIFF 图像数据损坏或不完整。");
    private static IOException Unsupported() => new("暂不支持此 TIFF 的压缩方式、颜色或分块布局。请转换为 RGB TIFF 或 PNG。");

    internal TiffImport(Stream file)
    {
        if (file.Length > MaxInput) throw new IOException("TIFF 文件过大，请先缩小图片。");
        file.Position = 0;
        var header = new byte[8];
        file.ReadExactly(header);
        bool little = header.AsSpan(0,2).SequenceEqual("II"u8);
        if (!little && !header.AsSpan(0,2).SequenceEqual("MM"u8)) throw Damaged();
        ushort Short(ReadOnlySpan<byte> data) => little
            ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);
        uint Long(ReadOnlySpan<byte> data) => little
            ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
        if (Short(header.AsSpan(2)) != 42) throw Unsupported();

        void Seek(uint at,int size)
        {
            if (at < 8 || at > file.Length-size) throw Damaged();
            file.Position = at;
        }
        Seek(Long(header.AsSpan(4)),2);
        file.ReadExactly(header.AsSpan(0,2));
        int fields = Short(header);
        if (fields is 0 or > 4096) throw Damaged();
        var entries = new byte[fields*12+4]; // includes the next-page pointer
        file.ReadExactly(entries);
        var location = new Dictionary<int,int>();
        for (int i=0; i<fields; i++)
        {
            int tag = Short(entries.AsSpan(i*12));
            if (!location.TryAdd(tag,i*12)) throw Damaged();
        }
        uint[] Values(int tag,int max)
        {
            if (!location.TryGetValue(tag,out int start)) throw Damaged();
            var entry = entries.AsSpan(start,12);
            int size = Short(entry[2..]) switch { 3 => 2, 4 => 4, _ => throw Unsupported() };
            uint count = Long(entry[4..]);
            if (count == 0 || count > max) throw Damaged();
            int length = (int)count*size;
            Span<byte> data = entry[8..];
            if (length > 4)
            {
                Seek(Long(data),length);
                data = new byte[length];
                file.ReadExactly(data);
            }
            var values = new uint[count];
            for (int i=0; i<values.Length; i++)
                values[i] = size == 2 ? Short(data[(i*2)..]) : Long(data[(i*4)..]);
            return values;
        }
        int Field(int tag,int? fallback = null)
        {
            if (fallback is int value && !location.ContainsKey(tag)) return value;
            uint first = Values(tag,1)[0];
            return first <= int.MaxValue ? (int)first : throw Damaged();
        }

        width = Field(256);
        height = Field(257);
        DesktopCapture.CheckImageSize(width,height);
        photo = Field(262);
        int colorSamples = photo switch { 0 or 1 or 3 => 1, 2 => 3, _ => throw Unsupported() };
        samples = Field(277,1);
        if (samples != colorSamples && samples != colorSamples+1) throw Unsupported();
        alpha = samples > colorSamples ? Field(338,0) : 0;
        var depths = location.ContainsKey(258) ? Values(258,samples) : [1u];
        bits = (int)depths[0];
        compression = Field(259,1);
        int predictor = Field(317,1);
        if (bits is not (1 or 2 or 4 or 8) || bits < 8 && samples != 1 ||
            depths.Any(value => value != bits) || alpha is < 0 or > 2 ||
            Field(284,1) != 1 || Field(266,1) != 1 ||
            compression is not (1 or 5 or 8 or 32946 or 32773) ||
            predictor is not (1 or 2) || predictor == 2 && bits != 8 ||
            location.ContainsKey(339) && Values(339,samples).Any(v => v != 1) ||
            location.ContainsKey(324)) throw Unsupported();
        predict = predictor == 2;
        if (photo == 3)
        {
            int colors = 3 << bits;
            palette = Values(320,colors);
            if (palette.Length != colors || palette.Any(v => v > ushort.MaxValue)) throw Damaged();
        }

        rows = location.ContainsKey(278) ? (int)Math.Min((uint)height,Values(278,1)[0]) : height;
        if (rows == 0) throw Damaged();
        int strips = (height+rows-1)/rows;
        rowBytes = (width*samples*bits+7)/8;
        offsets = Values(273,strips);
        lengths = Values(279,strips);
        if (offsets.Length != strips || lengths.Length != strips) throw Damaged();
        long input = 0;
        for (int i=0; i<strips; i++)
        {
            int expected = rowBytes*Math.Min(rows,height-i*rows);
            input += lengths[i];
            if (lengths[i] == 0 || input > MaxInput || offsets[i] < 8 ||
                offsets[i] > file.Length-lengths[i] ||
                compression == 1 && lengths[i] != expected) throw Damaged();
        }
    }

    internal SKBitmap Decode(Stream file)
    {
        var (w,h) = Dimensions;
        var result = new SKBitmap(w,h,SKColorType.Rgba8888,SKAlphaType.Premul);
        try
        {
            var pixels = result.GetPixelSpan();
            var row = new byte[rowBytes];
            var reader = new StripReader(file);
            for (int i=0,y=0; i<offsets.Length; i++)
            {
                reader.Begin(offsets[i],(int)lengths[i]);
                using var inflater = compression is 8 or 32946
                    ? new System.IO.Compression.ZLibStream(reader,System.IO.Compression.CompressionMode.Decompress,true)
                    : null;
                int end = Math.Min(y+rows,height);
                for (; y<end; y++)
                {
                    if (inflater != null) inflater.ReadExactly(row);
                    else if (compression == 5) reader.LzwRow(row);
                    else if (compression == 32773) reader.PackedRow(row);
                    else reader.ReadExactly(row);
                    if (predict)
                        for (int j=samples; j<row.Length; j++) row[j] = unchecked((byte)(row[j]+row[j-samples]));
                    CopyRow(row,y,pixels,result.RowBytes);
                }
                if (compression == 5) reader.EndLzw();
                if (inflater != null && inflater.ReadByte() != -1) throw Damaged();
            }
            return result;
        }
        catch (InvalidDataException ex)
        {
            result.Dispose();
            throw new IOException("TIFF 压缩数据无效。",ex);
        }
        catch { result.Dispose(); throw; }
    }

    private void CopyRow(ReadOnlySpan<byte> row,int y,Span<byte> pixels,int stride)
    {
        int max = (1<<bits)-1;
        int start = y*stride;
        for (int x=0; x<width; x++)
        {
            int sample = x*samples;
            int r,g,b;
            if (photo == 2)
            {
                r = row[sample];
                g = row[sample+1];
                b = row[sample+2];
            }
            else
            {
                int value = bits == 8 ? row[sample] : (row[x*bits/8] >> (8-bits-x*bits%8)) & max;
                if (palette != null)
                {
                    r = (int)palette[value]>>8;
                    g = (int)palette[value+max+1]>>8;
                    b = (int)palette[value+2*(max+1)]>>8;
                }
                else r = g = b = (photo == 0 ? max-value : value)*255/max;
            }
            int a = alpha == 0 ? 255 : row[sample+samples-1];
            if (alpha == 2 && a != 255)
            {
                r = (r*a+127)/255;
                g = (g*a+127)/255;
                b = (b*a+127)/255;
            }
            int at = start+4*x;
            pixels[at] = (byte)Math.Min(r,a);
            pixels[at+1] = (byte)Math.Min(g,a);
            pixels[at+2] = (byte)Math.Min(b,a);
            pixels[at+3] = (byte)a;
        }
    }
}
