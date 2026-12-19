using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// All rectangles are physical desktop coordinates. The selected monitor gets first choice.
internal static class LongCaptureLayout
{
    const int Gap = 10;

    internal static Point Toolbar(Rectangle selection, Size size, Rectangle work)
    {
        return Find(selection, size, work, Rectangle.Empty, false) ??
            Fit(selection.Right - size.Width, work.Bottom - size.Height - Gap, size, work);
    }

    internal static Point? Preview(Rectangle selection, Size size, Rectangle work, Rectangle toolbar)
    {
        var position = Find(selection, size, work, toolbar, true);
        if (position.HasValue) return position;
        foreach (var screen in Screen.AllScreens)
        {
            var other = screen.WorkingArea;
            if (other == work || size.Width > other.Width || size.Height > other.Height)
                continue;
            position = Find(selection, size, other, toolbar, true);
            if (position.HasValue) return position;
        }
        return null;
    }

    internal static Point PreviewFallback(Size size, Rectangle work, Rectangle toolbar)
    {
        var points = new[] { Fit(work.Right - size.Width - Gap, work.Top + Gap, size, work),
                              Fit(work.Left + Gap, work.Top + Gap, size, work),
                              Fit(work.Right - size.Width - Gap, work.Bottom - size.Height - Gap, size, work),
                              Fit(work.Left + Gap, work.Bottom - size.Height - Gap, size, work) };
        return points.OrderBy(point =>
        {
            var overlap = Rectangle.Intersect(new Rectangle(point, size), toolbar);
            return overlap.Width * overlap.Height;
        }).First();
    }

    static Point? Find(Rectangle area, Size size, Rectangle work, Rectangle blocked, bool preferSide)
    {
        if (size.Width > work.Width || size.Height > work.Height) return null;
        var vertical = new[] { new Point(area.Right - size.Width, area.Bottom + Gap),
                               new Point(area.Right - size.Width, area.Top - size.Height - Gap) };
        var sides = new[] { new Point(area.Right + Gap, preferSide ? area.Bottom - size.Height : area.Top),
                            new Point(area.Left - size.Width - Gap, preferSide ? area.Bottom - size.Height : area.Top) };
        var corners = new[] { new Point(work.Left + Gap, work.Top + Gap),
                              new Point(work.Right - size.Width - Gap, work.Top + Gap),
                              new Point(work.Left + Gap, work.Bottom - size.Height - Gap),
                              new Point(work.Right - size.Width - Gap, work.Bottom - size.Height - Gap) };
        var candidates = (preferSide ? sides.Concat(vertical) : vertical.Concat(sides)).Concat(corners);
        foreach (var corner in candidates)
        {
            var point = Fit(corner.X, corner.Y, size, work);
            var candidate = new Rectangle(point, size);
            if (!candidate.IntersectsWith(area) && !candidate.IntersectsWith(blocked))
                return point;
        }
        return null;
    }

    static Point Fit(int x, int y, Size size, Rectangle work)
    {
        return new Point(Math.Max(work.Left, Math.Min(work.Right - size.Width, x)),
                         Math.Max(work.Top, Math.Min(work.Bottom - size.Height, y)));
    }
}

// The hole is a real window region. Input and screen reads go straight to the document.
internal sealed class LongCaptureShade : CapturePrivateForm
{
    Rectangle selection;
    const int ClickThrough = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;

    internal LongCaptureShade()
    {
        Name = "longCaptureShade";
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        Opacity = .47;
        BackColor = Color.FromArgb(8, 19, 23);
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= ClickThrough | NoActivate | ToolWindow; return p; }
    }

    internal void Follow(Rectangle area)
    {
        if (area == selection) return;
        selection = area;
        var bounds = SystemInformation.VirtualScreen;
        var visible = new Region(new Rectangle(Point.Empty, bounds.Size));
        visible.Exclude(new Rectangle(area.X - bounds.X, area.Y - bounds.Y, area.Width, area.Height));
        Bounds = bounds;
        var old = Region;
        Region = visible;
        if (old != null) old.Dispose();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var frame = selection;
        frame.Offset(-Left, -Top);
        frame.Inflate(2, 2);
        using (var pen = new Pen(Color.FromArgb(137, 255, 218), 4))
            e.Graphics.DrawRectangle(pen, frame);
    }
}

internal sealed class LongCapturePanel : AuroraWindow
{
    readonly bool passive;

    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    internal LongCapturePanel(string title, bool passive = false)
    {
        this.passive = passive;
        Text = title;
        Compact = true;
        TopMost = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
    }

    protected override bool ShowWithoutActivation { get { return passive; } }
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x80;
            if (passive) p.ExStyle |= 0x08000000;
            return p;
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 2 || Height < 2) return;
        using (var shape = Aurora.Rounded(ClientRectangle, 12))
        {
            var old = Region;
            Region = new Region(shape);
            if (old != null) old.Dispose();
        }
    }

    const int CancelHotkey = 0x4c43;
    bool escapeRegistered;

    internal void EnableEscape(bool enabled)
    {
        if (passive || IsDisposed || enabled == escapeRegistered) return;
        if (enabled)
            escapeRegistered = Desktop.RegisterHotKey(Handle, CancelHotkey, 0x4000, (uint)Keys.Escape);
        else
        {
            Desktop.UnregisterHotKey(Handle, CancelHotkey);
            escapeRegistered = false;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == CancelHotkey)
        {
            if (Enabled && Visible) BeginInvoke((Action)Close);
            return;
        }
        base.WndProc(ref message);
    }

    internal void StartDrag()
    {
        ReleaseCapture();
        SendMessage(Handle, 0xa1, (IntPtr)2, IntPtr.Zero);
    }
}

internal sealed class LongPreviewImage : PictureBox
{
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image == null || ClientSize.IsEmpty) return;
        double scale = Math.Min(ClientSize.Width / (double)Image.Width, ClientSize.Height / (double)Image.Height);
        var size = new Size(Math.Max(1, (int)(Image.Width * scale)), Math.Max(1, (int)(Image.Height * scale)));
        var position = new Point((ClientSize.Width - size.Width) / 2, 0);
        e.Graphics.DrawImage(Image, new Rectangle(position, size));
    }
}
