using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Owned strips follow the pin in z-order without covering its content or intercepting input.
internal sealed class PinGlow : IDisposable
{
    readonly Edge[] edges = { new Edge(), new Edge(), new Edge(), new Edge() };

    public void Update(Pin pin)
    {
        var r = pin.Bounds;
        int pad = Math.Max(9, (int)Math.Round(10 * Desktop.Dpi(pin.Handle) / 96.0));
        edges[0].Place(pin.Handle,new Rectangle(r.Left-pad,r.Top-pad,r.Width+2*pad,pad),pad,true,true);
        edges[1].Place(pin.Handle,new Rectangle(r.Left-pad,r.Bottom,r.Width+2*pad,pad),pad,true,false);
        edges[2].Place(pin.Handle,new Rectangle(r.Left-pad,r.Top,pad,r.Height),pad,false,true);
        edges[3].Place(pin.Handle,new Rectangle(r.Right,r.Top,pad,r.Height),pad,false,false);
    }

    public void Dispose()
    {
        foreach (var edge in edges) if (edge.Handle != IntPtr.Zero) edge.DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential, Pack=1)]
    struct Blend { public byte op, flags, alpha, format; }
    [DllImport("user32")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Point pt,
        ref Size size, IntPtr dc, ref Point origin, uint key, ref Blend blend, uint flags);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);

    sealed class Edge : NativeWindow
    {
        Size rendered;
        internal void Place(IntPtr owner, Rectangle r, int pad, bool horizontal, bool reverse)
        {
            if (r.Width <= 0 || r.Height <= 0 || Math.Max(r.Width,r.Height)>65535)
            {
                if (Handle!=IntPtr.Zero) DestroyHandle();
                rendered=Size.Empty;
                return;
            }
            if (Handle == IntPtr.Zero)
                CreateHandle(new CreateParams {
                    Parent = owner, Style = unchecked((int)0x80000000),
                    ExStyle = 0x080800A0 // NOACTIVATE | LAYERED | TOOLWINDOW | TRANSPARENT
                });
            CapturePrivacy.Apply(Handle);
            if (rendered != r.Size)
            {
                using (var image = new Bitmap(r.Width,r.Height,PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(image))
                        for (int i=0; i<pad; i++)
                        {
                            int pos = reverse ? pad-1-i : i;
                            using (var brush = new SolidBrush(Tint(i,pad)))
                                if (horizontal) g.FillRectangle(brush,pad,pos,r.Width-2*pad,1);
                                else g.FillRectangle(brush,pos,0,1,r.Height);
                        }
                    if (horizontal)
                        for (int i=0;i<pad;i++)
                            for (int j=0;j<pad;j++)
                            {
                                int y = reverse ? pad-1-i : i;
                                Color c = Tint(Math.Sqrt(i*i+(j+1)*(j+1)),pad);
                                image.SetPixel(pad-1-j,y,c);
                                image.SetPixel(r.Width-pad+j,y,c);
                            }
                    Present(image,r);
                }
            }
            SetWindowPos(Handle,IntPtr.Zero,r.X,r.Y,0,0,0x55); // show without activation or reordering
        }

        void Present(Bitmap image, Rectangle r)
        {
            var bitmap=image.GetHbitmap(Color.FromArgb(0));
            var dc=CreateCompatibleDC(IntPtr.Zero);
            var old=SelectObject(dc,bitmap);
            try
            {
                var pt=r.Location;
                var size=r.Size;
                var origin=Point.Empty;
                var blend=new Blend { alpha=255, format=1 };
                if (UpdateLayeredWindow(Handle,IntPtr.Zero,ref pt,ref size,dc,ref origin,0,ref blend,2))
                    rendered=size;
            }
            finally { SelectObject(dc,old); DeleteObject(bitmap); DeleteDC(dc); }
        }

        static Color Tint(double distance, int pad)
        {
            double d=distance*10/pad;
            int alpha=(int)Math.Round(130*Math.Exp(-d*d/16)+90*Math.Exp(-d*d/0.8));
            return Color.FromArgb(alpha,0,117,81);
        }
    }
}
