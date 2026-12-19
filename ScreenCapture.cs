using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int L, T, R, B;
    }
    [DllImport("user32")]
    internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")]
    static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32")]
    static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")]
    internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mod, uint key);
    [DllImport("user32")]
    internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
    [DllImport("user32")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")]
    static extern bool ScreenToClient(IntPtr window, ref Point location);
    [DllImport("user32")]
    static extern IntPtr ChildWindowFromPointEx(IntPtr parent, Point location, uint flags);

    internal static Rectangle ElementAt(IntPtr window, Point absolute)
    {
        Rectangle bounds = Bounds(window);
        for (int depth = 0; window != IntPtr.Zero && depth < 32; depth++)
        {
            Point local = absolute;
            if (!ScreenToClient(window, ref local))
                break;
            var child = ChildWindowFromPointEx(window, local, 1 | 4);
            if (child == IntPtr.Zero || child == window)
                break;
            var visible = Rectangle.Intersect(bounds, Bounds(child));
            if (visible.Width < 2 || visible.Height < 2 || !visible.Contains(absolute))
                break;
            bounds = visible;
            window = child;
        }
        return bounds;
    }
    internal static uint Dpi(IntPtr h)
    {
        try
        {
            return GetDpiForWindow(h);
        }
        catch (EntryPointNotFoundException)
        {
            return 96;
        }
    }
    internal static Rectangle Bounds(IntPtr h)
    {
        Rect r;
        return GetWindowRect(h, out r) ? Rectangle.FromLTRB(r.L, r.T, r.R, r.B) : Rectangle.Empty;
    }
    internal static IntPtr At(Point p)
    {
        return GetAncestor(WindowFromPoint(p), 2);
    }
    internal static bool RegionVisible(Rectangle r,long window)
    {
        if (window==0) return true;
        int dx=Math.Min(16,r.Width/3),dy=Math.Min(16,r.Height/3);
        foreach(var p in new[]{Center(r),new Point(r.Left+dx,r.Top+dy),new Point(r.Right-1-dx,r.Top+dy),
            new Point(r.Left+dx,r.Bottom-1-dy),new Point(r.Right-1-dx,r.Bottom-1-dy)})
            if (At(p).ToInt64()!=window) return false;
        return true;
    }
    internal static string ClassName(IntPtr h)
    {
        var s = new StringBuilder(256);
        GetClassName(h, s, 256);
        return s.ToString();
    }
    internal static long ProcessEpoch(int pid)
    {
        try
        {
            using (var p = Process.GetProcessById(pid)) return p.StartTime.ToUniversalTime().Ticks;
        }
        catch
        {
            return 0;
        }
    }
    internal static Bitmap Grab(Rectangle r)
    {
        var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            return b;
        }
        catch
        {
            b.Dispose();
            throw;
        }
    }
    internal static Point Center(Rectangle r)
    {
        return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
    }
    internal static Rectangle Between(Point a, Point b)
    {
        return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }
    internal static bool VisibleArea(Rectangle area)
    {
        using (var missing = new Region(area))
        {
            foreach (var screen in Screen.AllScreens)
                missing.Exclude(screen.Bounds);
            using (var matrix = new System.Drawing.Drawing2D.Matrix()) return missing.GetRegionScans(matrix).Length ==
                0;
        }
    }
}

public class Anchor
{
    public Rectangle Area, Window;
    public long Handle, Epoch;
    public int ProcessId;
    public uint Dpi;
    public string ClassName;
    public static Anchor Create(Rectangle area, IntPtr h)
    {
        var a = new Anchor { Area = area };
        var win = Desktop.Bounds(h);
        if (h == IntPtr.Zero || !win.Contains(area))
            return a;
        a.Handle = h.ToInt64();
        a.Window = win;
        a.ClassName = Desktop.ClassName(h);
        a.Dpi = Desktop.Dpi(h);
        Desktop.GetWindowThreadProcessId(h, out a.ProcessId);
        a.Epoch = Desktop.ProcessEpoch(a.ProcessId);
        return a;
    }
    public Rectangle Resolve()
    {
        if (Handle == 0)
        {
            if (!Desktop.VisibleArea(Area))
                throw new InvalidOperationException("选区已离开屏幕，请重新框选。");
            return Area;
        }
        var h = new IntPtr(Handle);
        int pid;
        Desktop.GetWindowThreadProcessId(h, out pid);
        if (pid != ProcessId || Epoch == 0 || Desktop.ProcessEpoch(pid) != Epoch || Desktop.ClassName(h) != ClassName ||
            !Desktop.IsWindowVisible(h) || Desktop.IsIconic(h))
            throw new InvalidOperationException("原窗口已关闭、隐藏或最小化。请恢复窗口，或重新截图设为基准。");
        var w = Desktop.Bounds(h);
        if (w.Size != Window.Size || Desktop.Dpi(h) != Dpi)
            throw new InvalidOperationException("窗口尺寸或缩放已变化，请重新框选并设为基准。");
        var r = Area;
        r.Offset(w.X - Window.X, w.Y - Window.Y);
        if (!Desktop.VisibleArea(r))
            throw new InvalidOperationException("选区超出屏幕，请移动原窗口后再试。");
        return r;
    }
}

