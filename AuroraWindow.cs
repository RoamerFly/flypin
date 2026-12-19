using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The same artwork is embedded in the executable so detached windows also work after moving the app.
internal class AuroraWindow : CapturePrivateForm
{
    [DllImport("dwmapi")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string theme, string classes);
    static readonly ConditionalWeakTable<Control,object> themedScrollbars=new ConditionalWeakTable<Control,object>();
    internal static void DarkScrollbars(Control control)
    {
        themedScrollbars.GetValue(control,c=>{
            c.HandleCreated+=(s,e)=>RefreshScrollbars(c);
            return new object();
        });
        RefreshScrollbars(control);
    }
    internal static void RefreshScrollbars(Control control)
    {
        object tracked;
        if(control.IsHandleCreated && themedScrollbars.TryGetValue(control,out tracked))
            SetWindowTheme(control.Handle,Aurora.IsDark ? "DarkMode_Explorer" : "Explorer",null);
    }
    internal static readonly Font UiFont = new Font("Microsoft YaHei UI", 9);
    static readonly Lazy<Bitmap> sky = new Lazy<Bitmap>(() =>
    {
        using (var stream = typeof(AuroraWindow).Assembly.GetManifestResourceStream("FlyPin.Night.jpg"))
        using (var image = Image.FromStream(stream)) return new Bitmap(image);
    });

    internal static void Sky(Graphics g, Rectangle bounds)
    {
        if (bounds.Width < 1 || bounds.Height < 1) return;
        var image = sky.Value;
        float scale = Math.Max((float)bounds.Width / image.Width, (float)bounds.Height / image.Height);
        float height = bounds.Height / scale, width = bounds.Width / scale;
        float y = Math.Min(image.Height - height, Math.Max(0, image.Height * .29f - height / 2));
        g.DrawImage(image, bounds, (image.Width - width) / 2, y, width, height, GraphicsUnit.Pixel);
        if(!Aurora.IsDark)
        {
            using(var veil=new LinearGradientBrush(bounds,Color.FromArgb(245,Aurora.Night),Color.FromArgb(210,Aurora.Panel),0f))
                g.FillRectangle(veil,bounds);
        }
    }

    internal static void SkyHeader(Control control)
    {
        control.Paint += (s, e) => Sky(e.Graphics, control.ClientRectangle);
    }

    string banner;
    Label bannerLabel;
    internal string Banner
    {
        get { return banner; }
        set { banner = value; if (bannerLabel != null) bannerLabel.Text = value; }
    }
    internal bool Compact { get; set; }
    public AuroraWindow()
    {
        BackColor = Aurora.Night;
        ForeColor = Aurora.Light;
        Font = UiFont;
        DoubleBuffered = true;
        Icon = Canvas.BrandIcon;
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyCaption(this);
    }
    internal static void ApplyCaption(Form form)
    {
        if(!form.IsHandleCreated) return;
        int dark=Aurora.IsDark ? 1 : 0, caption=ColorTranslator.ToWin32(Aurora.Night), ink=ColorTranslator.ToWin32(Aurora.Light);
        DwmSetWindowAttribute(form.Handle,20,ref dark,4);
        DwmSetWindowAttribute(form.Handle,35,ref caption,4);
        DwmSetWindowAttribute(form.Handle,36,ref ink,4);
    }
    protected override void OnLoad(EventArgs e)
    {
        if (!String.IsNullOrEmpty(Banner))
        {
            int h = Font.Height + 25;
            SuspendLayout();
            foreach (Control c in Controls)
                if (c.Dock == DockStyle.None) c.Top += h;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + h);
            var band = new Panel { Dock = DockStyle.Top, Height = h };
            SkyHeader(band);
            bannerLabel = new Label { Dock = DockStyle.Fill, BackColor = Color.Transparent, Text = Banner,
                ForeColor = Aurora.Light, Font = new Font(Font, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(16, 0, 0, 0) };
            band.Controls.Add(bannerLabel);
            Controls.Add(band);
            band.SendToBack();
            ResumeLayout(true);
        }
        base.OnLoad(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Compact) Sky(e.Graphics, ClientRectangle);
        else base.OnPaintBackground(e);
    }
}

