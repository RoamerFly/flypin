using Avalonia;

namespace FlyPin.Desktop;

internal static class MacWindowPixels
{
    internal static PixelSize Size(double width,double height,float scale)
    {
        double w=Math.Round(width*scale,MidpointRounding.AwayFromZero);
        double h=Math.Round(height*scale,MidpointRounding.AwayFromZero);
        if (!(scale>0 && w>=1 && h>=1 && w<=32768 && h<=32768 && w*h<=32_000_000))
            throw new IOException("无法读取该窗口的像素尺寸。");
        return new((int)w,(int)h);
    }

    internal static PixelPoint DrawOrigin(PixelSize full,PixelRect area)
    {
        if (area.X<0 || area.Y<0 || area.Width<=0 || area.Height<=0 ||
            area.X>full.Width-area.Width || area.Y>full.Height-area.Height)
            throw new ArgumentOutOfRangeException(nameof(area));
        // Quartz draws from bottom left. The selection uses top-left pixel coordinates.
        return new(-area.X,area.Y+area.Height-full.Height);
    }
}
