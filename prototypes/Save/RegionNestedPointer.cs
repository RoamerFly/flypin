using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    // A nested capture has the parent's permission rectangle only. In
    // particular, Wayland's screenshot grant does not grant XWayland access.
    internal static LayerPointer? ReadLayerPointer(PixelRect desktop,PixelSize pixels)
    {
        if (UsesPortal || desktop.Width<=0 || desktop.Height<=0) return null;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // AppKit uses display points; the frozen image may be Retina.
                var local = new PixelRect(default(PixelPoint),pixels);
                return MacPointer.Read(local,pixels.Width,desktop) is { } sample
                    ? new LayerPointer(sample.Item1,sample.Item2) : null;
            }
            if (desktop.Size!=pixels) return null;
            if (OperatingSystem.IsWindows())
            {
                var state = new CursorInfo { Size=Marshal.SizeOf<CursorInfo>() };
                if (!GetCursorInfo(ref state) || (state.Flags & 1)==0 || state.Handle==0 ||
                    state.X<desktop.X || state.Y<desktop.Y || state.X>=desktop.Right || state.Y>=desktop.Bottom)
                    return null;
                return new LayerPointer(new PixelPoint(state.X-desktop.X,state.Y-desktop.Y),null,state.Handle);
            }
            return OperatingSystem.IsLinux() && ScrollPointer.ReadX11(desktop) is { } cursor
                ? new LayerPointer(cursor.Item1,cursor.Item2) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        {
            return null;
        }
    }

    internal sealed class LayerPointer(PixelPoint at, SKBitmap? sprite, nint windowsCursor = 0) : IDisposable
    {
        internal void Paint(RenderTargetBitmap surface)
        {
            if (sprite!=null) { Draw(surface,at,sprite); return; }
            if (windowsCursor==0) return;

            // Windows monochrome cursors XOR against the pixels beneath the
            // glyph (including a hovered tool). ComposePointer limits each
            // axis to 512 px. Read back only that neighborhood of our overlay.
            var bounds=new PixelRect(default(PixelPoint),surface.PixelSize);
            var patch=bounds.Intersect(new PixelRect(at.X-512,at.Y-512,1024,1024));
            if (patch.Width<=0 || patch.Height<=0) return;
            var type=surface.Format==PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888;
            using var raw=new SKBitmap(patch.Width,patch.Height,type,SKAlphaType.Premul);
            surface.CopyPixels(patch,raw.GetPixels(),raw.RowBytes*raw.Height,raw.RowBytes);
            using var bgra=type==SKColorType.Bgra8888 ? null : raw.Copy(SKColorType.Bgra8888);
            if (ComposePointer(patch,bgra ?? raw,windowsCursor,at,true) is not { } sample) return;
            using var image=sample.Item2;
            Draw(surface,patch.Position+sample.Item1,image);
        }

        private static void Draw(RenderTargetBitmap surface,PixelPoint position,SKBitmap image)
        {
            var format=image.ColorType==SKColorType.Rgba8888 ? PixelFormat.Rgba8888 : PixelFormat.Bgra8888;
            var alpha=image.AlphaType==SKAlphaType.Opaque ? AlphaFormat.Opaque : AlphaFormat.Premul;
            using var bitmap=new Bitmap(format,alpha,image.GetPixels(),new PixelSize(image.Width,image.Height),
                new Vector(96,96),image.RowBytes);
            using var dc=surface.CreateDrawingContext(clear:false);
            dc.DrawImage(bitmap,new Rect(position.X,position.Y,image.Width,image.Height));
        }

        public void Dispose() => sprite?.Dispose();
    }
}
