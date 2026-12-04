using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal class Canvas : Control
{
    public Review Model;
    public string Tool = "";
    public int Split = 50;
    public bool EditorSky = true;
    public event Action<Mark> Added;
    Rectangle area;
    Point first, last;
    bool drag;
    readonly List<Point> stroke = new List<Point>();
    readonly Image sky;
    readonly SoftButton capture = new SoftButton(), open = new SoftButton();
    public event Action CaptureRequested, OpenRequested;
    public Canvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Aurora.Night;
        Dock = DockStyle.Fill;
        using (var stream = typeof(Canvas).Assembly.GetManifestResourceStream("FlyPin.Aurora.jpg")) using (
            var original = Image.FromStream(stream)) sky = new Bitmap(original);
        capture.Text = "开始截图";
        capture.AccessibleName = "开始截图";
        capture.Primary = true;
        open.Text = "打开上次基准";
        capture.Glyph = "\uE722";
        open.Glyph = "\uE838";
        capture.Size = new Size(154, 50);
        open.Size = new Size(168, 50);
        capture.Font = open.Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold);
        capture.Click += (s, e) =>
        {
            if (CaptureRequested != null)
                CaptureRequested();
        };
        open.Click += (s, e) =>
        {
            if (OpenRequested != null)
                OpenRequested();
        };
        Controls.Add(capture);
        Controls.Add(open);
    }
    int HeroLeft
    {
        get {
            return Math.Max(28, Width / 12);
        }
    }
    int HeroTop
    {
        get {
            return Math.Max(25, Height / 2 - 88);
        }
    }
    public void UpdateState()
    {
        capture.Visible = open.Visible = Model == null;
        PerformLayout();
        Invalidate();
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (capture == null || open == null)
            return;
        capture.Location = new Point(HeroLeft, HeroTop + 114);
        open.Location = new Point(capture.Right + 10, capture.Top);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && sky != null)
            sky.Dispose();
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Model == null || EditorSky)
            Aurora.Cover(g, sky, ClientRectangle);
        else
            g.Clear(Aurora.Night);
        if (Model == null)
        {
            using (var shade = new LinearGradientBrush(ClientRectangle, Color.FromArgb(144, 5, 24, 26),
                                                       Color.Transparent, 0f)) g.FillRectangle(shade, ClientRectangle);
            g.DrawString("截图与复拍", EmptyTitle, Brushes.White, HeroLeft - 3, HeroTop);
            using (var ink = new SolidBrush(Color.FromArgb(204, 231, 220)))
                g.DrawString("框选屏幕或点选窗口，留下第一张基准图。", HeroBody, ink, HeroLeft, HeroTop + 67);
            return;
        }
        using (var shade = new SolidBrush(Color.FromArgb(210, 8, 27, 29))) g.FillRectangle(shade, ClientRectangle);
        int w = Model.Before.Width, h = Model.Before.Height;
        float z = Math.Min((Width - 32f) / w, (Height - 32f) / h);
        if (z <= 0)
            return;
        area = new Rectangle((Width - (int)(w * z)) / 2, (Height - (int)(h * z)) / 2, Math.Max(1, (int)(w * z)),
                             Math.Max(1, (int)(h * z)));
        g.DrawImage(Model.Before, area);
        var state = g.Save();
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform((float)area.Width / w, (float)area.Height / h);
        if (Model.After != null)
        {
            var saved = g.Save();
            int divider = w * Split / 100;
            g.SetClip(new Rectangle(divider, 0, w - divider, h));
            g.DrawImage(Model.After, new Rectangle(0, 0, w, h));
            Model.DrawChanges(g);
            g.Restore(saved);
            using (var p = new Pen(Color.Teal, 2 / z)) g.DrawLine(p, divider, 0, divider, h);
        }
        if (Model.After == null)
            Model.DrawMarks(g);
        else
        {
            var saved = g.Save();
            int divider = w * Split / 100;
            g.SetClip(new Rectangle(0, 0, divider, h));
            Model.DrawMarks(g, Model.Before);
            g.Restore(saved);
            saved = g.Save();
            g.SetClip(new Rectangle(divider, 0, w - divider, h));
            Model.DrawMarks(g, Model.After);
            g.Restore(saved);
        }
        if (drag)
        {
            using (var pen = new Pen(Color.Teal, 2 / z))
            {
                if (Tool == "pen" && stroke.Count > 1)
                    g.DrawLines(pen, stroke.ToArray());
                else if (Tool == "ellipse")
                    g.DrawEllipse(pen, Desktop.Between(first, last));
                else if (Tool == "arrow")
                    g.DrawLine(pen, first, last);
                else
                    g.DrawRectangle(pen, Desktop.Between(first, last));
            }
        }
        g.Restore(state);
    }
    static readonly Font EmptyTitle = new Font("Microsoft YaHei UI", 32, FontStyle.Bold),
                         HeroBody = new Font("Microsoft YaHei UI", 11);
    internal static readonly Icon BrandIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    Point Map(Point p)
    {
        return new Point(Math.Max(0, Math.Min(Model.Before.Width - 1,
                                              (p.X - area.X) * Model.Before.Width / Math.Max(1, area.Width))),
                         Math.Max(0, Math.Min(Model.Before.Height - 1,
                                              (p.Y - area.Y) * Model.Before.Height / Math.Max(1, area.Height))));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Model == null || Tool == "" || e.Button != MouseButtons.Left || !area.Contains(e.Location))
            return;
        first = last = Map(e.Location);
        if (Tool == "number")
        {
            int n = 1 + Model.Info.Marks.FindAll(m => m.Kind == "number").Count;
            if (Added != null)
                Added(new Mark { Kind = Tool, A = first, B = first, Text = n.ToString() });
            return;
        }
        stroke.Clear();
        if (Tool == "pen")
            stroke.Add(first);
        if (Tool == "text")
        {
            string t = JadeDialog.Ask(FindForm(), "添加文字", "要写在图上的文字");
            if (t.Length > 0 && Added != null)
                Added(new Mark { Kind = Tool, A = first, B = first, Text = t });
            return;
        }
        drag = true;
        Capture = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (drag)
        {
            last = Map(e.Location);
            if (Tool == "pen" && stroke[stroke.Count - 1] != last)
                stroke.Add(last);
            Invalidate();
        }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!drag)
            return;
        last = Map(e.Location);
        drag = false;
        Capture = false;
        if (Added != null && (last != first || stroke.Count > 1))
        {
            if (Tool == "pen")
                stroke.Add(last);
            Added(new Mark { Kind = Tool, A = first, B = last, Stroke = Tool == "pen" ? stroke.ToArray() : null });
        }
        Invalidate();
    }
}

