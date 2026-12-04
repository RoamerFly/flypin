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
    IntPtr thumb;
    readonly Desktop.Rect src;
    public LivePin(IntPtr dest, Anchor anchor, Size size)
    {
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
