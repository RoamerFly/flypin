using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class JadeSelect : Button
{
    readonly string[] choices;
    readonly ContextMenuStrip popup;
    int index;
    bool hovered;
    public event EventHandler SelectedIndexChanged;
    public int SelectedIndex
    {
        get {
            return index;
        }
        set {
            if (value < 0 || value >= choices.Length)
                throw new ArgumentOutOfRangeException("value");
            var changed = index != value;
            index = value;
            Text = choices[value];
            for (int i = 0; i < popup.Items.Count; i++)
                ((ToolStripMenuItem)popup.Items[i]).Checked = i == value;
            Invalidate();
            if (changed && SelectedIndexChanged != null)
                SelectedIndexChanged(this, EventArgs.Empty);
        }
    }
    public JadeSelect(params string[] values)
    {
        if (values == null || values.Length == 0)
            throw new ArgumentException("需要至少一个选项。");
        choices = values;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Aurora.Panel;
        ForeColor = Aurora.Light;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        AccessibleDescription = "空格或 Alt+下箭头展开；上下选择，Enter 确认，Esc 取消。";
        Size = new Size(190, 38);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        popup = new CapturePrivateMenu { ShowImageMargin = false,         ShowCheckMargin = false,
                                       Padding = new Padding(5),        AutoSize = false,
                                       BackColor = Aurora.Panel,        ForeColor = Aurora.Light,
                                       Renderer = new OptionRenderer(), AccessibleName = "选项" };
        for (int i = 0; i < values.Length; i++)
        {
            var item =
                new ToolStripMenuItem(values[i]) { Tag = i, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
                                                   Padding = new Padding(10, 0, 32, 0) };
            item.Click += (s, e) => SelectedIndex = (int)((ToolStripItem)s).Tag;
            popup.Items.Add(item);
        }
        popup.Closed += (s, e) => Invalidate();
        SelectedIndex = 0;
    }
    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        hovered = true;
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hovered = false;
        Invalidate();
    }
    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }
    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        OpenOptions();
    }
    internal ContextMenuStrip OpenOptions()
    {
        if (popup.Visible)
            return popup;
        int row = Math.Max(32, Font.Height + 16);
        popup.Font = Font;
        popup.Size = new Size(Width, choices.Length * row + 10);
        foreach (ToolStripItem item in popup.Items)
            item.Size = new Size(Width - 10, row);
        using (var outline = Aurora.Rounded(new RectangleF(0, 0, popup.Width, popup.Height), 12))
        {
            var old = popup.Region;
            popup.Region = new Region(outline);
            if (old != null)
                old.Dispose();
        }
        popup.Show(this, new Point(0, Height + 3));
        popup.Items[index].Select();
        Invalidate();
        return popup;
    }
    protected override bool ProcessCmdKey(ref Message m, Keys k)
    {
        if (k == Keys.F4 || k == (Keys.Alt | Keys.Down) || k == Keys.Space || k == Keys.Enter)
        {
            OpenOptions();
            return true;
        }
        if (k == Keys.Up || k == Keys.Down)
        {
            SelectedIndex = Math.Max(0, Math.Min(choices.Length - 1, index + (k == Keys.Down ? 1 : -1)));
            return true;
        }
        return base.ProcessCmdKey(ref m, k);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        if (r.Width < 2 || r.Height < 2)
            return;
        using (var p = Aurora.Rounded(r, 12)) using (
            var fill = new LinearGradientBrush(
                r, hovered ? Aurora.Mix(Aurora.Field,Aurora.Mint,.17f) : Aurora.Field, Aurora.Panel,
                90f)) using (var pen =
                                 new Pen(popup.Visible || (Focused && ShowFocusCues) ? Aurora.Mint
                                                                                     : Aurora.Edge))
        {
            g.FillPath(fill, p);
            g.DrawPath(pen, p);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(11, 0, Width - 41, Height), Enabled ? Aurora.Light : Aurora.Muted,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                                  TextFormatFlags.NoPrefix);
        int x = Width - 21, y = Height / 2;
        int d = popup.Visible ? -1 : 1;
        using (var pen = new Pen(Aurora.Mint, 2))
        {
            pen.StartCap = pen.EndCap = LineCap.Round;
            g.DrawLines(pen,
                        new[] { new Point(x - 4, y - 2 * d), new Point(x, y + 2 * d), new Point(x + 4, y - 2 * d) });
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && popup != null)
            popup.Dispose();
        base.Dispose(disposing);
    }
    sealed class OptionRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Aurora.Panel);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Aurora.Rounded(new RectangleF(1, 1, e.ToolStrip.Width - 3, e.ToolStrip.Height - 3),
                                          11)) using (var edge = new Pen(Aurora.Edge))
                e.Graphics.DrawPath(edge, p);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected)
                return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Aurora.Rounded(new RectangleF(0, 0, e.Item.Width - 1, e.Item.Height - 1), 8)) using (
                var fill = new SolidBrush(Aurora.Mix(Aurora.Panel,Aurora.Mint,.2f))) e.Graphics.FillPath(fill, p);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, e.Item.Text, e.Item.Font,
                                  new Rectangle(10, 0, e.Item.Width - 36, e.Item.Height), e.Item.Enabled ? Aurora.Light : Aurora.Muted,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            var item = (ToolStripMenuItem)e.Item;
            if (item.Checked)
            {
                int x = item.Width - 23, y = item.Height / 2;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Aurora.Mint, 2)) e.Graphics.DrawLines(
                    pen, new[] { new Point(x, y), new Point(x + 3, y + 3), new Point(x + 10, y - 4) });
            }
        }
    }
}
