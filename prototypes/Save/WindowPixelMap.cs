using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Convert the selected physical pixels directly, without allocating a second
// full-sized bitmap. Nearest-neighbour coordinates are relative to the entire
// window, so an area request and the corresponding full-frame crop agree.
internal sealed class WindowPixelMap
{
    private readonly int[] columns, rows, line;

    internal WindowPixelMap(int sourceWidth,int sourceHeight,int width,int height)
    {
        columns=FlyPin.Core.PixelTransform.SampleIndices(sourceWidth,width);
        rows=FlyPin.Core.PixelTransform.SampleIndices(sourceHeight,height);
        line=new int[sourceWidth];
    }

    internal void Copy(nint pixels,int left,int top,int width,int height,byte[] buffer)
    {
        var output=MemoryMarshal.Cast<byte,int>(buffer.AsSpan());
        int last=-1;
        for (int y=0;y<height;y++)
        {
            int row=rows[top+y];
            var target=output.Slice(y*width,width);
            if (row==last)
            {
                output.Slice((y-1)*width,width).CopyTo(target);
                continue;
            }
            Marshal.Copy(pixels+row*line.Length*4,line,0,line.Length);
            for (int x=0;x<width;x++) target[x]=line[columns[left+x]];
            last=row;
        }
    }
}
