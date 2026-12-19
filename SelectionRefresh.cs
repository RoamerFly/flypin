using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Render against the original desktop pixels so monochrome XOR cursors keep their appearance.
internal sealed class CursorStamp : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo { public int Size,Flags; public IntPtr Handle; public Point Position; }
    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo { public int Icon,HotX,HotY; public IntPtr Mask,Color; }
    [DllImport("user32")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32")] static extern bool GetIconInfo(IntPtr cursor,out IconInfo info);
    [DllImport("user32")] static extern bool DrawIconEx(IntPtr dc,int x,int y,IntPtr icon,int w,int h,uint frame,IntPtr brush,uint flags);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr bitmap);
    readonly Bitmap pixels;
    readonly Point at;
    CursorStamp(Bitmap pixels,Point at) { this.pixels=pixels; this.at=at; }
    internal struct State { internal IntPtr Handle; internal Point Position; }
    internal static State Current()
    {
        var info=new CursorInfo { Size=Marshal.SizeOf(typeof(CursorInfo)) };
        if(!GetCursorInfo(ref info) || (info.Flags&1)==0) return new State();
        return new State { Handle=info.Handle, Position=info.Position };
    }
    internal static CursorStamp Sample(Bitmap desktop,Rectangle bounds)
    {
        return Sample(desktop,bounds,Current());
    }
    internal static CursorStamp Sample(Bitmap desktop,Rectangle bounds,State cursor,bool requireWhole=false)
    {
        IconInfo icon;
        if(cursor.Handle==IntPtr.Zero || !GetIconInfo(cursor.Handle,out icon)) return null;
        try
        {
            var handle=icon.Color!=IntPtr.Zero ? icon.Color : icon.Mask;
            if(handle==IntPtr.Zero) return null;
            Size size;
            using(var bitmap=Image.FromHbitmap(handle)) size=bitmap.Size;
            if(icon.Color==IntPtr.Zero) size.Height/=2;
            var at=new Point(cursor.Position.X-icon.HotX-bounds.Left,cursor.Position.Y-icon.HotY-bounds.Top);
            var visible=Rectangle.Intersect(new Rectangle(at,size),new Rectangle(Point.Empty,desktop.Size));
            if(requireWhole && visible.Size!=size) return null;
            if(visible.IsEmpty || visible.Width<=0 || visible.Height<=0) return null;
            var patch=new Bitmap(visible.Width,visible.Height,PixelFormat.Format24bppRgb);
            try
            {
                using(var g=Graphics.FromImage(patch))
                {
                    g.DrawImage(desktop,new Rectangle(Point.Empty,patch.Size),visible,GraphicsUnit.Pixel);
                    var dc=g.GetHdc();
                    bool ok;
                    try { ok=DrawIconEx(dc,at.X-visible.X,at.Y-visible.Y,cursor.Handle,size.Width,size.Height,0,IntPtr.Zero,3); }
                    finally { g.ReleaseHdc(dc); }
                    if(!ok) return null;
                }
                var stamp=new CursorStamp(patch,visible.Location);
                patch=null;
                return stamp;
            }
            finally { if(patch!=null) patch.Dispose(); }
        }
        finally
        {
            if(icon.Color!=IntPtr.Zero) DeleteObject(icon.Color);
            if(icon.Mask!=IntPtr.Zero) DeleteObject(icon.Mask);
        }
    }
    internal void Draw(Bitmap target)
    {
        using(var g=Graphics.FromImage(target)) g.DrawImageUnscaled(pixels,at);
    }
    internal Bitmap Composite(Bitmap desktop)
    {
        var result=(Bitmap)desktop.Clone();
        try { using(var g=Graphics.FromImage(result)) g.DrawImageUnscaled(pixels,at); return result; }
        catch { result.Dispose(); throw; }
    }
    public void Dispose() { pixels.Dispose(); }
}

internal partial class Selector
{
    [DllImport("dwmapi")] static extern int DwmFlush();
    Bitmap cleanFrame;
    CursorStamp cursorStamp;
    bool ownsCleanFrame,includeCursor,liveView,toolbarHidden;
    ToolStripMenuItem cursorItem;

    internal void ShowCapturedCursor(bool value)
    {
        var next=value && cursorStamp!=null ? cursorStamp.Composite(cleanFrame) : cleanFrame;
        var old=frame;
        frame=next;
        includeCursor=value;
        if(overlayInk!=null) overlayInk.Before=frame;
        if(old!=cleanFrame) old.Dispose();
        Invalidate(true);
    }
    void BuildRefreshButton()
    {
        bool mouseDown=false;
        var refreshButton=AddToolbarButton("refreshFrame","\uE72C","刷新（F5）",()=>{
            if(!mouseDown) { BeginLiveView(); FinishLiveView(true); }
        });
        refreshButton.MouseDown+=(s,e)=>{
            if(e.Button!=MouseButtons.Left) return;
            mouseDown=true;
            BeginLiveView();
        };
        refreshButton.MouseUp+=(s,e)=>{
            if(e.Button!=MouseButtons.Left) return;
            mouseDown=false;
            FinishLiveView(true);
        };
        refreshButton.MouseCaptureChanged+=(s,e)=>{
            if(mouseDown && !refreshButton.Capture && Control.MouseButtons!=MouseButtons.None)
            { mouseDown=false; FinishLiveView(false); }
        };
    }
    void BeginLiveView()
    {
        if(liveView || previous!=null || dragging || grip!=Grip.None || (inkCanvas!=null && inkCanvas.Capture)) return;
        liveView=true;
        ClearToolbarTip();
        Opacity=0;
        DwmFlush();
    }
    void ResampleDesktop()
    {
        DwmFlush();
        if(!SystemInformation.VirtualScreen.Contains(desktop))
            throw new InvalidOperationException("屏幕布局已变化，请重新截图。");
        var next=Desktop.Grab(desktop);
        CursorStamp stamp=null;
        Bitmap composed;
        try
        {
            stamp=CursorStamp.Sample(next,desktop);
            composed=includeCursor && stamp!=null ? stamp.Composite(next) : next;
        }
        catch
        {
            if(stamp!=null) stamp.Dispose();
            next.Dispose();
            throw;
        }
        DisposeCaptureFrames();
        cleanFrame=next;
        cursorStamp=stamp;
        frame=composed;
        ownsCleanFrame=true;
        if(overlayInk!=null) overlayInk.Before=frame;
        CollectWindows();
    }
    void FinishLiveView(bool sample)
    {
        if(!liveView) return;
        liveView=false;
        Exception failure=null;
        try { if(sample) ResampleDesktop(); }
        catch(Exception ex) { failure=ex; }
        finally { Opacity=1; Invalidate(true); }
        if(failure!=null) JadeDialog.Show(this,failure.Message,"刷新截图");
    }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if(e.KeyCode==Keys.F5 && liveView) { FinishLiveView(true); e.Handled=true; }
        base.OnKeyUp(e);
    }
    protected override void OnDeactivate(EventArgs e)
    {
        if(liveView) FinishLiveView(false);
        base.OnDeactivate(e);
    }
    void DisposeCaptureFrames()
    {
        if(frame!=cleanFrame) frame.Dispose();
        if(ownsCleanFrame) cleanFrame.Dispose();
        if(cursorStamp!=null) cursorStamp.Dispose();
        frame=cleanFrame=null; cursorStamp=null; ownsCleanFrame=false;
    }
}
