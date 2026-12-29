using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

// Keep a single position relative to the stitched document, not to the
// toolbar. Moving onto Finish must not discard the last in-bounds pointer.
internal sealed class ScrollPointer : IDisposable
{
    private bool horizontal;
    private PixelPoint position;
    private SKBitmap? image;

#if CLASSIC_NATIVE
    internal static Func<PixelRect,(PixelPoint,SKBitmap)?>? SyntheticPointer;
#endif
    internal ScrollPointer(bool horizontal) => this.horizontal = horizontal;

    internal void Reset(bool across) { Clear(); horizontal = across; }

    internal void Remember(PixelRect target, int origin, int prepended, SKBitmap frame, int desktopWidth, PixelRect? area = null,
        bool allowPartial = false, int documentLength = int.MaxValue)
    {
#if CLASSIC_NATIVE
        if (SyntheticPointer is { } read)
        {
            RememberSample(origin,prepended,documentLength,read(target));
            return;
        }
#endif
        var sample = OperatingSystem.IsWindows() ? DesktopCapture.WindowsPointer(target, frame, true, !allowPartial)
            : OperatingSystem.IsMacOS() ? MacPointer.Read(target, desktopWidth, area) : XPointer.Read(target);
        RememberSample(origin,prepended,documentLength,sample);
    }

    internal void RememberSample(int origin,int prepended,int documentLength,(PixelPoint Position,SKBitmap Image)? sample)
    {
        PixelPoint Shift(int n) => horizontal ? new PixelPoint(n, 0) : new PixelPoint(0, n);
        if (image != null)
        {
            position += Shift(prepended);
            // Never bring a pointer on a removed row back when the user
            // scrolls forward again after trimming the trailing edge.
            if ((horizontal ? position.X : position.Y) >= documentLength) Clear();
        }
        if (sample == null) return;
        image?.Dispose();
        (position, image) = sample.Value;
        position += Shift(origin);
    }

    internal void Draw(SKBitmap output, bool allowPartial = false)
    {
        if (image == null || !allowPartial && (position.X < 0 || position.Y < 0 ||
            position.X + image.Width > output.Width || position.Y + image.Height > output.Height)) return;
        using var canvas = new SKCanvas(output);
        canvas.DrawBitmap(image, position.X, position.Y);
    }

    internal void Clear() { image?.Dispose(); image = null; }
    public void Dispose() => Clear();

    internal static (PixelPoint, SKBitmap)? ReadX11(PixelRect target) => XPointer.Read(target);

    private static class XPointer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Cursor
        {
            public short X, Y;
            public ushort Width, Height, HotX, HotY;
            public nuint Serial;
            public nint Pixels;
        }

        [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint name);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
        [DllImport("libX11.so.6")] private static extern int XFree(nint ptr);
        [DllImport("libXfixes.so.3")] private static extern nint XFixesGetCursorImage(nint display);
        [DllImport("libXfixes.so.3")] private static extern int XFixesQueryExtension(nint display, out int evt, out int error);

        internal static (PixelPoint, SKBitmap)? Read(PixelRect target)
        {
            var display = XOpenDisplay(0);
            if (display == 0) return null;
            nint data = 0;
            try
            {
                if (XFixesQueryExtension(display, out _, out _) == 0) return null;
                data = XFixesGetCursorImage(display);
                if (data == 0) return null;
                var cursor = Marshal.PtrToStructure<Cursor>(data);
                if (cursor.X < target.X || cursor.Y < target.Y || cursor.X >= target.Right || cursor.Y >= target.Bottom ||
                    cursor.Pixels == 0 ||
                    cursor.Width is 0 or > 512 || cursor.Height is 0 or > 512) return null;
                var bitmap = new SKBitmap(cursor.Width, cursor.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                var pixels = MemoryMarshal.Cast<byte, uint>(bitmap.GetPixelSpan());
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = unchecked((uint)Marshal.ReadIntPtr(cursor.Pixels, i * IntPtr.Size));
                return (new PixelPoint(cursor.X - target.X - cursor.HotX, cursor.Y - target.Y - cursor.HotY), bitmap);
            }
            finally
            {
                if (data != 0) XFree(data);
                XCloseDisplay(display);
            }
        }
    }
}

