namespace FlyPin.Desktop;

internal sealed partial class TiffImport
{
    // Each strip has its own compressed byte range. Decode into one row at a
    // time, even for a file that puts all 32 million pixels in a single strip.
    private sealed class StripReader(Stream file) : Stream
    {
        private int remaining;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer,int offset,int count) => Read(buffer.AsSpan(offset,count));

        internal void Begin(long offset,int length)
        {
            file.Position = offset;
            remaining = length;
            buffered = pending = 0;
            ResetTable();
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            // A codec asking for more bytes after its strip ends has not seen
            // a complete stream. Do not let it consume the following strip.
            if (remaining == 0) throw Damaged();
            int count = file.Read(buffer[..Math.Min(buffer.Length,remaining)]);
            if (count == 0) throw Damaged();
            remaining -= count;
            return count;
        }

        public override int ReadByte()
        {
            if (remaining == 0) throw Damaged();
            int value = file.ReadByte();
            if (value < 0) throw Damaged();
            remaining--;
            return value;
        }

        internal void PackedRow(Span<byte> row)
        {
            while (!row.IsEmpty)
            {
                int code = ReadByte();
                if (code == 128) continue;
                int count = code < 128 ? code+1 : 257-code;
                if (count > row.Length) throw Damaged();
                if (code < 128) ReadExactly(row[..count]);
                else row[..count].Fill((byte)ReadByte());
                row = row[count..];
            }
        }

        // TIFF LZW uses MSB-first 9-12 bit codes and early code-width changes.
        // A phrase may cross rows, but never crosses a strip boundary.
        private const int Clear = 256, End = 257;
        private readonly ushort[] parent = new ushort[4096];
        private readonly byte[] suffix = new byte[4096], phrase = new byte[4096];
        private int buffered, reservoir, pending, codeBits, next, previous;
        private byte first;

        private void ResetTable()
        {
            codeBits = 9;
            next = End+1;
            previous = -1;
        }

        private int ReadCode()
        {
            while (buffered < codeBits)
            {
                reservoir = (reservoir << 8) | ReadByte();
                buffered += 8;
            }
            buffered -= codeBits;
            return (reservoir >> buffered) & ((1<<codeBits)-1);
        }

        internal void LzwRow(Span<byte> row)
        {
            int i = 0;
            while (i < row.Length)
            {
                if (pending != 0)
                {
                    row[i++] = phrase[--pending];
                    continue;
                }
                int code = ReadCode();
                if (code == Clear) { ResetTable(); continue; }
                if (code == End || code > next || previous < 0 && code > 255) throw Damaged();
                int current = code;
                if (current == next)
                {
                    phrase[pending++] = first;
                    current = previous;
                }
                // Each dictionary entry points to a previously defined, lower
                // code. Thus a phrase is shorter than the 4096-entry buffer.
                while (current > End)
                {
                    phrase[pending++] = suffix[current];
                    current = parent[current];
                }
                first = (byte)current;
                phrase[pending++] = first;
                if (previous >= 0 && next < parent.Length)
                {
                    parent[next] = (ushort)previous;
                    suffix[next++] = first;
                    if (codeBits < 12 && next == (1<<codeBits)-1) codeBits++;
                }
                previous = code;
            }
        }

        internal void EndLzw()
        {
            if (pending != 0) throw Damaged();
            int code;
            do { code = ReadCode(); } while (code == Clear);
            if (code != End) throw Damaged();
        }
    }
}
