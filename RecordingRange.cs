using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class RecordingRange : Control
{
    enum Grip
    {
        Cursor,
        Start,
        End
    }
    readonly int maximum;
    int position;
    Grip drag;
    public int First { get; private set; }
    public int Last { get; private set; }
    public event EventHandler Changed;
    public RecordingRange(int frames)
    {
        maximum = Last = frames - 1;
        DoubleBuffered = true;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "预览帧与保留范围";
        Cursor = Cursors.Hand;
        BackColor = Aurora.Night;
    }
    public int Value
    {
        get {
            return position;
        }
        set {
            int next = Math.Max(0, Math.Min(maximum, value));
            if (next == position)
                return;
            position = next;
            Notify();
        }
    }
    public void SelectRange(int start, int end)
    {
        First = Math.Max(0, Math.Min(maximum, start));
        Last = Math.Max(First, Math.Min(maximum, end));
        Notify();
    }
    void Notify()
    {
        Invalidate();
        if (Changed != null)
            Changed(this, EventArgs.Empty);
    }
    int Span
    {
        get {
            return Math.Max(1, Width - 22);
        }
    }
    int X(int frame)
    {
        return 11 + (int)Math.Round(frame / (double)Math.Max(1, maximum) * Span);
    }
    void Seek(int x)
    {
        int f = (int)Math.Round(Math.Min(1, Math.Max(0, (x - 11) / (double)Span)) * maximum);
        if (drag == Grip.Start)
        {
            position = First = Math.Min(Last, f);
            Notify();
        }
        else if (drag == Grip.End)
        {
            position = Last = Math.Max(First, f);
            Notify();
        }
        else
            Value = f;
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        Focus();
        int a = Math.Abs(e.X - X(First)), b = Math.Abs(e.X - X(Last));
        drag = e.Y > Height / 2 + 2 && Math.Min(a, b) <= 9
                   ? (a < b || (a == b && e.X < X(First)) ? Grip.Start : Grip.End)
                   : Grip.Cursor;
        Capture = true;
        Seek(e.X);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Capture)
            Seek(e.X);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (Capture)
        {
            Seek(e.X);
            Capture = false;
        }
    }
    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || k == Keys.Home || k == Keys.End || k == Keys.PageUp ||
               k == Keys.PageDown || base.IsInputKey(k);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
        case Keys.Left:
            Value--;
            break;
        case Keys.Right:
            Value++;
            break;
        case Keys.Home:
            Value = 0;
            break;
        case Keys.End:
            Value = maximum;
            break;
        case Keys.PageUp:
            Value -= RecordingSession.Fps;
            break;
        case Keys.PageDown:
            Value += RecordingSession.Fps;
            break;
        default:
            base.OnKeyDown(e);
            return;
        }
        e.Handled = true;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = Height / 2, a = X(First), b = X(Last);
        using (var track = new Pen(Color.FromArgb(52, 83, 79), 5))
        {
            track.StartCap = track.EndCap = LineCap.Round;
            g.DrawLine(track, 11, y, 11 + Span, y);
        }
        using (var fill = new Pen(Aurora.Mint, 5))
        {
            fill.StartCap = fill.EndCap = LineCap.Round;
            g.DrawLine(fill, a, y, b, y);
        }
        using (var mint = new SolidBrush(Aurora.Mint))
        {
            g.FillRectangle(mint, a - 2, y + 3, 4, 8);
            g.FillRectangle(mint, b - 2, y + 3, 4, 8);
        }
        g.FillEllipse(Brushes.White, X(position) - 6, y - 6, 12, 12);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, ClientRectangle);
    }
}
