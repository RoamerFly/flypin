using Avalonia;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// The Screenshot portal returns an image URI without a global origin. Only
// map a full raster to a stable logical desktop. GNOME checks monitor scales separately.
internal sealed record PortalPinOrigin(PixelRect[] Outputs, PixelSize Frame)
{
    internal static PixelRect[] Layout(Screens screens) =>
        screens.All.Any(s=>s.Scaling!=1) ? [] :
        screens.All.Select(s=>s.Bounds).OrderBy(r=>r.X).ThenBy(r=>r.Y).ToArray();

    internal bool Matches(PixelRect[] current, double factor=1) =>
        Outputs.Length>0 && Outputs.SequenceEqual(current) &&
        Outputs.Min(s=>s.X)==0 && Outputs.Min(s=>s.Y)==0 &&
        (long)Outputs.Max(s=>s.Right)*factor==Frame.Width &&
        (long)Outputs.Max(s=>s.Bottom)*factor==Frame.Height;

    // Shell captures the stage at the largest output scale. Accept only
    // exact logical edges and leave the underlying bitmap untouched.
    internal (PixelRect Rect,double Scale)? ScaledSelection(PixelRect[] current, PixelRect pixels)
    {
        if (Outputs.Length==0 || pixels.X<0 || pixels.Y<0 || pixels.Width<=0 || pixels.Height<=0 ||
            (long)pixels.X+pixels.Width>Frame.Width || (long)pixels.Y+pixels.Height>Frame.Height) return null;
        double factor=(double)Frame.Width/Outputs.Max(s=>s.Right);
        if (factor is not (1.25 or 1.5 or 1.75 or 2) || !Matches(current,factor)) return null;
        int quarters=(int)(factor*4);
        bool Exact(int value) => (4L*value)%quarters==0;
        int Logical(int value) => (int)(4L*value/quarters);
        if (!Exact(pixels.X) || !Exact(pixels.Y) || !Exact(pixels.Width) || !Exact(pixels.Height)) return null;
        return (new PixelRect(Logical(pixels.X),Logical(pixels.Y),Logical(pixels.Width),Logical(pixels.Height)),factor);
    }
}
