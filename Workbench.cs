using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal partial class Canvas : Control
{
    public Review Model;
    public string Tool = "";
    public int Split = 50;
    public bool EditorSky = true;
    internal bool NativeSizePreview;
    public event Action<Mark> Added;
    Rectangle area;
    Point first, last;
    bool drag;
    readonly List<Point> stroke = new List<Point>();
    readonly Image sky;
    readonly SoftButton capture, open;
    public event Action CaptureRequested, OpenRequested;
    internal event Action<Graphics> PaintCaptureGuides;
    readonly bool captureSurface;
    readonly Pin pinSurface;
    internal Canvas(Pin pin) : this(true) { pinSurface = pin; }
    public Canvas() : this(false) {}
    internal Canvas(bool captureSurface)
    {
        this.captureSurface = captureSurface;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Aurora.Night;
        if (captureSurface) return;
        capture = new SoftButton();
        open = new SoftButton();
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
        if (pinSurface != null)
        {
            pinSurface.PaintInkBackground(g);
            var saved = g.Save();
            using (var transform = pinSurface.InkTransform()) g.Transform = transform;
            PaintGesture(g,(float)pinSurface.Zoom);
            g.Restore(saved);
            return;
        }
        if (!captureSurface && (Model == null || EditorSky))
            Aurora.Cover(g, sky, ClientRectangle);
        else if (!captureSurface)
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
        int w = Model.Before.Width, h = Model.Before.Height;
        float z = captureSurface ? 1 : Math.Min((Width - 32f) / w, (Height - 32f) / h);
        if(NativeSizePreview) z=Math.Min(1,z);
        if (z <= 0)
            return;
        if (captureSurface)
        {
            area = new Rectangle(-Left,-Top,w,h);
        }
        else
        {
            using (var shade = new SolidBrush(Color.FromArgb(210, 8, 27, 29))) g.FillRectangle(shade, ClientRectangle);
            area = new Rectangle((Width - (int)(w * z)) / 2, (Height - (int)(h * z)) / 2, Math.Max(1, (int)(w * z)),
                             Math.Max(1, (int)(h * z)));
        }
        var spotDraft = drag && Tool == "spotlight" ? new Mark { Kind = Tool, A = first, B = last } : null;
        Model.DrawSource(g,Model.Before,area,Selected,spotDraft ?? preview,spotDraft != null || duplicating);
        var state = g.Save();
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform((float)area.Width / w, (float)area.Height / h);
        if (Model.After != null)
        {
            var saved = g.Save();
            int divider = w * Split / 100;
            g.SetClip(new Rectangle(divider, 0, w - divider, h));
            Model.DrawSource(g,Model.After,new Rectangle(0,0,w,h),Selected,spotDraft ?? preview,spotDraft != null || duplicating);
            Model.DrawChanges(g);
            g.Restore(saved);
            using (var p = new Pen(Color.Teal, 2 / z)) g.DrawLine(p, divider, 0, divider, h);
        }
        if (Model.After == null)
        {
            using (var sourceMask = captureSurface && Region != null && Model.Info.Marks.Exists(mark => mark.Kind == "magnify")
                ? Region.Clone() : null)
            {
                if (sourceMask != null) sourceMask.Translate(Left,Top);
                Model.DrawMarkPreview(g,Model.Before,Selected,preview,captureSurface ? (Rectangle?)Bounds : null,
                                      duplicating,sourceMask);
            }
        }
        else
        {
            var saved = g.Save();
            int divider = w * Split / 100;
            g.SetClip(new Rectangle(0, 0, divider, h));
            Model.DrawMarkPreview(g, Model.Before, Selected, preview,null,duplicating);
            g.Restore(saved);
            saved = g.Save();
            g.SetClip(new Rectangle(divider, 0, w - divider, h));
            Model.DrawMarkPreview(g, Model.After, Selected, preview,null,duplicating);
            g.Restore(saved);
        }
        PaintGesture(g,z);
        if(PaintCaptureGuides!=null) PaintCaptureGuides(g);
        g.Restore(state);
    }
    void PaintGesture(Graphics g, float z)
    {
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
        PaintSelection(g,z);
        PaintEraser(g,z);
    }
    static readonly Font EmptyTitle = new Font("Microsoft YaHei UI", 32, FontStyle.Bold),
                         HeroBody = new Font("Microsoft YaHei UI", 11);
    // The shared artwork belongs to FlyPin, including when a test or another process hosts a window.
    static readonly Stream brandArtwork = typeof(Canvas).Assembly.GetManifestResourceStream("FlyPin.Brand.ico");
    internal static readonly Icon BrandIcon = new Icon(brandArtwork,32,32);
    static readonly Stream trayArtwork = typeof(Canvas).Assembly.GetManifestResourceStream("FlyPin.Brand.ico");
    internal static readonly Icon TrayIcon = new Icon(trayArtwork,SystemInformation.SmallIconSize);
    Point Map(Point p)
    {
        if (pinSurface != null) return pinSurface.InkPoint(p);
        if (captureSurface)
            return new Point(Left + Math.Max(0,Math.Min(Width-1,p.X)), Top + Math.Max(0,Math.Min(Height-1,p.Y)));
        return new Point(Math.Max(0, Math.Min(Model.Before.Width - 1,
                                              (p.X - area.X) * Model.Before.Width / Math.Max(1, area.Width))),
                         Math.Max(0, Math.Min(Model.Before.Height - 1,
                                              (p.Y - area.Y) * Model.Before.Height / Math.Max(1, area.Height))));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (NodeTool && e.Button == MouseButtons.Right)
        {
            FinishLine();
            return;
        }
        var hitArea = captureSurface ? ClientRectangle : area;
        if (Model == null || Tool == "" || e.Button != MouseButtons.Left || !hitArea.Contains(e.Location))
            return;
        first = last = Map(e.Location);
        Focus();
        if (Tool == "eraser") { BeginErase(e.Location); return; }
        if (Tool == "select") { BeginMove(first); return; }
        if (NodeTool)
        {
            if (stroke.Count == 0 || stroke[stroke.Count-1] != first) stroke.Add(first);
            if (e.Clicks >= 2) FinishLine();
            Invalidate();
            return;
        }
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
        if (Tool == "text" || Tool == "watermark")
        {
            bool watermark = Tool == "watermark";
            string t = JadeDialog.Ask(FindForm(),watermark ? "添加水印" : "添加文字",
                                      watermark ? "输入水印文字" : "要写在图上的文字");
            if (!string.IsNullOrWhiteSpace(t) && Added != null)
                Added(new Mark { Kind = Tool, A = first, B = first, Text = t });
            return;
        }
        drag = true;
        Capture = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (erasing) { SweepErase(e.Location); return; }
        if (moving || (NodeTool && stroke.Count > 0))
        {
            last = Map(e.Location);
            if (moving) preview = Selected.Shifted(first,ConstrainMove(last),Model.Before.Size,node);
            Invalidate();
            return;
        }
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
        if (erasing && e.Button == MouseButtons.Left) { EndErase(e.Location); return; }
        if (moving && e.Button == MouseButtons.Left) { EndMove(Map(e.Location)); return; }
        if (!drag)
            return;
        last = Map(e.Location);
        drag = false;
        Capture = false;
        int minimumSide = Tool == "magnify" ? 2 : Tool == "spotlight" ? 1 : 0;
        if (Math.Abs(last.X-first.X) < minimumSide || Math.Abs(last.Y-first.Y) < minimumSide)
        {
            Invalidate();
            return;
        }
        if (Added != null && (last != first || stroke.Count > 1))
        {
            if (Tool == "pen")
                stroke.Add(last);
            Added(new Mark { Kind = Tool, A = first, B = last, Stroke = Tool == "pen" ? stroke.ToArray() : null });
        }
        Invalidate();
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
    string quickSavedPath;
    readonly List<Pin> pins = new List<Pin>();
    readonly string baseline = Path.Combine(Portable.Data, "baseline.flypin");
    readonly FlowLayoutPanel actions = new FlowLayoutPanel(), tools = new FlowLayoutPanel();
    Review review;
    bool busy, exit, stored;
    readonly List<Button> needsImage = new List<Button>();
    readonly SoftButton undoButton, redoButton, clearButton, deleteButton, styleButton;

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
    SoftButton ToolButton(string label, string id, Action run)
    {
        var button = new SoftButton { Text = label, Tag = id, AutoSize = false, Height = 30,
            Width = TextRenderer.MeasureText(label, Font).Width + 20, Margin = new Padding(2) };
        button.Click += (s, e) => Run(run);
        tools.Controls.Add(button);
        return button;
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
        var openPins = new SoftButton { Text = "打开图片为贴图…", AccessibleName = "打开图片为贴图",
                                        Width = 156, Dock = DockStyle.Right };
        openPins.Click += (s,e) => Run(ChooseImagePins);
        header.Controls.Add(title);
        header.Controls.Add(openPins);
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
        ButtonFor("置顶贴图", () => PinReview(review), true);
        ButtonFor("导出图片…", Export, true);
        ButtonFor("快速保存",()=>OutputReview(false),true);
        ButtonFor("打印…",()=>OutputReview(true),true);
        AddScreenTools();
        ButtonFor("保存为基准", SaveBaseline, true);
        ButtonFor("打开上次基准", OpenBaseline, false);
        ButtonFor("复拍原位置", Retake, true).Tag = "live";
        ButtonFor("重新定位复拍", Rebind, true).Tag = "live";
        ButtonFor("复制图文反馈", CopyFeedback, true);
        ToolButton("选择", "select", () => SetTool("select", "单击选择标注，拖动可移动；选中折线后可拖动节点。"));
        ToolButton("箭头", "arrow", () => SetTool("arrow", "拖动绘制箭头"));
        ToolButton("折线", "polyline", () => SetTool("polyline", "单击添加节点，双击、右键或 Enter 完成，Esc 取消。"));
        ToolButton("曲线", "curve", () => SetTool("curve", "单击添加节点，双击、右键或 Enter 完成，Esc 取消。"));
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
        ToolButton("橡皮擦", "eraser", () => SetTool("eraser", "单击擦除标注，拖动可擦除多项，按 Esc 取消本次擦除。"));
        ToolButton("聚光灯", "spotlight", () => SetTool("spotlight", "拖动框选需要保留亮度的区域。"));
        ToolButton("水印", "watermark", () => SetTool("watermark", "单击图像以放置半透明文字水印。"));
        ToolButton("局部放大", "magnify", () => SetTool("magnify", "拖动绘制放大框，默认将框中心放大两倍。"));
        styleButton = ToolButton("编辑样式", null, EditSelected);
        deleteButton = ToolButton("删除选中", null, DeleteSelected);
        undoButton = ToolButton("撤销标注", null, Undo);
        redoButton = ToolButton("重做", null, Redo);
        clearButton = ToolButton("清空标注", null, ClearMarks);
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
                    prefs.StyleMark(m);
                    review.EditMarks(review.Info.Marks.Count,0,m);
                    Changed();
                });
        canvas.SelectionChanged += RefreshEditButtons;
        canvas.Moved += (old,next,duplicate) => Run(() => {
            review.MoveMark(old,next,duplicate);
            Changed();
        });
        canvas.Erased += () => Run(Changed);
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
                quickSavedPath=null;
                tray.ShowBalloonTip(1800, "FlyPin", "已收至托盘，双击图标打开。", ToolTipIcon.Info);
            }
        };
        RefreshView();
        status.Text = "拖动选择区域   ·   单击截取窗口   ·   Esc 取消";
    }
    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (review == null || note.Focused) return base.ProcessCmdKey(ref message,keys);
        if (canvas.DraftKey(keys)) return true;
        switch (keys)
        {
            case Keys.Control | Keys.Shift | Keys.Z: Run(ClearMarks); break;
            case Keys.Control | Keys.Y: Run(Redo); break;
            case Keys.Control | Keys.Z: Run(Undo); break;
            case Keys.Delete:
            case Keys.Back:
                if (canvas.Selected == null) return base.ProcessCmdKey(ref message,keys);
                Run(DeleteSelected);
                break;
            case Keys.Control | Keys.C: Run(CopyImage); break;
            case Keys.Control | Keys.S: Run(Export); break;
            case Keys.Control | Keys.Shift | Keys.S: Run(()=>OutputReview(false)); break;
            case Keys.Control | Keys.P: Run(()=>OutputReview(true)); break;
            default: return base.ProcessCmdKey(ref message,keys);
        }
        return true;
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
        RefreshEditButtons();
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
        canvas.ResetGesture();
        foreach (SoftButton b in tools.Controls)
        {
            b.Selected = b.Tag != null && (string)b.Tag == id;
            b.Invalidate();
        }
        canvas.Tool = id;
        status.Text = hint;
        canvas.Cursor = id == "select" ? Cursors.Default : Cursors.Cross;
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
        CaptureCore(false, 0, null, chat != null && chat.Visible ? CaptureAction.Ask : CaptureAction.Edit);
    }
    void CaptureCore(bool copyOnly, int seconds, Anchor preset, CaptureAction primary = CaptureAction.Edit)
    {
        Review fresh = null;
        bool fromHistory=false,editedHistory=false;
        Rectangle selectionBounds = Rectangle.Empty;
        CaptureAction action = copyOnly ? CaptureAction.Copy : primary;
        NoOverlay(
            () =>
            {
                if (seconds > 0 && !Countdown(seconds))
                    return;
                Rectangle d = SystemInformation.VirtualScreen;
                using (var frame = Desktop.Grab(d)) using (var sel = new Selector(frame, d, preset, copyOnly, action))
                {
                    sel.TextButtons=prefs.CaptureTextButtons;
                    sel.LayoutSetting=prefs.CaptureToolbarLayout;
                    sel.ToolbarLayoutChanged+=layout=>{
                        var updated=prefs.Copy();
                        updated.CaptureToolbarLayout=layout;
                        updated.Write(Preferences.FilePath);
                        prefs=updated;
                    };
                    if(prefs.CaptureCursor && preset==null) sel.ShowCapturedCursor(true);
                    sel.InkPreferences=prefs;
                    sel.RegionLimit=prefs.RegionHistoryLimit;
                    sel.ToolbarModeChanged+=text=>{
                        var updated=prefs.Copy();
                        updated.CaptureTextButtons=text;
                        updated.Write(Preferences.FilePath);
                        prefs=updated;
                    };
                    if (sel.ShowDialog() != DialogResult.OK)
                        return;
                    action = sel.ActionTaken;
                    selectionBounds = sel.Result;
                    fromHistory=sel.Browsing;
                    editedHistory=fromHistory && sel.HistoryEdited;
                    fresh = sel.CaptureReview();
                    fresh.PendingArchive=true;
                    if(!fromHistory)
                    {
                        fresh.Info.Anchor = sel.Masked ? null : global::Anchor.Create(sel.Result, sel.Target);
                        fresh.Info.Captured = DateTime.Now;
                    }
                }
            },
            () => fresh == null || action != CaptureAction.Ask);
        if (fresh != null)
        {
            try
            {
                if(!fromHistory || editedHistory) CaptureLibrary.Add(fresh, prefs.HistoryLimit, CaptureLibrary.Folder);
            }
            catch (IOException ex)
            {
                JadeDialog.Show("截图可继续使用，但历史保存失败：" + ex.Message);
            }
            try { if(!fromHistory) RegionHistory.Remember(selectionBounds,prefs.RegionHistoryLimit); }
            catch(IOException ex) { JadeDialog.Show("选区位置保存失败："+ex.Message,"截图历史"); }
            catch(UnauthorizedAccessException ex) { JadeDialog.Show("选区位置保存失败："+ex.Message,"截图历史"); }
            if (action != CaptureAction.Edit)
            {
                using (fresh)
                using (var rendered = (fresh.After!=null || fresh.Info.Marks.Count!=0) &&
                    (action==CaptureAction.Copy || action==CaptureAction.QuickSave || action==CaptureAction.Print ||
                     action==CaptureAction.Ask || action==CaptureAction.CopyText) ? fresh.Image(true) : null)
                {
                    var pixels=rendered ?? fresh.Before;
                    switch (action)
                    {
                    case CaptureAction.Copy:
                        Archive(fresh,ArchiveEvent.Copy,pixels);
                        Pin.CopyToClipboard(pixels);
                        status.Text = "截图已复制。";
                        break;
                    case CaptureAction.Pin:
                        PinReview(fresh).Bounds = selectionBounds;
                        break;
                    case CaptureAction.Save:
                        Export(fresh);
                        break;
                    case CaptureAction.QuickSave:
                        Archive(fresh,ArchiveEvent.Save,pixels);
                        SaveQuickImage(pixels);
                        break;
                    case CaptureAction.Print:
                        ImageOutput.Print(this,pixels);
                        break;
                    case CaptureAction.Record:
                        RecordRegion(fresh.Info.Anchor, selectionBounds);
                        break;
                    case CaptureAction.Long:
                        StartLongCapture(fresh.Info.Anchor,prefs.LongHorizontal);
                        break;
                    case CaptureAction.Ask:
                        AskScreenshot(pixels);
                        break;
                    case CaptureAction.CopyText:
                        Archive(fresh,ArchiveEvent.Ocr,pixels);
                        RecognizeImage(pixels,false,true);
                        break;
                    case CaptureAction.Translate:
                        TranslateImage(fresh);
                        break;
                    }
                }
                return;
            }
            Archive(fresh,ArchiveEvent.Edit);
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
        canvas.ResetGesture();
        if (review.UndoMark()) Changed();
    }
    void Redo()
    {
        canvas.ResetGesture();
        if (review.RedoMark()) Changed();
    }
    void ClearMarks()
    {
        canvas.ResetGesture();
        if (review.Info.Marks.Count == 0) return;
        review.EditMarks(0,review.Info.Marks.Count);
        Changed();
        status.Text = "标注已清空，按 Ctrl+Z 可恢复。";
    }
    void DeleteSelected()
    {
        if (canvas.Selected == null) return;
        int index=review.Info.Marks.IndexOf(canvas.Selected);
        canvas.ResetGesture();
        if (index >= 0) { review.EditMarks(index,1); Changed(); }
    }
    void RefreshEditButtons()
    {
        undoButton.Enabled = review != null && review.CanUndo;
        redoButton.Enabled = review != null && review.CanRedo;
        clearButton.Enabled = review != null && review.Info.Marks.Count > 0;
        deleteButton.Enabled = canvas.Selected != null;
        styleButton.Enabled = canvas.Selected != null && canvas.Selected.CanEditStyle;
    }
    Pin AddPin(Bitmap img)
    {
        var p = new Pin(img);
        p.QuickSaveImage=SaveQuickImage;
        pins.Add(p);
        TrackPin(p);
        p.FormClosed += (s, e) => pins.Remove(p);
        return p;
    }
    internal Pin PinImage(Bitmap img)
    {
        var p = AddPin(img);
        p.Show();
        status.Text = "贴图已置顶，拖动可移动，双击或 Esc 关闭。";
        return p;
    }
    Pin PinReview(Review source)
    {
        Archive(source,ArchiveEvent.Pin);
        if (source.After != null) return PinImage(source.Image(true));
        var pin = AddPin((Bitmap)source.Before.Clone());
        pin.LoadMarks(source.Info.Marks);
        pin.Show();
        status.Text = "贴图已置顶。按空格可继续标注。";
        return pin;
    }
    void PinClipboard()
    {
        PinData(Clipboard.GetDataObject());
    }
    void CopyImage()
    {
        using (var img = review.Image(true))
        {
            Archive(review,ArchiveEvent.Copy,img);
            Pin.CopyToClipboard(img);
        }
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
    void OutputReview(bool print)
    {
        using(var image=review.Sheet())
        {
            if(print) ImageOutput.Print(this,image);
            else {Archive(review,ArchiveEvent.Save,image);SaveQuickImage(image);}
        }
    }
    void SaveQuickImage(Bitmap image)
    {
        string file=ImageOutput.QuickSave(image,prefs);
        status.Text="已保存："+file;
        if(!prefs.QuickNotify) return;
        quickSavedPath=file;
        tray.ShowBalloonTip(2500,"截图已保存，点击定位文件",file,ToolTipIcon.Info);
    }
    void Export()
    {
        Export(review);
    }
    void Export(Review source)
    {
        Archive(source,ArchiveEvent.Save);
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
            if (!Desktop.RegionVisible(r,a.Handle))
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
            closedPins.Clear();
            if (review != null)
                review.Dispose();
        }
        base.Dispose(disposing);
    }
}
