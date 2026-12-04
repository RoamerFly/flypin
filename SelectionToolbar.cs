using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal enum CaptureAction
{
    Edit,
    Copy,
    Save,
    Pin,
    Record,
    Ask
}

internal partial class Selector
{
    [Flags]
    enum Grip
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        Move = 16
    }
    readonly bool immediate;
    readonly CaptureAction primary;
    internal CaptureAction ActionTaken { get; private set; }
    Rectangle selected, original, shapeBounds;
    Panel toolbar;
    Grip grip;

    GraphicsPath Shape(Rectangle destination)
    {
        var mask = new GraphicsPath(FillMode.Winding);
        if (mode == 0)
            mask.AddRectangle(destination);
        else if (mode == 1)
            mask.AddEllipse(destination);
        else
        {
            if (mode == 4)
                mask.AddRectangles(blocks.ToArray());
            else
                mask.AddPolygon(path.ToArray());
            using (var transform = new Matrix(shapeBounds, new[] { destination.Location,
                                                                   new Point(destination.Right, destination.Top),
                                                                   new Point(destination.Left, destination.Bottom) }))
                mask.Transform(transform);
        }
        return mask;
    }

    void Stage(Rectangle area)
    {
        dragging = false;
        Capture = false;
        selected = shapeBounds = area;
        if (immediate)
        {
            Complete(primary);
            return;
        }
        if (toolbar == null)
        {
            toolbar = new Panel { Size = new Size(560, 44), BackColor = Aurora.Night, TabStop = false };
            using (var rounded = Aurora.Rounded(new RectangleF(0, 0, toolbar.Width, toolbar.Height), 12))
                toolbar.Region = new Region(rounded);
            int x = 5;
            AddAction("编辑", 81, ref x, CaptureAction.Edit);
            AddAction("复制", 81, ref x, CaptureAction.Copy);
            AddAction("保存", 81, ref x, CaptureAction.Save);
            AddAction("贴图", 81, ref x, CaptureAction.Pin);
            AddAction("录屏", 81, ref x, CaptureAction.Record);
            AddAction("问答", 90, ref x, CaptureAction.Ask);
            var cancel = new SoftButton { Text = "×", AccessibleName = "取消截图", Bounds = new Rectangle(x, 4, 36, 36),
                                          TabStop = false };
            cancel.Click += (s, e) => DialogResult = DialogResult.Cancel;
            toolbar.Controls.Add(cancel);
            Controls.Add(toolbar);
        }
        toolbar.Controls["actionRecord"].Enabled = !Masked;
        PlaceToolbar();
        Invalidate();
    }

    void AddAction(string title, int width, ref int x, CaptureAction action)
    {
        var b = new SoftButton { Text = title,
                                 AccessibleName = title,
                                 Name = "action" + action,
                                 Primary = action == CaptureAction.Ask,
                                 Glyph = new[] { "\uE70F", "\uE8C8", "\uE74E", "\uE718", "\uE714", "\uE8BD" }[(int)action],
                                 TabStop = false,
                                 Bounds = new Rectangle(x, 4, width, 36) };
        b.Click += (s, e) => Complete(action);
        toolbar.Controls.Add(b);
        x += width + 3;
    }

    void PlaceToolbar()
    {
        var center = PointToScreen(Desktop.Center(selected));
        var bounds = RectangleToClient(Screen.FromPoint(center).Bounds);
        int x = Math.Max(bounds.Left, Math.Min(selected.Right - toolbar.Width, bounds.Right - toolbar.Width));
        int y = selected.Bottom + 10;
        if (y + toolbar.Height > bounds.Bottom)
            y = selected.Top - 10 - toolbar.Height >= bounds.Top ? selected.Top - 10 - toolbar.Height
                                                                 : bounds.Bottom - toolbar.Height - 3;
        toolbar.Location = new Point(x, Math.Max(bounds.Top, y));
        toolbar.Show();
        toolbar.BringToFront();
    }

    void Complete(CaptureAction action)
    {
        ActionTaken = action;
        Result = selected;
        Result.Offset(desktop.Location);
        Target = selected == ClientRectangle ? IntPtr.Zero : Find(Desktop.Center(selected));
        DialogResult = DialogResult.OK;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (!selected.IsEmpty)
        {
            if (key == Keys.Enter)
            {
                Complete(primary);
                return true;
            }
            if (key == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            if (key == (Keys.Control | Keys.T))
            {
                Complete(CaptureAction.Pin);
                return true;
            }
            if (key == (Keys.Control | Keys.C))
            {
                Complete(CaptureAction.Copy);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    Grip Hit(Point p)
    {
        var edge = selected;
        edge.Inflate(6, 6);
        if (!edge.Contains(p))
            return Grip.None;
        var h = Grip.None;
        if (Math.Abs(p.X - selected.Left) <= 5)
            h |= Grip.Left;
        else if (Math.Abs(p.X - selected.Right) <= 5)
            h |= Grip.Right;
        if (Math.Abs(p.Y - selected.Top) <= 5)
            h |= Grip.Top;
        else if (Math.Abs(p.Y - selected.Bottom) <= 5)
            h |= Grip.Bottom;
        return h != Grip.None ? h : selected.Contains(p) ? Grip.Move : Grip.None;
    }

    static Cursor GripCursor(Grip h)
    {
        switch (h)
        {
        case Grip.Left:
        case Grip.Right:
            return Cursors.SizeWE;
        case Grip.Top:
        case Grip.Bottom:
            return Cursors.SizeNS;
        case Grip.Left | Grip.Top:
        case Grip.Right | Grip.Bottom:
            return Cursors.SizeNWSE;
        case Grip.Right | Grip.Top:
        case Grip.Left | Grip.Bottom:
            return Cursors.SizeNESW;
        case Grip.Move:
            return Cursors.SizeAll;
        default:
            return Cursors.Cross;
        }
    }
    static int Clamp(int value, int low, int high)
    {
        return Math.Max(low, Math.Min(high, value));
    }
    void Adjust(Point p)
    {
        int dx = p.X - start.X, dy = p.Y - start.Y;
        if (grip == Grip.Move)
            selected =
                new Rectangle(Clamp(original.X + dx, 0, Width - original.Width),
                              Clamp(original.Y + dy, 0, Height - original.Height), original.Width, original.Height);
        else
        {
            int l = original.Left, t = original.Top, r = original.Right, b = original.Bottom;
            if ((grip & Grip.Left) != 0)
                l = Clamp(l + dx, 0, r - 2);
            if ((grip & Grip.Right) != 0)
                r = Clamp(r + dx, l + 2, ClientSize.Width);
            if ((grip & Grip.Top) != 0)
                t = Clamp(t + dy, 0, b - 2);
            if ((grip & Grip.Bottom) != 0)
                b = Clamp(b + dy, t + 2, ClientSize.Height);
            selected = Rectangle.FromLTRB(l, t, r, b);
        }
        Invalidate();
    }

    void PaintSelection(Graphics g)
    {
        using (var mask = Shape(selected))
        {
            var state = g.Save();
            g.SetClip(mask);
            g.DrawImageUnscaled(frame, 0, 0);
            g.Restore(state);
        }
        using (var pen = new Pen(Aurora.Mint, 2)) g.DrawRectangle(pen, selected);
        foreach (int x in new[] { selected.Left, selected.Left + selected.Width / 2, selected.Right })
            foreach (int y in new[] { selected.Top, selected.Top + selected.Height / 2, selected.Bottom })
            {
                if (x == selected.Left + selected.Width / 2 && y == selected.Top + selected.Height / 2)
                    continue;
                g.FillRectangle(Brushes.White, x - 3, y - 3, 7, 7);
                g.DrawRectangle(Pens.Teal, x - 3, y - 3, 7, 7);
            }
        string label = selected.Width + " × " + selected.Height + " px";
        var size = TextRenderer.MeasureText(label, Font);
        var badge = new Rectangle(selected.Left,
                                  selected.Top >= size.Height + 6 ? selected.Top - size.Height - 6 : selected.Top + 5,
                                  size.Width + 12, size.Height + 4);
        using (var shape = Aurora.Rounded(badge, 6)) using (var fill = new SolidBrush(Aurora.Night)) g.FillPath(fill, shape);
        TextRenderer.DrawText(g, label, Font, badge, Aurora.Light,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