internal class Pin : Form
{
    public bool DoubleClickCloses = true;
    readonly Bitmap image;
    LivePin live;
    public void Follow(Anchor anchor)
    {
        live = new LivePin(Handle, anchor, ClientSize);
        SizeChanged += (s, e) =>
        {
            if (live != null)
                live.Resize(ClientSize);
        };
    }
    public Bitmap Snapshot()
    {
        return new Bitmap(image);
    }
    Point down, origin;
    public Pin(Bitmap img)
    {
        image = img;
        TopMost = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        float z = Math.Min(1f, Math.Min(work.Width * .85f / img.Width, work.Height * .85f / img.Height));
        ClientSize = new Size(Math.Max(1, (int)(img.Width * z)), Math.Max(1, (int)(img.Height * z)));
        DoubleBuffered = true;
        MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                down = Cursor.Position;
                origin = Location;
                Capture = true;
            }
        };
        MouseMove += (s, e) =>
        {
            if (Capture)
            {
                var p = Cursor.Position;
                Location = new Point(origin.X + p.X - down.X, origin.Y + p.Y - down.Y);
            }
        };
        MouseUp += (s, e) => Capture = false;
        DoubleClick += (s, e) =>
        {
            if (DoubleClickCloses)
                Close();
        };
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Close();
        };
        var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new JadeMenuRenderer(), BackColor = Aurora.Panel, ForeColor = Aurora.Light, Font = AuroraWindow.UiFont };
        menu.Items.Add("原始大小", null, (s, e) => ClientSize = image.Size);
        menu.Items.Add("复制图片", null, (s, e) => Clipboard.SetImage(image));
        MouseWheel += (s, e) =>
        {
            double scale =
                Math.Max(.1, Math.Min(8, ClientSize.Width / (double)image.Width * (e.Delta > 0 ? 1.12 : 1 / 1.12)));
            ClientSize = new Size(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
        };
        menu.Items.Add("关闭贴图", null, (s, e) => Close());
        ContextMenuStrip = menu;
        Disposed += (s, e) => menu.Dispose();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawImage(image, ClientRectangle);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            image.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal partial class Workbench : Form
{
    readonly Canvas canvas = new Canvas();
    readonly TextBox note = new TextBox();
    readonly Label status = new Label(), keys = new Label(), title = new Label();
    readonly SplitBar slider = new SplitBar();
    readonly TableLayoutPanel root = new TableLayoutPanel(), body = new TableLayoutPanel();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly List<Pin> pins = new List<Pin>();
    readonly string baseline = Path.Combine(Portable.Data, "baseline.flypin");
    readonly FlowLayoutPanel actions = new FlowLayoutPanel(), tools = new FlowLayoutPanel();
    Review review;
    bool busy, exit, stored;
    readonly List<Button> needsImage = new List<Button>();

    [System.Runtime.InteropServices.DllImport("dwmapi")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1, caption = ColorTranslator.ToWin32(Aurora.Night);
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        DwmSetWindowAttribute(Handle, 35, ref caption, 4);
    }
    void Run(Action act)
    {
        if (busy)
            return;
        busy = true;
        try
        {
            act();
        }
        catch (Exception e)
        {
            JadeDialog.Show(this, e.Message, "FlyPin", MessageBoxButtons.OK);
        }
        finally
        {
            busy = false;
        }
    }
    Button ButtonFor(string label, Action action, bool image)
    {
        var b = new SoftButton { Navigation = true, Text = label, Width = 154, Height = 31, Margin = new Padding(0, 1, 0, 2) };
        b.Click += (s, e) => Run(action);
        actions.Controls.Add(b);
        if (image)
            needsImage.Add(b);
        return b;
    }
    void ToolButton(string label, string id, Action run)
    {
        var button = new SoftButton { Text = label, Tag = id, AutoSize = false, Height = 30,
            Width = TextRenderer.MeasureText(label, Font).Width + 20, Margin = new Padding(2) };
        button.Click += (s, e) => Run(run);
        tools.Controls.Add(button);
    }
    public Workbench()
    {
        Text = "FlyPin · 截图与复拍";
        Font = new Font("Microsoft YaHei UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Aurora.Night;
        ForeColor = Aurora.Light;
        ClientSize = new Size(1030, 700);
        MinimumSize = new Size(730, 525);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        LoadPrefs();
        root.Dock = DockStyle.Fill;
        root.ColumnCount = 2;
        root.RowCount = 3;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 182));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        Controls.Add(root);
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Aurora.Night };
        AuroraWindow.SkyHeader(header);
        title.BackColor = Color.Transparent;
        var brand = new Label { Text = "FlyPin", BackColor = Color.Transparent,
                                Dock = DockStyle.Left,
                                Width = 170,
                                Padding = new Padding(54, 0, 0, 0),
                                Font = new Font("Segoe UI", 19, FontStyle.Bold),
                                TextAlign = ContentAlignment.MiddleLeft };
        brand.Paint += (s, e) =>
            e.Graphics.DrawIcon(Canvas.BrandIcon, new Rectangle(17, (brand.Height - 28) / 2, 28, 28));
        title.Dock = DockStyle.Fill;
        title.ForeColor = Color.FromArgb(190, 221, 207);
        title.Font = new Font(Font.FontFamily, 10);
        title.Padding = new Padding(10, 0, 20, 0);
        title.TextAlign = ContentAlignment.MiddleRight;
        var settingsButton = new SoftButton { Text = "设置", Width = 76, Dock = DockStyle.Right };
        settingsButton.Click += (s, e) => Run(Settings);
        header.Controls.Add(title);
        header.Controls.Add(settingsButton);
        header.Controls.Add(brand);
        root.Controls.Add(header, 0, 0);
        root.SetColumnSpan(header, 2);
        actions.Dock = DockStyle.Fill;
        actions.FlowDirection = FlowDirection.TopDown;
        actions.WrapContents = false;
        actions.AutoScroll = true;
        AuroraWindow.DarkScrollbars(actions);
        actions.Padding = new Padding(8, 8, 0, 8);
        root.Controls.Add(actions, 0, 1);
        ((SoftButton)ButtonFor("新截图    F1", CaptureNew, false)).Primary = true;
        canvas.CaptureRequested += () => Run(CaptureNew);
        canvas.OpenRequested += () => Run(OpenBaseline);
        ButtonFor("复制截图", CopyImage, true);
        ButtonFor("置顶贴图", () => PinImage(review.Image(true)), true);
        ButtonFor("导出图片…", Export, true);
        AddScreenTools();
        ButtonFor("保存为基准", SaveBaseline, true);
        ButtonFor("打开上次基准", OpenBaseline, false);
        ButtonFor("复拍原位置", Retake, true).Tag = "live";
        ButtonFor("重新定位复拍", Rebind, true).Tag = "live";
        ButtonFor("复制图文反馈", CopyFeedback, true);
        ToolButton("箭头", "arrow", () => SetTool("arrow", "拖动绘制箭头"));
        ToolButton("矩形", "box", () => SetTool("box", "拖动绘制矩形"));
        ToolButton("文字", "text", () => SetTool("text", "点击图像输入文字"));
        foreach (var pair in new[] { new[] { "ellipse", "椭圆" }, new[] { "pen", "画笔" }, new[] { "number", "序号" },
                                     new[] { "highlight", "高亮" }, new[] { "mosaic", "马赛克" },
                                     new[] { "cover", "实色遮挡" } })
        {
            var name = pair[0];
            var label = pair[1];
            ToolButton(label, name, () => SetTool(name, (name == "number" ? "单击添加" : "拖动绘制") + label));
        }
        ToolButton("忽略差异区域", "ignore", () => SetTool("ignore", "拖动框选要忽略的动态区域"));
        ToolButton("撤销标注", null, Undo);
        body.Dock = DockStyle.Fill;
        body.RowCount = 4;
        body.ColumnCount = 1;
        body.Margin = Padding.Empty;
        body.BackColor = Aurora.Panel;
        canvas.Margin = Padding.Empty;
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.Controls.Add(body, 1, 1);
        var stage = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        tools.Dock = DockStyle.Bottom;
        tools.Padding = new Padding(5, 3, 5, 3);
        tools.AutoSize = true;
        tools.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tools.BackColor = Aurora.Panel;
        tools.WrapContents = true;
        stage.Controls.Add(canvas);
        stage.Controls.Add(tools);
        body.Controls.Add(stage, 0, 0);
        slider.Dock = DockStyle.Fill;
        slider.ValueChanged += (s, e) =>
        {
            canvas.Split = slider.Value;
            canvas.Invalidate();
        };
        body.Controls.Add(slider, 0, 1);
        var notes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        notes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        notes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 45));
        notes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        notes.Controls.Add(
            new Label { Text = "备注", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        note.Multiline = true;
        note.MaxLength = 800;
        note.Dock = DockStyle.Fill;
        note.BorderStyle = BorderStyle.None;
        note.BackColor = Color.FromArgb(26, 62, 60);
        note.ForeColor = Aurora.Light;
        notes.Controls.Add(new JadeField(note));
        body.Controls.Add(notes, 0, 2);
        keys.Dock = DockStyle.Fill;
        keys.Padding = new Padding(12, 0, 0, 0);
        keys.ForeColor = Color.FromArgb(176, 211, 197);
        keys.TextAlign = ContentAlignment.MiddleLeft;
        body.Controls.Add(keys, 0, 3);
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(12, 0, 0, 0);
        status.BackColor = Aurora.Night;
        root.Controls.Add(status, 0, 2);
        root.SetColumnSpan(status, 2);
        canvas.Added += m =>
            Run(() =>
                {
                    m.ColorArgb = prefs.InkArgb;
                    m.Width = m.Kind == "arrow" ? prefs.ArrowWidth : m.Kind == "pen" ? prefs.PenWidth : prefs.BoxWidth;
                    if (m.Kind == "mosaic")
                        m.BlockSize = prefs.MosaicSize;
                    m.TextSize = prefs.TextPixels;
                    review.Info.Marks.Add(m);
                    Changed();
                });
        note.TextChanged += (s, e) =>
        {
            if (review != null)
                review.Info.Note = note.Text;
        };
        note.Leave += (s, e) =>
        {
            if (stored && review != null)
                Run(() => review.Save(baseline));
        };
        InstallTray();
        Shown += (s, e) =>
        {
            tray.Visible = true;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--tray") >= 0)
                BeginInvoke((Action)Hide);
            Bind();
        };
        FormClosing += (s, e) =>
        {
            if (prefs.CloseToTray && !exit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                tray.ShowBalloonTip(1800, "FlyPin", "已收至托盘，双击图标打开。", ToolTipIcon.Info);
            }
        };
        KeyDown += (s, e) =>
        {
            if (note.Focused || !e.Control || review == null)
                return;
            if (e.KeyCode == Keys.Z)
                Run(Undo);
            else if (e.KeyCode == Keys.C)
                Run(CopyImage);
            else if (e.KeyCode == Keys.S)
                Run(Export);
            else
                return;
            e.SuppressKeyPress = true;
        };
        RefreshView();
        status.Text = "拖动选择区域   ·   单击截取窗口   ·   Esc 取消";
    }
    void Reveal()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }
    void RefreshView()
    {
        canvas.Model = review;
        canvas.UpdateState();
        bool active = review != null;
        root.RowStyles[2].Height = active ? 36 : 0;
        status.Visible = active;
        root.ColumnStyles[0].Width = active ? 182 : 0;
        actions.Visible = tools.Visible = active;
        body.RowStyles[1].Height = active && review.After != null ? 38 : 0;
        body.RowStyles[2].Height = active ? 48 : 0;
        body.GetControlFromPosition(0, 2).Visible = active;
        foreach (var b in needsImage)
            b.Enabled = active && ((b != screenTools && !Equals(b.Tag, "live")) || review.Info.Anchor != null);
        note.Enabled = active;
        slider.Visible = review != null && review.After != null;
        title.Text = review == null ? "截图工作台"
                                    : (review.After == null ? "截图" : "前后对照   ·   左侧基准 / 右侧复拍") + "     " +
                                          review.Before.Width + " × " + review.Before.Height;
    }
    void SetTool(string id, string hint)
    {
        foreach (SoftButton b in tools.Controls)
        {
            b.Selected = b.Tag != null && (string)b.Tag == id;
            b.Invalidate();
        }
        canvas.Tool = id;
        status.Text = hint;
        canvas.Cursor = Cursors.Cross;
    }
    internal void Replace(Review r, bool saved)
    {
        stored = false;
        if (review != null)
            review.Dispose();
        review = r;
        note.Text = r.Info.Note;
        stored = saved;
        SetTool("", "");
        canvas.Cursor = Cursors.Default;
        slider.Value = 50;
        RefreshView();
    }
    void NoOverlay(Action action, Func<bool> restoreWorkbench = null)
    {
        bool wasVisible = Visible;
        var previousChat = chat != null && chat.Visible ? chat : null;
        if (previousChat != null)
            previousChat.Hide();
        var shown = pins.FindAll(p => p.Visible);
        foreach (var p in shown)
            p.Hide();
        Hide();
        try
        {
            Thread.Sleep(170);
            action();
        }
        finally
        {
            foreach (var p in shown)
                p.Show();
            if (wasVisible && (restoreWorkbench == null || restoreWorkbench()))
                Reveal();
            if (previousChat != null && !previousChat.IsDisposed)
                previousChat.Show();
        }
    }
    void CaptureNew()
    {
        CaptureCore(false, 0, null);
    }
    void CaptureCore(bool copyOnly, int seconds, Anchor preset, CaptureAction primary = CaptureAction.Edit)
    {
        Review fresh = null;
        CaptureAction action = copyOnly ? CaptureAction.Copy : primary;
        NoOverlay(
            () =>
            {
                if (seconds > 0 && !Countdown(seconds))
                    return;
                Rectangle d = SystemInformation.VirtualScreen;
                using (var frame = Desktop.Grab(d)) using (var sel = new Selector(frame, d, preset, copyOnly, action))
                {
                    if (sel.ShowDialog() != DialogResult.OK)
                        return;
                    action = sel.ActionTaken;
                    fresh = new Review { Before = sel.Cut() };
                    fresh.Info.Anchor = sel.Masked ? null : global::Anchor.Create(sel.Result, sel.Target);
                    fresh.Info.Captured = DateTime.Now;
                }
            },
            () => fresh == null || action != CaptureAction.Ask);
        if (fresh != null)
        {
            try
            {
                CaptureLibrary.Add(fresh, prefs.HistoryLimit, CaptureLibrary.Folder);
            }
            catch (IOException ex)
            {
                JadeDialog.Show("截图可继续使用，但历史保存失败：" + ex.Message);
            }
            if (action != CaptureAction.Edit)
            {
                using (fresh)
                {
                    switch (action)
                    {
                    case CaptureAction.Copy:
                        Clipboard.SetImage(fresh.Before);
                        status.Text = "截图已复制。";
                        break;
                    case CaptureAction.Pin:
                        PinImage(new Bitmap(fresh.Before));
                        break;
                    case CaptureAction.Save:
                        Export(fresh);
                        break;
                    case CaptureAction.Record:
                        RecordRegion(fresh.Info.Anchor);
                        break;
                    case CaptureAction.Ask:
                        AskScreenshot(fresh.Before);
                        break;
                    }
                }
                return;
            }
            Replace(fresh, false);
            Reveal();
            status.Text = "已截图。可标注、复制或保存为基准，稍后复拍。";
        }
    }
    void Changed()
    {
        review.Compare();
        if (stored)
            review.Save(baseline);
        RefreshView();
    }
    void Undo()
    {
        int n = review.Info.Marks.Count;
        if (n > 0)
        {
            review.Info.Marks.RemoveAt(n - 1);
            Changed();
        }
    }
    internal Pin PinImage(Bitmap img)
    {
        var p = new Pin(img);
        pins.Add(p);
        TrackPin(p);
        p.FormClosed += (s, e) => pins.Remove(p);
        p.Show();
        status.Text = "贴图已置顶，拖动可移动，双击或 Esc 关闭。";
        return p;
    }
    void PinClipboard()
    {
        using (var img = Clipboard.GetImage())
        {
            if (img == null)
            {
                if (Clipboard.ContainsText())
                {
                    PinImage(TextCard(Clipboard.GetText()));
                    return;
                }
                throw new Exception("剪贴板内没有图片或文字。");
            }
            PinImage(new Bitmap(img));
        }
    }
    void CopyImage()
    {
        using (var img = review.Image(true)) Clipboard.SetImage(img);
        status.Text = "截图已复制。";
    }
    void CopyFeedback()
    {
        var data = review.Feedback(prefs.FeedbackFormat);
        try
        {
            Clipboard.SetDataObject(data, true, 5, 70);
        }
        finally
        {
            var image = data.GetImage();
            if (image != null)
                image.Dispose();
        }
        status.Text = new[] { "已复制图片与文字，粘贴格式取决于目标应用。", "反馈图已复制。",
                              "反馈文字已复制。" }[prefs.FeedbackFormat];
    }
    void Export()
    {
        Export(review);
    }
    void Export(Review source)
    {
        using (var dialog = new SaveFileDialog {
            InitialDirectory = prefs.ExportDirectory,
            Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|BMP 位图|*.bmp|TIFF 图片|*.tif|GIF 静态图片|*.gif|PDF 文档|*.pdf",
            FileName = "FlyPin-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")
        })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
                using (var image = source.Sheet())
                {
                    if (dialog.FilterIndex == 6)
                        ImagePdf.Save(dialog.FileName, image);
                    else
                        image.Save(dialog.FileName, new[] {
                            ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp, ImageFormat.Tiff, ImageFormat.Gif
                        }[dialog.FilterIndex - 1]);
                }
        }
    }
    void SaveBaseline()
    {
        review.Save(baseline);
        stored = true;
        status.Text = "基准已保存在本机。下次启动可点击「打开上次基准」。";
    }
    void OpenBaseline()
    {
        if (!File.Exists(baseline))
            throw new Exception("还没有保存的基准。");
        Replace(Review.Load(baseline), true);
        status.Text = "已打开本机保存的基准。";
    }
    void Retake()
    {
        Bitmap next = null;
        NoOverlay(() =>
                  { next = GrabAgain(review.Info.Anchor); });
        FinishRetake(next);
    }
    void Rebind()
    {
        Bitmap next = null;
        Anchor anchor = null;
        NoOverlay(() =>
                  {
                      Rectangle d = SystemInformation.VirtualScreen;
                      using (var frame = Desktop.Grab(d)) using (var sel =
                                                                     new Selector(frame, d, review.Info.Anchor, true))
                      {
                          if (sel.ShowDialog() != DialogResult.OK)
                              return;
                          var local = sel.Result;
                          local.Offset(-d.X, -d.Y);
                          if (local.Size != review.Before.Size)
                              throw new Exception("所选区域尺寸与基准不一致。");
                          anchor = global::Anchor.Create(sel.Result, sel.Target);
                          next = frame.Clone(local, PixelFormat.Format32bppArgb);
                      }
                  });
        if (next != null)
        {
            review.Info.Anchor = anchor;
            FinishRetake(next);
        }
    }
    void FinishRetake(Bitmap next)
    {
        var old = review.After;
        review.After = next;
        if (old != null)
            old.Dispose();
        review.Info.Repeated = DateTime.Now;
        Changed();
        status.Text =
            review.Changes.Count == 0 ? "复拍完成，未检出显著差异。" : "橙色标出变化。拖动滑杆对照，或复制图文反馈。";
    }
    internal static Bitmap GrabAgain(Anchor a)
    {
        var r = a.Resolve();
        if (a.Handle != 0)
        {
            var h = new IntPtr(a.Handle);
            Desktop.SetForegroundWindow(h);
            Thread.Sleep(180);
            r = a.Resolve();
            int dx = Math.Min(16, r.Width / 3), dy = Math.Min(16, r.Height / 3);
            foreach (var p in new[] { Desktop.Center(r), new Point(r.Left + dx, r.Top + dy),
                                      new Point(r.Right - 1 - dx, r.Bottom - 1 - dy),
                                      new Point(r.Left + dx, r.Bottom - 1 - dy),
                                      new Point(r.Right - 1 - dx, r.Top + dy) })
                if (Desktop.At(p) != h)
                    throw new Exception("原窗口被遮挡，请将它移到前台后再复拍。");
        }
        return Desktop.Grab(r);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (chat != null)
                chat.Close();
            fullscreenTimer.Dispose();
            if (tray.ContextMenuStrip != null)
                tray.ContextMenuStrip.Dispose();
            tray.Visible = false;
            tray.Dispose();
            if (IsHandleCreated)
            {
                ReleaseKeys();
            }
            foreach (var p in pins.ToArray())
                p.Dispose();
            if (lastPin != null)
                lastPin.Dispose();
            if (review != null)
                review.Dispose();
        }
        base.Dispose(disposing);
    }
}