internal partial class Selector : CapturePrivateForm
{
    Bitmap frame;
    readonly Rectangle desktop;
    readonly Anchor previous;
    Point start, current;
    bool dragging;
    public Rectangle Result;
    public IntPtr Target;
    int mode;
    bool elements, magnifier;
    internal bool DetectElements { get { return elements; } set { elements = value; } }
    readonly System.Collections.Generic.List<Point> path = new System.Collections.Generic.List<Point>();
    readonly System.Collections.Generic.List<Rectangle> blocks = new System.Collections.Generic.List<Rectangle>();
    static readonly string[] ModeNames = { "矩形 / 窗口", "椭圆", "自由选区", "多边形", "多区域 / 多窗口" };
    public bool Masked
    {
        get {
            return mode != 0;
        }
    }
    public Bitmap Cut()
    {
        return Crop(true);
    }
    Bitmap Crop(bool includeInk)
    {
        var r = Result;
        r.Offset(-desktop.X, -desktop.Y);
        if (!Masked && !(includeInk && HasInk))
            return frame.Clone(r, PixelFormat.Format32bppArgb);
        var image = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(image)) using (var mask = Shape(r))
        {
            g.TranslateTransform(-r.X, -r.Y);
            g.SetClip(mask);
            if (includeInk && HasInk)
            {
                overlayInk.DrawSource(g,frame,new Rectangle(Point.Empty,frame.Size));
                using (var sourceMask = Masked ? new Region(mask) : null)
                    overlayInk.DrawMarks(g,frame,sampleBounds:r,sourceMask:sourceMask);
            }
            else g.DrawImageUnscaled(frame, 0, 0);
        }
        return image;
    }
    void FinishPath()
    {
        Rectangle r = Rectangle.Empty;
        if (mode == 4)
        {
            foreach (var block in blocks)
                r = r.IsEmpty ? block : Rectangle.Union(r, block);
        }
        else
        {
            if (path.Count < 3)
                return;
            using (var shape = new System.Drawing.Drawing2D.GraphicsPath())
            {
                shape.AddPolygon(path.ToArray());
                r = Rectangle.Ceiling(shape.GetBounds());
            }
        }
        r = Rectangle.Intersect(r, ClientRectangle);
        if (r.Width < 2 || r.Height < 2)
            return;
        Stage(r);
    }
    // Enumerate visible windows before the overlay takes focus.
    internal delegate bool EnumCallback(IntPtr h, IntPtr p);
    [DllImport("user32")]
    static extern bool EnumWindows(EnumCallback callback, IntPtr p);
    [DllImport("dwmapi")]
    static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    readonly System.Collections.Generic.List<IntPtr> windows = new System.Collections.Generic.List<IntPtr>();
    IntPtr Find(Point point)
    {
        Point absolute = new Point(desktop.X + point.X, desktop.Y + point.Y);
        foreach (var h in windows)
            if (Desktop.Bounds(h).Contains(absolute))
                return h;
        return IntPtr.Zero;
    }
    public Selector(Bitmap image, Rectangle bounds, Anchor previousAnchor = null, bool immediate = false,
                    CaptureAction primary = CaptureAction.Edit)
        : this(image,bounds,previousAnchor,immediate,primary,CursorStamp.Current()) { }
    internal Selector(Bitmap image,Rectangle bounds,Anchor previousAnchor,bool immediate,CaptureAction primary,CursorStamp.State cursor)
    {
        cleanFrame = frame = image;
        desktop = bounds;
        previous = previousAnchor;
        if(previous==null) cursorStamp=CursorStamp.Sample(image,bounds,cursor);
        this.immediate = immediate;
        this.primary = primary;
        Text = "FlyPin · 截图选区";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = bounds;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        Font = AuroraWindow.UiFont;
        CollectWindows();
        if(previous==null) InitializeGuides();
        KeyDown += (s, e) =>
        {
            if(Browsing) return;
            if (!selected.IsEmpty)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    Complete(primary);
                    e.SuppressKeyPress = true;
                }
                else if (e.Control && e.KeyCode == Keys.C)
                {
                    Complete(CaptureAction.Copy);
                    e.SuppressKeyPress = true;
                }
                return;
            }
            if (previous != null)
                return;
            if (e.Control && e.KeyCode == Keys.A)
            {
                mode = 0;
                Stage(ClientRectangle);
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.F2)
            {
                elements = !elements;
                Invalidate();
                return;
            }
            if (e.KeyCode == Keys.Tab)
            {
                mode = (mode + 1) % ModeNames.Length;
                dragging = false;
                Capture = false;
                path.Clear();
                blocks.Clear();
                e.SuppressKeyPress = true;
                Invalidate();
            }
            if (e.KeyCode == Keys.Enter && (mode == 3 || mode == 4))
                FinishPath();
            if (e.KeyCode == Keys.Back)
            {
                if (path.Count > 0)
                    path.RemoveAt(path.Count - 1);
                if (blocks.Count > 0)
                    blocks.RemoveAt(blocks.Count - 1);
                Invalidate();
            }
            if (e.KeyCode == Keys.C)
            {
                var p = PointToClient(Cursor.Position);
                if (ClientRectangle.Contains(p))
                {
                    var color = frame.GetPixel(p.X, p.Y);
                    Clipboard.SetText(string.Format(e.Shift ? "rgb({0}, {1}, {2})" : "#{0:X2}{1:X2}{2:X2}", color.R,
                                                    color.G, color.B));
                    FinishSelection(DialogResult.Cancel);
                }
            }
        };
    }
    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    static extern int WindowStyle(IntPtr hwnd, int index);
    static bool ClickThroughSurface(IntPtr hwnd)
    {
        const int transparent = 0x20, layered = 0x80000, noActivate = 0x08000000;
        int style = WindowStyle(hwnd, -20);
        return (style & transparent) != 0 && (style & (layered | noActivate)) != 0;
    }
    void CollectWindows()
    {
        var own=IsHandleCreated ? Handle : IntPtr.Zero;
        windows.Clear();
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            int cloaked;
            // A transparent pointer overlay can cover the entire monitor but is not the scroll target.
            if (h!=own && Desktop.IsWindowVisible(h) && !Desktop.IsIconic(h) && !ClickThroughSurface(h) &&
                (DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0 || cloaked == 0))
                windows.Add(h);
            return true;
        }, IntPtr.Zero);
    }
    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Tab || base.IsInputKey(k);
    }
    Rectangle Hover()
    {
        var h = Find(current);
        var win = Desktop.Bounds(h);
        if (elements && previous == null)
            win = ElementBounds(h, new Point(desktop.X + current.X, desktop.Y + current.Y));
        var r = Rectangle.Intersect(desktop, win);
        if (previous != null)
        {
            if (previous.Handle == 0)
            {
                r = new Rectangle(new Point(desktop.X + current.X, desktop.Y + current.Y), previous.Area.Size);
            }
            else
            {
                if (h == IntPtr.Zero || win.Size != previous.Window.Size || Desktop.Dpi(h) != previous.Dpi)
                    return Rectangle.Empty;
                r = previous.Area;
                r.Offset(win.X - previous.Window.X, win.Y - previous.Window.Y);
            }
            if (!Desktop.VisibleArea(r))
                return Rectangle.Empty;
        }
        r.Offset(-desktop.X, -desktop.Y);
        return r;
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Middle) return;
        if(Browsing) return;
        if (e.Button != MouseButtons.Left)
        {
            FinishSelection(DialogResult.Cancel);
            return;
        }
        if (!selected.IsEmpty)
        {
            grip = Hit(e.Location);
            if (grip != Grip.None)
            {
                start = e.Location;
                original = selected;
                Capture = true;
                toolbar.Hide();
                if (inkCanvas != null) inkCanvas.Hide();
                return;
            }
            if (HasInk) return;
            selected = Rectangle.Empty;
            ResetOverlayInk();
            toolbar.Hide();
            path.Clear();
            blocks.Clear();
        }
        start = current = e.Location;
        if (mode == 3)
        {
            path.Add(current);
            Invalidate();
            return;
        }
        if (mode == 2)
        {
            path.Clear();
            path.Add(current);
        }
        dragging = true;
        Capture = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(Browsing) return;
        current = e.Location;
        if (!selected.IsEmpty)
        {
            if (grip != Grip.None)
                Adjust(e.Location);
            Cursor = GripCursor(grip == Grip.None ? Hit(e.Location) : grip);
            return;
        }
        Cursor = Cursors.Cross;
        if (mode == 2 && dragging && path[path.Count - 1] != current)
            path.Add(current);
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Middle)
        {
            SelectionClick(InkPreferences.CaptureMiddleClick, e.Location);
            return;
        }
        if(Browsing) return;
        if (grip != Grip.None)
        {
            Adjust(e.Location);
            grip = Grip.None;
            Capture = false;
            if (CurrentInkTool.Length != 0) inkCanvas.Show();
            PlaceToolbar();
            Invalidate();
            return;
        }
        if (!dragging)
            return;
        Capture = false;
        current = e.Location;
        if (mode == 2)
        {
            path.Add(current);
            FinishPath();
            return;
        }
        var r = Desktop.Between(start, current);
        if (previous != null || (r.Width < 4 && r.Height < 4))
            r = Hover();
        r = Rectangle.Intersect(ClientRectangle, r);
        if (r.Width < 2 || r.Height < 2)
        {
            dragging = false;
            Invalidate();
            return;
        }
        if (mode == 4)
        {
            blocks.Add(r);
            dragging = false;
            Invalidate();
            return;
        }
        Stage(r);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left)
            SelectionClick(InkPreferences.CaptureDoubleClick, e.Location);
    }

    void SelectionClick(SelectionMouseAction action, Point point)
    {
        if (action == SelectionMouseAction.None || previous != null || dragging || liveView ||
            CurrentInkTool.Length != 0 || (!Browsing && !selected.Contains(point)))
            return;
        if (grip != Grip.None)
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
        switch (action)
        {
            case SelectionMouseAction.Copy: Complete(CaptureAction.Copy); break;
            case SelectionMouseAction.Pin: Complete(CaptureAction.Pin); break;
            case SelectionMouseAction.Save: Complete(CaptureAction.Save); break;
            case SelectionMouseAction.Recognize: Complete(CaptureAction.CopyText); break;
            case SelectionMouseAction.QuickSave: Complete(CaptureAction.QuickSave); break;
            case SelectionMouseAction.Cancel: FinishSelection(DialogResult.Cancel); break;
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(frame, 0, 0);
        if(Browsing)
        {
            using(var dim=new SolidBrush(Color.FromArgb(160,Aurora.Night))) g.FillRectangle(dim,ClientRectangle);
            return;
        }
        var r = dragging && previous == null ? Desktop.Between(start, current) : Hover();
        using (var shade = new SolidBrush(Color.FromArgb(90, 18, 25, 30))) g.FillRectangle(shade, ClientRectangle);
        if (!selected.IsEmpty)
        {
            PaintSelection(g);
            PaintGuides(g,selected);
            PaintKeyGuide(g);
            return;
        }
        if ((mode == 2 || mode == 3) && path.Count > 0)
        {
            using (var pen = new Pen(Aurora.Mint, 2))
            {
                if (path.Count > 1)
                    g.DrawLines(pen, path.ToArray());
                g.DrawLine(pen, path[path.Count - 1], current);
            }
        }
        else if (r.Width > 0 && r.Height > 0)
        {
            g.DrawImage(frame, r, r, GraphicsUnit.Pixel);
            using (var pen = new Pen(Aurora.Mint, 2))
            {
                if (mode == 1)
                    g.DrawEllipse(pen, r);
                else
                    g.DrawRectangle(pen, r);
            }
        }
        foreach (var b in blocks)
        {
            g.DrawImage(frame, b, b, GraphicsUnit.Pixel);
            using (var pen = new Pen(Aurora.Mint)) g.DrawRectangle(pen,b);
        }
        var hint = previous == null       ? "拖动框选   ·   单击选窗口   ·   Esc 取消"
                   : previous.Handle == 0 ? "点击新选区左上角   ·   Esc 取消"
                                          : "点击同尺寸窗口以复拍   ·   Esc 取消";
        var mouse = PointToClient(Cursor.Position);
        if (previous == null)
        {
            var rgb = ClientRectangle.Contains(mouse) ? frame.GetPixel(mouse.X, mouse.Y) : Color.Black;
            hint = ModeNames[mode] + (elements ? " · 元素吸附" : "") +
                   (mode == 3 || mode == 4 ? "  · Enter 完成" : "") + "  ·  #" +
                   (rgb.ToArgb() & 0xffffff).ToString("X6");
        }
        PaintGuides(g,r);
        int tipWidth = Math.Min(Width, TextRenderer.MeasureText(hint, Font).Width + 16);
        PaintKeyGuide(g);
        var pos = new Point(Math.Max(0, Math.Min(Width - tipWidth, mouse.X + 14)),
                            Math.Max(0, Math.Min(Height - 34, mouse.Y + 22)));
        using (var shape = Aurora.Rounded(new RectangleF(pos.X+.5f,pos.Y+.5f,tipWidth-1,28),8))
        using (var fill = new SolidBrush(Aurora.Night))
        using (var edge = new Pen(Aurora.Edge))
        {
            g.FillPath(fill,shape);
            g.DrawPath(edge,shape);
        }
        TextRenderer.DrawText(g, hint, Font, new Rectangle(pos.X + 5, pos.Y, tipWidth - 5, 29), Aurora.Light,
                              TextFormatFlags.VerticalCenter);
    }
}
