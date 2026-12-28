using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class PixelAdapter
{
    internal static PixelBox Box(this PixelRect r) => new(r.X, r.Y, r.Width, r.Height);
    internal static PixelRect Rect(this PixelBox r) => new(r.X, r.Y, r.Width, r.Height);
    internal static PixelTransform TransformTo(this PixelRect r, PixelSize size) =>
        new(r.X, r.Y, r.Width, r.Height, size.Width, size.Height);
}
