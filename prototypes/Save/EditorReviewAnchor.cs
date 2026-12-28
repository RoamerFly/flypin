using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ReviewAnchor? CurrentReviewAnchor()
    {
        if (editorAnchor is not { } anchor || source == null || rotation != 0 || flipX || flipY)
            return null;

        // Selection and rawCrop both use capture pixels. Display can be in
        // different units on Retina and must not be used to scale the crop.
        var original = suspended != null ? source : uncropped ?? source;
        var full = new PixelSize(original.Width, original.Height);
        if (anchor.Selection.Size != full || anchor.Frame.Width <= 0 || anchor.Frame.Height <= 0 ||
            anchor.Display.Width <= 0 || anchor.Display.Height <= 0 ||
            anchor.Shape is string mask && !ShapeData.IsValid(mask)) return null;
        try { anchor.Region(anchor.Frame); }
        catch (IOException) { return null; }

        // Original preview temporarily replaces source while retaining the
        // crop for ShowCurrent. Export scale never changes CurrentPixels().
        var current = new PixelSize(source.Width, source.Height);
        if (suspended != null || rawCrop is not { } crop)
            return current == full ? anchor : null;
        if (anchor.Shape != null || !crop.Fits(full) || crop.Width != current.Width || crop.Height != current.Height)
            return null;
        return anchor with { ActiveWindow = null, NeedsWindow = anchor.NeedsWindow || anchor.ActiveWindow != null,
            Selection = new PixelRect(anchor.Selection.X + crop.X,
            anchor.Selection.Y + crop.Y, crop.Width, crop.Height) };
    }
}
