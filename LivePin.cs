using System;
using System.Drawing;
using System.Runtime.InteropServices;

internal sealed class LivePin : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Props
    {
        public uint flags;
        public Desktop.Rect dest, source;
        public byte opacity;
        public int visible, clientOnly;
    }
    [DllImport("dwmapi")]
    static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi")]
    static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref Props props);
    [DllImport("dwmapi")]
    static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr source,IntPtr dc,uint flags);
    readonly Anchor target;
    IntPtr thumb;
    readonly Desktop.Rect src;
    public LivePin(IntPtr dest, Anchor anchor, Size size)
    {
        target = anchor;
        var r = anchor.Resolve();
        var window = Desktop.Bounds(new IntPtr(anchor.Handle));
        r.Offset(-window.X, -window.Y);
        src = new Desktop.Rect { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom };
        Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(dest, new IntPtr(anchor.Handle), out thumb));
        try
        {
            Resize(size);
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    internal Bitmap CaptureFrame()
    {
        return CaptureWindow(new IntPtr(target.Handle), target.Resolve());
    }
    internal static Bitmap CaptureWindow(IntPtr handle, Rectangle area)
    {
        var window = Desktop.Bounds(handle);
        if (!window.Contains(area) || (long)window.Width * window.Height > 32000000)
            throw new InvalidOperationException("目标窗口的截图范围不可用。");
        area.Offset(-window.Left,-window.Top);
        using (var image = new Bitmap(window.Width,window.Height,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            using (var g=Graphics.FromImage(image))
            {
                var dc=g.GetHdc();
                try { if(!PrintWindow(handle,dc,2)) throw new InvalidOperationException("无法读取当前窗口画面。"); }
                finally {g.ReleaseHdc(dc);}
            }
            return image.Clone(area,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        }
    }
    public void Resize(Size s)
    {
        var props = new Props { flags = 1 | 2 | 4 | 8 | 16, dest = new Desktop.Rect { R = s.Width, B = s.Height },
                                source = src, opacity = 255, visible = 1 };
        Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumb, ref props));
    }
    public void Dispose()
    {
        if (thumb != IntPtr.Zero)
        {
            DwmUnregisterThumbnail(thumb);
            thumb = IntPtr.Zero;
        }
    }
}
