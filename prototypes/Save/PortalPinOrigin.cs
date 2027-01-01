using Avalonia;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// The Screenshot portal returns an image URI without a global origin. Only
// treat frame pixels as screen coordinates on a matching, stable 1:1 desktop.
internal sealed record PortalPinOrigin(PixelRect[] Outputs, PixelSize Frame)
{
    internal static PixelRect[] Layout(Screens screens) =>
        screens.All.Any(s=>s.Scaling!=1) ? [] :
        screens.All.Select(s=>s.Bounds).OrderBy(r=>r.X).ThenBy(r=>r.Y).ToArray();

    internal bool Matches(PixelRect[] current) =>
        Outputs.Length>0 && Outputs.SequenceEqual(current) &&
        Outputs.Min(s=>s.X)==0 && Outputs.Min(s=>s.Y)==0 &&
        Outputs.Max(s=>s.Right)==Frame.Width && Outputs.Max(s=>s.Bottom)==Frame.Height;
}
