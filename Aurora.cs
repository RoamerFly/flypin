using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal static class Aurora
{
    internal static readonly Color Night = Color.FromArgb(7, 29, 32), Panel = Color.FromArgb(16, 46, 48),
                                   Light = Color.FromArgb(239, 250, 242), Mint = Color.FromArgb(124, 238, 192);
    internal static readonly Color Field = Color.FromArgb(18, 52, 54), Edge = Color.FromArgb(57, 99, 95),
                                   Muted = Color.FromArgb(157, 185, 178);
    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    internal static Color Mix(Color a, Color b, float t)
    {
        return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
    internal static void Cover(Graphics g, Image image, Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0)
            return;
        float scale = Math.Max((float)r.Width / image.Width, (float)r.Height / image.Height);
        float w = r.Width / scale, h = r.Height / scale;
        g.DrawImage(image, r, (image.Width - w) / 2, (image.Height - h) / 2, w, h, GraphicsUnit.Pixel);
    }
}
internal class SoftButton : Button
{
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width < 5 || Height < 5)
            return;
        using (var outline = Aurora.Rounded(new RectangleF(1, 1, Width - 3, Height - 4), Math.Min(11, Height / 2 - 1)))
        {
            var old = Region;
            Region = new Region(outline);
            if (old != null)
                old.Dispose();
        }
    }
    readonly Timer animation = new Timer { Interval = 16 };
    bool over, down;
    float amount;
    public bool Primary, Selected, Navigation;
    internal static bool Animate = true;
    void Transition()
    {
        if (Animate)
            animation.Start();
        else
        {
            animation.Stop();
            amount = over ? 1f : 0f;
            Invalidate();
        }
    }
    public string Glyph;
    public string CenterGlyph;
    internal bool TextScanGlyph;
    public Color? Swatch;
    static readonly Font IconFont = new Font("Segoe MDL2 Assets", 13);
    public SoftButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw,
                 true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        animation.Tick += (s, e) =>
        {
            float target = down ? .5f : over ? 1f : 0f;
            amount += (target - amount) * .25f;
            if (Math.Abs(target - amount) < .015f)
            {
                amount = target;
                animation.Stop();
            }
            Invalidate();
        };
    }
    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        over = true;
        Transition();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        over = false;
        down = false;
        Transition();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        down = true;
        Transition();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        down = false;
        Transition();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(1, down ? 2 : 1, Math.Max(2, Width - 3), Math.Max(2, Height - 4));
        if (CenterGlyph != null)
        {
            var tint = Selected ? Aurora.Edge : Primary ? Aurora.Field : (Parent == null ? Aurora.Night : Parent.BackColor);
            using (var path = Aurora.Rounded(bounds,8))
            using (var fill = new SolidBrush(Aurora.Mix(tint, Aurora.Edge, amount * .7f)))
            {
                g.FillPath(fill,path);
                if (Focused && ShowFocusCues)
                    using (var pen=new Pen(Aurora.Mint)) g.DrawPath(pen,path);
            }
            var color = !Enabled ? Aurora.Edge : (Primary || Selected) ? Aurora.Mint : Aurora.Light;
            if (TextScanGlyph) DrawTextScan(g,color);
            else TextRenderer.DrawText(g,CenterGlyph,IconFont,ClientRectangle,color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            return;
        }
        var top = Primary    ? Color.FromArgb(155, 247, 204)
                  : Selected ? Color.FromArgb(42, 107, 93)
                             : Color.FromArgb(29, 68, 67);
        var bottom = Primary ? Color.FromArgb(80, 210, 164) : Color.FromArgb(18, 49, 50);
        if (Navigation && !Primary && !Selected && !Focused && amount < .02f)
        {
            TextRenderer.DrawText(g, Text, Font, new Rectangle(15, 0, Width-17, Height),
                Enabled ? Aurora.Light : Aurora.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            return;
        }
        using (var path = Aurora.Rounded(bounds, Math.Min(11, Height / 2 - 1))) using (
            var fill = new LinearGradientBrush(bounds, Aurora.Mix(top, Color.White, amount * .18f),
                                               Aurora.Mix(bottom, top, amount * .65f),
                                               90)) using (var edge = new Pen(Focused && ShowFocusCues ? Color.White
                                                                              : Primary ? Aurora.Mint
                                                                                        : Color.FromArgb(65, 105, 96)))
        {
            g.FillPath(fill, path);
            if (Glyph != null)
            {
                var state = g.Save();
                g.SetClip(path);
                var shine = new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height * .42f);
                using (var gloss = new LinearGradientBrush(shine, Color.FromArgb(25, 255, 255, 255), Color.Transparent,
                                                           90f)) g.FillRectangle(gloss, shine);
                g.Restore(state);
            }
            g.DrawPath(edge, path);
        }
        var label = ClientRectangle;
        if (Swatch.HasValue)
        {
            var dot = new Rectangle(12, (Height - 14) / 2, 14, 14);
            using (var ink = new SolidBrush(Swatch.Value)) g.FillEllipse(ink, dot);
            using (var line = new Pen(Aurora.Light)) g.DrawEllipse(line, dot);
            label.X += 18;
            label.Width -= 18;
        }
        if (Navigation) label.Inflate(-15, 0);
        if (Glyph != null)
        {
            TextRenderer.DrawText(g, Glyph, IconFont, new Rectangle(Width < 125 ? 5 : 14, 0, Width < 125 ? 22 : 30, Height),
                                  Primary ? Aurora.Night : Aurora.Light,
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            label.X += 25;
            label.Width -= 27;
        }
        TextRenderer.DrawText(
            g, Text, Font, label, Enabled ? (Primary ? Aurora.Night : Aurora.Light) : Color.FromArgb(143, 166, 159),
            (Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
    void DrawTextScan(Graphics g, Color color)
    {
        int x = Width / 2, y = Height / 2;
        using (var pen = new Pen(color,1.5f))
        {
            foreach (int side in new[] { -1, 1 })
                foreach (int vertical in new[] { -1, 1 })
                    g.DrawLines(pen,new[] { new Point(x+9*side,y+5*vertical), new Point(x+9*side,y+9*vertical),
                        new Point(x+5*side,y+9*vertical) });
            g.DrawLines(pen,new[] { new Point(x-4,y+5), new Point(x,y-5), new Point(x+4,y+5) });
            g.DrawLine(pen,x-2,y+1,x+2,y+1);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            animation.Dispose();
        base.Dispose(disposing);
    }
}
internal class SplitBar : Control
{
    int value = 50;
    public int Value
    {
        get {
            return value;
        }
        set {
            int v = Math.Max(0, Math.Min(100, value));
            if (this.value == v)
                return;
            this.value = v;
            Invalidate();
            if (ValueChanged != null)
                ValueChanged(this, EventArgs.Empty);
        }
    }
    public event EventHandler ValueChanged;
    public SplitBar()
    {
        DoubleBuffered = true;
        BackColor = Aurora.Panel;
        TabStop = true;
        AccessibleName = "前后对照分界";
        AccessibleRole = AccessibleRole.Slider;
        Cursor = Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = Height / 2, lo = 64, hi = Math.Max(65, Width - 64), x = lo + (hi - lo) * value / 100;
        using (var track = new Pen(Color.FromArgb(60, 99, 96), 4)) g.DrawLine(track, lo, y, hi, y);
        using (var fill = new Pen(Aurora.Mint, 4)) g.DrawLine(fill, lo, y, x, y);
        g.FillEllipse(Brushes.White, x - 7, y - 7, 14, 14);
        TextRenderer.DrawText(g, "基准", Font, new Point(12, y - Font.Height / 2), Aurora.Light);
        TextRenderer.DrawText(g, "复拍", Font, new Point(Width - 47, y - Font.Height / 2), Aurora.Light);
    }
    void Seek(int x)
    {
        Value = (x - 64) * 100 / Math.Max(1, Width - 128);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            Capture = true;
            Seek(e.X);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Capture)
            Seek(e.X);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        Capture = false;
    }
    protected override bool IsInputKey(Keys k)
    {
        return k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left)
            Value--;
        if (e.KeyCode == Keys.Right)
            Value++;
        base.OnKeyDown(e);
    }
}

internal class ToggleSwitch : CheckBox
{
    readonly Timer timer = new Timer { Interval = 16 };
    float position;
    public ToggleSwitch()
    {
        Appearance = Appearance.Button;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        timer.Tick += (s, e) =>
        {
            float target = Checked ? 1f : 0f;
            position += (target - position) * .3f;
            if (Math.Abs(position - target) < .02f)
            {
                position = target;
                timer.Stop();
            }
            Invalidate();
        };
    }
    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        if (!IsHandleCreated || !SoftButton.Animate)
        {
            position = Checked ? 1 : 0;
            Invalidate();
        }
        else
            timer.Start();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(Width - 60, (Height - 27) / 2, 54, 27);
        using (var path = Aurora.Rounded(r, 13.5f)) using (
            var fill = new SolidBrush(Aurora.Mix(Color.FromArgb(69, 99, 92), Aurora.Mint, position)))
            g.FillPath(fill, path);
        g.FillEllipse(Brushes.White, r.X + 3 + 27 * position, r.Y + 3, 21, 21);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Round(r));
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
    }
}