internal static partial class DesktopCapture
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public nint Handle; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int Icon, HotX, HotY; public nint Mask, Color; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type, Width, Height, Stride;
        public ushort Planes, Depth;
        public nint Data;
    }
    [DllImport("user32")] private static extern bool GetCursorInfo(ref CursorInfo cursor);
    [DllImport("user32")] private static extern bool GetIconInfo(nint icon, out IconInfo info);
    [DllImport("user32")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon,
        int width, int height, int frame, nint brush, uint flags);
    [DllImport("gdi32", EntryPoint = "GetObjectW")] private static extern int GetBitmapInfo(nint handle, int size, out NativeBitmap bitmap);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, ref Header header, uint usage,
        out nint pixels, nint section, uint offset);
    [DllImport("gdi32")] private static extern bool GdiFlush();

    internal static (PixelPoint, SKBitmap)? WindowsPointer(PixelRect target, SKBitmap frame, bool allowPartial = false,
        bool requireInside = false)
    {
        var state = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref state) || (state.Flags & 1) == 0) return null;
        if (requireInside && (state.X < target.X || state.X >= target.Right || state.Y < target.Y || state.Y >= target.Bottom))
            return null;
        return ComposePointer(target,frame,state.Handle,new PixelPoint(state.X,state.Y),allowPartial);
    }

    internal static (PixelPoint, SKBitmap)? ComposePointer(PixelRect target,SKBitmap frame,
        nint handle,PixelPoint location,bool allowPartial)
    {
        if (handle == 0 || !allowPartial && !target.Contains(location) || !GetIconInfo(handle,out var icon)) return null;
        nint dc = 0, dib = 0;
        try
        {
            if (GetBitmapInfo(icon.Color != 0 ? icon.Color : icon.Mask, Marshal.SizeOf<NativeBitmap>(), out var info) == 0)
                return null;
            int width = info.Width, height = icon.Color != 0 ? info.Height : info.Height / 2;
            if (width is < 1 or > 512 || height is < 1 or > 512) return null;
            var stampBounds = new PixelRect(location.X-target.X-icon.HotX,location.Y-target.Y-icon.HotY,width,height);
            var visible = stampBounds.Intersect(new PixelRect(0,0,frame.Width,frame.Height));
            if (visible.Width < 1 || visible.Height < 1 || !allowPartial && visible != stampBounds) return null;
            int x = visible.X, y = visible.Y, w = visible.Width, h = visible.Height;
            dc = CreateCompatibleDC(0);
            if (dc == 0) return null;
            var header = new Header { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
            dib = CreateDIBSection(dc, ref header, 0, out var pixels, 0, 0);
            if (dib == 0) return null;
            var old = SelectObject(dc, dib);
            if (old == 0 || old == -1) return null;
            // Draw over the matching frame so monochrome XOR cursors work too.
            var bytes = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
                Marshal.Copy(frame.GetPixels() + (row+y)*frame.RowBytes + x*4, bytes, row*w*4, w*4);
            Marshal.Copy(bytes, 0, pixels, bytes.Length);
            bool ok = DrawIconEx(dc, stampBounds.X-x, stampBounds.Y-y, handle, width, height, 0, 0, 3);
            GdiFlush();
            SelectObject(dc, old);
            if (!ok) return null;
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            var stamp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            Marshal.Copy(bytes, 0, stamp.GetPixels(), bytes.Length);
            return (new PixelPoint(x,y), MakeOpaque(stamp));
        }
        finally
        {
            if (dc != 0) DeleteDC(dc);
            if (dib != 0) DeleteObject(dib);
            if (icon.Color != 0) DeleteObject(icon.Color);
            if (icon.Mask != 0) DeleteObject(icon.Mask);
        }
    }
}
