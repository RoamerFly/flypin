using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// A premultiplied surface lets gdigrab see the same strokes as the user without
// freezing or copying the desktop underneath. All GDI objects belong to the UI thread.
internal sealed class RecordingInkSurface : CapturePrivateForm
{
    const int Layered=0x80000, Transparent=0x20, NoActivate=0x08000000;
    [StructLayout(LayoutKind.Sequential)]
    struct DibHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Depth;
        public uint Compression, Bytes;
        public int XResolution, YResolution;
        public uint Colors, Important;
    }
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("gdi32",SetLastError=true)] static extern IntPtr CreateCompatibleDC(IntPtr screen);
    [DllImport("gdi32",SetLastError=true)] static extern IntPtr CreateDIBSection(IntPtr dc,ref DibHeader header,uint usage,out IntPtr bits,IntPtr section,uint offset);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32",SetLastError=true)] static extern bool UpdateLayeredWindow(IntPtr h,IntPtr dest,ref Point at,ref Size size,IntPtr source,ref Point origin,uint key,ref Blend blend,uint flags);
    [DllImport("user32")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32")] static extern int SetWindowLong(IntPtr h,int index,int value);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);

    readonly Rectangle area;
    readonly Preferences prefs;
    readonly Timer paintTimer=new Timer { Interval=16 };
    readonly Timer cueTimer = new Timer { Interval = 16 };
    readonly RecordingCues cues = new RecordingCues();
    readonly List<Point> stroke=new List<Point>();
    Review marks=new Review();
    string tool="";
    Mark draft;
    Bitmap pixels;
    IntPtr dc, dib, previous;
    Form bar;
    internal Color InkColor;
    internal int WidthOverride;
    internal event Action Changed;
    internal bool CanUndo { get { return marks.CanUndo; } }
    internal bool CanRedo { get { return marks.CanRedo; } }
    internal bool HasMarks { get { return marks.Info.Marks.Count!=0; } }
    internal string Tool { get { return tool; } }
    internal RecordingInkSurface(Rectangle area,Preferences prefs)
    {
        this.area=area;
        this.prefs=prefs;
        InkColor=Color.FromArgb(prefs.InkArgb);
        Name="recordingInkSurface";
        Text="录制标注";
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;
        TopMost=true;
        Bounds=area;
        Cursor=Cursors.Cross;
        paintTimer.Tick+=(s,e)=>{ paintTimer.Stop(); Present(); };
        cueTimer.Tick += (s,e) => { if (cues.Sample(area)) RefreshLayer(); };
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var p=base.CreateParams; p.ExStyle|=Layered|NoActivate; if(tool.Length==0) p.ExStyle|=Transparent; return p; }
    }
    void PreparePixels()
    {
        if(pixels!=null) return;
        dc=CreateCompatibleDC(IntPtr.Zero);
        if(dc==IntPtr.Zero) throw new Win32Exception();
        var header=new DibHeader {Size=(uint)Marshal.SizeOf(typeof(DibHeader)),Width=area.Width, Height=-area.Height,Planes=1,Depth=32};
        IntPtr bits;
        dib=CreateDIBSection(dc,ref header,0,out bits,IntPtr.Zero,0);
        if(dib==IntPtr.Zero) throw new Win32Exception();
        previous=SelectObject(dc,dib);
        pixels=new Bitmap(area.Width,area.Height,checked(area.Width*4),PixelFormat.Format32bppPArgb,bits);
    }
    internal void SelectTool(string next,Form controller)
    {
        bar=controller;
        CancelDraft();
        tool=next;
        RefreshLayer();
    }
    internal void SetInputCues(bool enabled, Form controller)
    {
        bar = controller;
        cueTimer.Stop();
        cues.Clear();
        if (enabled)
        {
            cues.Prime();
            cueTimer.Start();
        }
        RefreshLayer();
    }
    void RefreshLayer()
    {
        if(tool.Length==0 && !HasMarks && !cues.Active) { Hide(); return; }
        PreparePixels();
        if(!Visible) Show();
        int style=GetWindowLong(Handle,-20);
        SetWindowLong(Handle,-20,tool.Length==0 ? style|Transparent : style&~Transparent);
        SetWindowPos(Handle,bar.Handle,0,0,0,0,0x13); // Keep the controller accessible on full-screen recordings.
        Present();
    }
    void Present()
    {
        if(!Visible || pixels==null) return;
        using(var g=Graphics.FromImage(pixels))
        {
            // Alpha zero passes mouse input through layered windows. One alpha unit
            // keeps the otherwise empty drawing surface hit-testable in drawing mode.
            g.Clear(tool.Length==0 ? Color.Transparent : Color.FromArgb(1,0,0,0));
            if(draft!=null && draft.Kind=="pen") draft.Stroke=stroke.ToArray();
            marks.DrawMarkPreview(g,null,null,draft,null,true);
            cues.Paint(g, area.Size, Font);
        }
        var origin=Point.Empty;
        var at=area.Location;
        var size=area.Size;
        var blend=new Blend {Alpha=255,Format=1};
        if(!UpdateLayeredWindow(Handle,IntPtr.Zero,ref at,ref size,dc,ref origin,0,ref blend,2)) throw new Win32Exception();
    }
    Point Limit(Point p)
    {
        return new Point(Math.Max(0,Math.Min(area.Width-1,p.X)),Math.Max(0,Math.Min(area.Height-1,p.Y)));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left || tool.Length==0) return;
        var p=Limit(e.Location);
        draft=new Mark {Kind=tool,A=p,B=p};
        prefs.StyleMark(draft);
        draft.ColorArgb=InkColor.ToArgb();
        if(WidthOverride>0) draft.Width=WidthOverride;
        if(tool=="number") { CommitDraft(); return; }
        stroke.Clear();
        if(tool=="pen") stroke.Add(p);
        Capture=true;
        paintTimer.Start();
    }
    void Extend(Point p)
    {
        draft.B=Limit(p);
        if(tool=="pen" && stroke[stroke.Count-1]!=draft.B) stroke.Add(draft.B);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(draft==null) return;
        Extend(e.Location);
        paintTimer.Start();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(draft==null || e.Button!=MouseButtons.Left) return;
        Extend(e.Location);
        CommitDraft();
    }
    void CommitDraft()
    {
        var mark=draft;
        if(mark.Kind=="pen") mark.Stroke=stroke.ToArray();
        CancelDraft();
        if(mark.A!=mark.B || mark.Kind=="number" || mark.Kind=="pen") marks.EditMarks(marks.Info.Marks.Count,0,mark);
        Updated();
    }
    void CancelDraft()
    {
        draft=null;
        stroke.Clear();
        if(Capture) Capture=false;
        paintTimer.Stop();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if(!Capture && draft!=null) { CancelDraft(); Present(); }
    }
    void Updated()
    {
        if(tool.Length==0 && !HasMarks && !cues.Active) Hide();
        else if(!Visible && bar!=null) SelectTool(tool,bar);
        else Present();
        if(Changed!=null) Changed();
    }
    internal void Undo() { CancelDraft(); marks.UndoMark(); Updated(); }
    internal void Redo() { CancelDraft(); marks.RedoMark(); Updated(); }
    internal void Clear()
    {
        CancelDraft();
        if(HasMarks) marks.EditMarks(0,marks.Info.Marks.Count);
        Updated();
    }
    internal void Reset()
    {
        CancelDraft();
        marks.Dispose();
        marks=new Review();
        Updated();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            CancelDraft();
            paintTimer.Dispose();
            cueTimer.Dispose();
            marks.Dispose();
            if(pixels!=null) { pixels.Dispose(); pixels=null; }
            if(previous!=IntPtr.Zero) { SelectObject(dc,previous); previous=IntPtr.Zero; }
            if(dib!=IntPtr.Zero) { DeleteObject(dib); dib=IntPtr.Zero; }
            if(dc!=IntPtr.Zero) { DeleteDC(dc); dc=IntPtr.Zero; }
        }
        base.Dispose(disposing);
    }
}
