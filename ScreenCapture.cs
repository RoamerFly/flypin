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
                throw new Exception("选区已离开屏幕，请重新框选。");
            return Area;
        }
        var h = new IntPtr(Handle);
        int pid;
        Desktop.GetWindowThreadProcessId(h, out pid);
        if (pid != ProcessId || Epoch == 0 || Desktop.ProcessEpoch(pid) != Epoch || Desktop.ClassName(h) != ClassName ||
            !Desktop.IsWindowVisible(h) || Desktop.IsIconic(h))
            throw new Exception("原窗口已关闭、隐藏或最小化。请恢复窗口，或重新截图设为基准。");
        var w = Desktop.Bounds(h);
        if (w.Size != Window.Size || Desktop.Dpi(h) != Dpi)
            throw new Exception("窗口尺寸或缩放已变化，请重新框选并设为基准。");
        var r = Area;
        r.Offset(w.X - Window.X, w.Y - Window.Y);
        if (!Desktop.VisibleArea(r))
            throw new Exception("选区超出屏幕，请移动原窗口后再试。");
        return r;
    }
}

internal class Selector : Form
{
    readonly Bitmap frame;
    readonly Rectangle desktop;
    readonly Anchor previous;
    Point start, current;
    bool dragging;
    public Rectangle Result;
    public IntPtr Target;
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
    public Selector(Bitmap image, Rectangle bounds, Anchor previousAnchor = null)
    {
        frame = image;
        desktop = bounds;
        previous = previousAnchor;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = bounds;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            int cloaked;
            if (Desktop.IsWindowVisible(h) && !Desktop.IsIconic(h) &&
                (DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0 || cloaked == 0))
                windows.Add(h);
            return true;
        }, IntPtr.Zero);
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                DialogResult = DialogResult.Cancel;
        };
    }
    Rectangle Hover()
    {
        var h = Find(current);
        var win = Desktop.Bounds(h);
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
        if (e.Button != MouseButtons.Left)
        {
            DialogResult = DialogResult.Cancel;
            return;
        }
        start = current = e.Location;
        dragging = true;
        Capture = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        current = e.Location;
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!dragging)
            return;
        Capture = false;
        current = e.Location;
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
        Target = Find(previous != null ? current : Desktop.Center(r));
        r.Offset(desktop.X, desktop.Y);
        Result = r;
        DialogResult = DialogResult.OK;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(frame, 0, 0);
        var r = dragging && previous == null ? Desktop.Between(start, current) : Hover();
        using (var shade = new SolidBrush(Color.FromArgb(90, 18, 25, 30))) g.FillRectangle(shade, ClientRectangle);
        if (r.Width > 0 && r.Height > 0)
        {
            g.DrawImage(frame, r, r, GraphicsUnit.Pixel);
            using (var pen = new Pen(Color.Turquoise, 2)) g.DrawRectangle(pen, r);
        }
        var hint = previous == null       ? "拖动框选   ·   单击选窗口   ·   Esc 取消"
                   : previous.Handle == 0 ? "点击新选区左上角   ·   Esc 取消"
                                          : "点击同尺寸窗口以复拍   ·   Esc 取消";
        var mouse = PointToClient(Cursor.Position);
        var pos = new Point(Math.Max(0, Math.Min(Width - 255, mouse.X + 14)),
                            Math.Max(0, Math.Min(Height - 34, mouse.Y + 22)));
        g.FillRectangle(Brushes.Black, pos.X, pos.Y, 250, 29);
        TextRenderer.DrawText(g, hint, Font, new Rectangle(pos.X + 5, pos.Y, 245, 29), Color.White,
                              TextFormatFlags.VerticalCenter);
    }
}