// Leave native edit handles in place for IME, text selection, clipboard and accessibility.
internal sealed class JadeField : Panel
{
    readonly TextBoxBase edit;
    public JadeField(TextBoxBase field)
    {
        edit = field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        Margin = field.Margin;
        field.BorderStyle = BorderStyle.None;
        field.ForeColor = Aurora.Light;
        field.BackColor = Aurora.Field;
        field.Dock = DockStyle.None;
        AuroraWindow.DarkScrollbars(field);
        InstallEditMenu(field);
        Controls.Add(field);
        field.GotFocus += (s, e) => Invalidate();
        field.LostFocus += (s, e) => Invalidate();
        Click += (s, e) => field.Focus();
    }
    static void InstallEditMenu(TextBoxBase field)
    {
        if (field.ContextMenuStrip != null) return;
        var menu = new CapturePrivateMenu { ShowImageMargin = false, BackColor = Aurora.Panel, ForeColor = Aurora.Light,
            Renderer = new JadeMenuRenderer(), Font = AuroraWindow.UiFont };
        var undo = menu.Items.Add("撤销",null,(s,e) => field.Undo());
        var rich = field as RichTextBox;
        ToolStripItem redo = null;
        if (rich != null) redo = menu.Items.Add("重做",null,(s,e) => rich.Redo());
        menu.Items.Add(new ToolStripSeparator());
        var cut = menu.Items.Add("剪切",null,(s,e) => field.Cut());
        var copy = menu.Items.Add("复制",null,(s,e) => field.Copy());
        var paste = menu.Items.Add("粘贴",null,(s,e) => field.Paste());
        var delete = menu.Items.Add("删除",null,(s,e) => field.SelectedText = "");
        menu.Items.Add(new ToolStripSeparator());
        var select = menu.Items.Add("全选",null,(s,e) => field.SelectAll());
        menu.Opening += (s,e) =>
        {
            var text = field as TextBox;
            bool hidden = text != null && (text.UseSystemPasswordChar || text.PasswordChar != '\0');
            undo.Enabled = !field.ReadOnly && field.CanUndo;
            if (redo != null) redo.Enabled = !field.ReadOnly && rich.CanRedo;
            delete.Enabled = !field.ReadOnly && field.SelectionLength > 0;
            copy.Enabled = !hidden && field.SelectionLength > 0;
            cut.Enabled = copy.Enabled && !field.ReadOnly;
            try { paste.Enabled = !field.ReadOnly && Clipboard.ContainsText(); }
            catch (ExternalException) { paste.Enabled = false; }
            select.Enabled = field.TextLength != 0;
        };
        field.ContextMenuStrip = menu;
        field.Disposed += (s,e) => menu.Dispose();
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (edit == null) return;
        int height = edit.Multiline ? Math.Max(1, Height - 12) : edit.PreferredHeight;
        edit.SetBounds(8, Math.Max(1, (Height - height) / 2), Math.Max(1, Width - 16), height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 3 || Height < 3) return;
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Aurora.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 8))
        using (var fill = new SolidBrush(Aurora.Field))
        using (var line = new Pen(ContainsFocus ? Aurora.Mint : Aurora.Edge))
        {
            g.FillPath(fill, path);
            g.DrawPath(line, path);
        }
    }
}

internal sealed class JadeCheck : CheckBox
{
    public JadeCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }
    public override Size GetPreferredSize(Size proposed)
    {
        var size = TextRenderer.MeasureText(Text, Font);
        return new Size(size.Width + 32, Math.Max(25, size.Height + 6));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent == null ? Aurora.Night : Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float y = (Height - 17) / 2f;
        using (var p = Aurora.Rounded(new RectangleF(2, y, 17, 17), 5))
        using (var fill = new SolidBrush(Checked ? Aurora.Mint : Aurora.Field))
        using (var border = new Pen(Focused && ShowFocusCues ? Aurora.Light : Aurora.Edge))
        {
            g.FillPath(fill, p);
            g.DrawPath(border, p);
        }
        if (Checked)
            using (var pen = new Pen(Aurora.AccentText, 2))
                g.DrawLines(pen, new[] { new PointF(5,y+8), new PointF(9,y+12), new PointF(16,y+5) });
        TextRenderer.DrawText(g, Text, Font, new Rectangle(25, 0, Math.Max(0, Width-25), Height),
            Enabled ? Aurora.Light : Aurora.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}
internal sealed class JadeStepper : Panel
{
    readonly NumericUpDown value;
    readonly Panel viewport;
    public JadeStepper(NumericUpDown value, string label)
    {
        this.value = value;
        AccessibleName = label;
        BackColor = Aurora.Field;
        Height = value.Font.Height + 14;
        value.AccessibleName = label;
        value.BorderStyle = BorderStyle.None;
        value.TextAlign = HorizontalAlignment.Center;
        value.BackColor = BackColor;
        value.ForeColor = Aurora.Light;
        var less = new SoftButton { Text = "−", AccessibleName = label + "，减少", Dock = DockStyle.Left, Width = 30 };
        var more = new SoftButton { Text = "+", AccessibleName = label + "，增加", Dock = DockStyle.Right, Width = 30 };
        less.Click += (s,e) => value.DownButton();
        more.Click += (s,e) => value.UpButton();
        viewport = new Panel { Dock = DockStyle.Fill };
        viewport.Controls.Add(value);
        viewport.Resize += (s,e) => Fit();
        value.FontChanged += (s,e) => Fit();
        Controls.Add(viewport);
        Controls.Add(less);
        Controls.Add(more);
        Fit();
    }
    void Fit()
    {
        value.SetBounds(0, Math.Max(0,(viewport.Height-value.PreferredHeight)/2),
            viewport.Width + SystemInformation.VerticalScrollBarWidth + 4, value.PreferredHeight);
    }
}
