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

    internal bool Matches(PixelRect[] current, int factor=1) =>
        Outputs.Length>0 && Outputs.SequenceEqual(current) &&
        Outputs.Min(s=>s.X)==0 && Outputs.Min(s=>s.Y)==0 &&
        (long)Outputs.Max(s=>s.Right)*factor==Frame.Width &&
        (long)Outputs.Max(s=>s.Bottom)*factor==Frame.Height;

    // A mixed 1x/2x Shell screenshot uses the highest scale across the
    // entire stage. Never round a partial pixel or resize the source bitmap.
    internal PixelRect? DoubleRasterSelection(PixelRect[] current, PixelRect pixels)
    {
        if (!Matches(current,2) || ((pixels.X|pixels.Y|pixels.Width|pixels.Height)&1)!=0 ||
            pixels.X<0 || pixels.Y<0 || pixels.Right>Frame.Width || pixels.Bottom>Frame.Height)
            return null;
        return new PixelRect(pixels.X/2,pixels.Y/2,pixels.Width/2,pixels.Height/2);
    }
}
