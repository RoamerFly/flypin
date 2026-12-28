using System.Buffers;
using System.Net;

namespace FlyPin.Desktop;

// Keep Content-Length for servers that require it, without allocating a
// contiguous buffer for the complete image history or flattening it for transmission.
internal sealed class SegmentedJson(CancellationToken cancellation) : HttpContent, IBufferWriter<byte>
{
    private readonly List<ReadOnlyMemory<byte>> blocks = [];
    private byte[] current = [];
    private int used;
    private long length;

    public void Advance(int count)
    {
        if ((uint)count > (uint)(current.Length - used)) throw new ArgumentOutOfRangeException(nameof(count));
        used += count;
        length += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        int required = Math.Max(1, sizeHint);
        if (current.Length - used < required)
        {
            if (used > 0) blocks.Add(current.AsMemory(0, used));
            current = GC.AllocateUninitializedArray<byte>(Math.Max(64 * 1024, required));
            used = 0;
        }
        return current.AsMemory(used);
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    protected override bool TryComputeLength(out long result)
    {
        result = length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => SerializeToStreamAsync(stream, context, cancellation);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context,
        CancellationToken token)
    {
        foreach (var block in blocks)
            await stream.WriteAsync(block, token).ConfigureAwait(false);
        if (used > 0)
            await stream.WriteAsync(current.AsMemory(0, used), token).ConfigureAwait(false);
    }
}
