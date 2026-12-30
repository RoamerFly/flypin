using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Only the local, currently hovered surface has a pointer position.
    // A Portal screenshot carries neither cursor metadata nor permission
    // to query the desktop. Do not reuse the last position after leave.
    private DesktopCapture.LayerPointer? WaylandLayerPointer(Rect area,PixelSize pixels)
    {
        if (!hasPointer || !IsPointerOver || virtualFrom != null || !area.Contains(cursor) ||
            TopLevel.GetTopLevel(this) is not Window { IsActive:true } host ||
            host.PlatformImpl?.GetType().Assembly.GetName().Name!="Avalonia.Wayland") return null;
        var current=this.InputHitTest(cursor)?.Cursor;
        if (current == null) return null;
        var at=SamplePoint(area,pixels);
        DesktopCapture.LayerPointer? Stamp(SKBitmap bitmap,int hotX,int hotY)
        {
            using (bitmap)
            {
                double sx=pixels.Width/area.Width, sy=pixels.Height/area.Height;
                int w=(int)Math.Round(bitmap.Width*sx), h=(int)Math.Round(bitmap.Height*sy);
                if (w is <1 or >512 || h is <1 or >512) return null;
                var sprite=w==bitmap.Width && h==bitmap.Height ? bitmap.Copy() :
                    bitmap.Resize(new SKImageInfo(w,h,SKColorType.Bgra8888,SKAlphaType.Premul),
                        new SKSamplingOptions(SKFilterMode.Linear));
                return sprite==null ? null : new DesktopCapture.LayerPointer(
                    new PixelPoint(at.X-(int)Math.Round(hotX*sx),at.Y-(int)Math.Round(hotY*sy)),sprite);
            }
        }

        // Selection grips are bitmaps owned and drawn by this picker.
        foreach (var ((kind,size),grip) in gripCursors)
            if (size>0 && current==grip && current.ToString()=="BitmapCursor")
                return Stamp(DrawGripCursor(kind,size),size/2,size/2);

        // The pinned Avalonia Wayland backend uses these aliases in the
        // default 24px cursor theme. XcursorLibraryLoadImage only loads the
        // theme file. It takes no Display and never queries a pointer.
        string[] names=current.ToString() switch {
            nameof(StandardCursorType.Hand) => ["pointer","hand2","pointing_hand"],
            nameof(StandardCursorType.Cross) => ["crosshair","cross"],
            nameof(StandardCursorType.Arrow) => ["default","left_ptr"],
            _ => []
        };
        foreach (string name in names)
        {
            nint image;
            try { image=XcursorLibraryLoadImage(name,"default",24); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
            { return null; }
            if (image==0) continue;
            try
            {
                var data=Marshal.PtrToStructure<ThemeImage>(image);
                if (data.Width is <1 or >512 || data.Height is <1 or >512 || data.Pixels==0 ||
                    (uint)data.X >= data.Width || (uint)data.Y >= data.Height) return null;
                var bitmap=new SKBitmap(data.Width,data.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                var argb=new int[data.Width*data.Height];
                Marshal.Copy(data.Pixels,argb,0,argb.Length);
                Marshal.Copy(argb,0,bitmap.GetPixels(),argb.Length);
                return Stamp(bitmap,data.X,data.Y);
            }
            finally { XcursorImageDestroy(image); }
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThemeImage
    {
        public int Version, Size, Width, Height, X, Y, Delay;
        public nint Pixels;
    }
    [DllImport("libXcursor.so.1")] private static extern nint XcursorLibraryLoadImage(string name,string theme,int size);
    [DllImport("libXcursor.so.1")] private static extern void XcursorImageDestroy(nint image);
}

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
