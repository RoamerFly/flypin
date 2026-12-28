namespace FlyPin.Desktop;

// Each read consumes exactly one validated BGRA payload, even if the pin
// need not be repainted. Keep a single frame plus one comparison block.
internal sealed class LiveFrameBuffer
{
    private const int BlockSize=64*1024;
    private byte[] block=[];
    private int previousWidth;
    internal byte[] Pixels { get; private set; }=[];

    internal async ValueTask<bool> ReadChanged(Stream input,int width,int height,bool first,CancellationToken cancel)
    {
        int length=checked(width*height*4);
        bool compare=!first && width==previousWidth && Pixels.Length==length;
        // An interrupted read must not establish a new comparison baseline.
        previousWidth=0;
        int offset=0;
        if (compare)
        {
            bool changed=false;
            int capacity=Math.Min(length,BlockSize);
            if (block.Length<capacity) block=new byte[capacity];
            while (offset<length)
            {
                int count=Math.Min(length-offset,capacity);
                var incoming=block.AsMemory(0,count);
                await input.ReadExactlyAsync(incoming,cancel).ConfigureAwait(false);
                var previous=Pixels.AsMemory(offset,count);
                offset+=count;
                if (incoming.Span.SequenceEqual(previous.Span)) continue;
                incoming.CopyTo(previous);
                changed=true;
                break;
            }
            if (!changed)
            {
                previousWidth=width;
                return false;
            }
        }
        if (Pixels.Length!=length) Pixels=new byte[length];
        if (offset<length)
            await input.ReadExactlyAsync(Pixels.AsMemory(offset),cancel).ConfigureAwait(false);
        previousWidth=width;
        return true;
    }
}
