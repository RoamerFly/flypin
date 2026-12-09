using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class SelectionCursor
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo
    {
        [MarshalAs(UnmanagedType.Bool)] internal bool Icon;
        internal uint X,Y;
        internal IntPtr Mask,Color;
    }
    [DllImport("user32")] static extern IntPtr CreateIconIndirect(ref CursorInfo info);
    [DllImport("user32")] static extern bool DestroyCursor(IntPtr handle);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32")] static extern IntPtr CreateBitmap(int width,int height,uint planes,uint bits,byte[] data);

    internal static readonly Cursor Horizontal=Create(0,false,Cursors.SizeWE);
    internal static readonly Cursor Vertical=Create(90,false,Cursors.SizeNS);
    internal static readonly Cursor Away=Create(45,false,Cursors.SizeNWSE);
    internal static readonly Cursor Across=Create(-45,false,Cursors.SizeNESW);
    internal static readonly Cursor Move=Create(0,true,Cursors.SizeAll);

    static Cursor Create(float angle,bool move,Cursor fallback)
    {
        int width=Math.Max(24,Math.Min(64,SystemInformation.CursorSize.Width));
        using(var bitmap=new Bitmap(width,width,PixelFormat.Format32bppArgb))
        {
            using(var graphics=Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode=SmoothingMode.AntiAlias;
                graphics.TranslateTransform(width/2f,width/2f);
                graphics.ScaleTransform(width/32f,width/32f);
                graphics.RotateTransform(angle);
                using(var path=new GraphicsPath())
                {
                    AddArrows(path);
                    if(move)
                    {
                        using(var vertical=new GraphicsPath())
                        {
                            AddArrows(vertical);
                            using(var rotate=new Matrix()) { rotate.Rotate(90);vertical.Transform(rotate); }
                            path.AddPath(vertical,false);
                        }
                    }
                    Draw(graphics,path,Color.FromArgb(9,31,27),4.8f);
                    Draw(graphics,path,Color.FromArgb(247,255,251),2.2f);
                }
            }
            var info=new CursorInfo { X=(uint)width/2,Y=(uint)width/2 };
            try
            {
                info.Color=bitmap.GetHbitmap(Color.FromArgb(0));
                info.Mask=CreateBitmap(width,width,1,1,new byte[((width+15)/16)*2*width]);
                if(info.Mask==IntPtr.Zero) return fallback;
                var handle=CreateIconIndirect(ref info);
                if(handle==IntPtr.Zero) return fallback;
                AppDomain.CurrentDomain.ProcessExit+=(s,e)=>DestroyCursor(handle);
                return new Cursor(handle);
            }
            finally
            {
                if(info.Mask!=IntPtr.Zero) DeleteObject(info.Mask);
                if(info.Color!=IntPtr.Zero) DeleteObject(info.Color);
            }
        }
    }

    static void AddArrows(GraphicsPath path)
    {
        path.AddLine(-11,0,11,0);
        path.StartFigure();
        path.AddLines(new[]{new Point(-6,-5),new Point(-11,0),new Point(-6,5)});
        path.StartFigure();
        path.AddLines(new[]{new Point(6,-5),new Point(11,0),new Point(6,5)});
    }

    static void Draw(Graphics graphics,GraphicsPath path,Color color,float width)
    {
        using(var pen=new Pen(color,width) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            graphics.DrawPath(pen,path);
    }
}
