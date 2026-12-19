using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows.Forms;

internal sealed partial class Pin : CapturePrivateForm
{
    Bitmap original;
    Bitmap oriented;
    LivePin live;
    readonly ContextMenuStrip menu;
    readonly ToolStripMenuItem copyImageItem;
    readonly ToolStripMenuItem effects, top, lockedItem, throughItem, thumbnailItem, grayItem, inverseItem;
    int rotation, brightness;
    bool mirror, gray, inverse, locked, through, selecting, suppressMenu;
    Rectangle crop, dragRegion;
    Point down;
    Rectangle startCrop;
    Point resizeEdge, resizeOrigin;
    Rectangle resizeStart;
    bool panning, moving;
    double normalOpacity = 1, defaultOpacity = 1;
    double? previousZoom, previousOpacity;
    readonly Timer hover = new Timer { Interval = 130 };
    AuroraWindow exitBar;
    Label moveThroughPin;
    public bool DoubleClickCloses = true;
    internal event Action IsolateRequested;
    internal bool Through
    {
        get {
            return through;
        }
    }
    Bitmap Source
    {
        get {
            return oriented ?? animationFrame ?? original;
        }
    }
    Rectangle View
    {
        get {
            return crop.IsEmpty ? new Rectangle(Point.Empty, Source.Size) : crop;
        }
    }
    public Pin(Bitmap image)
    {
        AutoScaleMode = AutoScaleMode.None;
        original = image;
        TopMost = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        MinimumSize = new Size(1, 1);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = Aurora.Night;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        ResizeView(Math.Min(1, Math.Min(work.Width * .85 / image.Width, work.Height * .85 / image.Height)));
        menu = new CapturePrivateMenu { ShowImageMargin = false,           ShowCheckMargin = true,
                                      Renderer = new JadeMenuRenderer(), BackColor = Aurora.Panel,
                                      ForeColor = Aurora.Light,          Font = AuroraWindow.UiFont };
        ContextMenuStrip = menu;
        var recognize = Submenu("识别");
        ActionItem(recognize.DropDownItems, "文字", "Shift+C", RecognizePin);
        ActionItem(recognize.DropDownItems, "二维码 / 条码", "", ReadPinCode);
        var translate = ActionItem(menu.Items, "翻译", "Ctrl+Q", () => TranslatePin(null));
        var languages = Submenu("翻译为");
        for (int i = 0; i < YoudaoTranslation.Names.Length; i++)
        {
            string language = YoudaoTranslation.Languages[i];
            ActionItem(languages.DropDownItems, YoudaoTranslation.Names[i], "", () => TranslatePin(language));
        }
        menu.Items.Add(new ToolStripSeparator());
        var freeze = ActionItem(menu.Items, "转为图片贴图", "", Freeze);
        var playback = ActionItem(menu.Items,"暂停动图","",()=>{
            animationPaused=!animationPaused;
            UpdateAnimationTimer();
        });
        effects = new ToolStripMenuItem("图像处理");
        menu.Items.Add(effects);
        effects.DropDown.Renderer = menu.Renderer;
        string[] names = { "重置处理", "向右旋转", "向左旋转", "水平翻转", "垂直翻转",
                           "黑白",     "反色",     "提高亮度", "降低亮度" };
        for (int i = 1; i <= 8; i++)
        {
            int index = i;
            var item = ActionItem(effects.DropDownItems, names[i], i.ToString(), () => Effect(index));
            if (i == 5)
                grayItem = item;
            if (i == 6)
                inverseItem = item;
        }
        ActionItem(effects.DropDownItems, names[0], "0", () => Effect(0));
        effects.DropDownItems.Add(new ToolStripSeparator());
        ActionItem(effects.DropDownItems, "复制原图", "", () => Copy(true));
        ActionItem(effects.DropDownItems, "原图另存为…", "", () => Save(true));
        ActionItem(effects.DropDownItems, "原始大小", "", () => ResizeView(1));
        var resetView = ActionItem(effects.DropDownItems, "切换原始视图", "中键", ToggleOriginalView);
        copyImageItem = ActionItem(menu.Items, "复制当前图像", "Ctrl+C", () => Copy(false));
        ActionItem(menu.Items, "当前图像另存为…", "Ctrl+S", () => Save(false));
        var output = Submenu("更多操作");
        ActionItem(output.DropDownItems,"快速保存","Ctrl+Shift+S",()=>OutputPin(false));
        ActionItem(output.DropDownItems,"打印…","Ctrl+P",()=>OutputPin(true));
        throughItem = ActionItem(output.DropDownItems, "鼠标穿透", "", () => SetThrough(true));
        menu.Items.Add(new ToolStripSeparator());
        var annotate = ActionItem(menu.Items, "标注", "空格", TogglePinEditor);
        var showMarks = ActionItem(menu.Items, "隐藏标注", "H", ToggleMarkVisibility);
        var shadowItem = ActionItem(menu.Items, "窗口阴影", "Y", ToggleShadow);
        top = ActionItem(menu.Items, "窗口置顶", "T", () => TopMost = !TopMost);
        var solo = ActionItem(menu.Items, "隐藏其他贴图", "V", Isolate);
        menu.Items.Add(new ToolStripSeparator());
        var groups = Submenu("移动到贴图组");
        thumbnailItem = ActionItem(menu.Items, "缩略图模式", "R", ToggleCrop);
        ActionItem(menu.Items, "设置标题", "F2", RenamePin);
        lockedItem = ActionItem(menu.Items, "锁定", "L", () => locked = !locked);
        ActionItem(menu.Items, "关闭", "Esc", Close);
        ActionItem(menu.Items, "销毁", "Shift+Esc", DestroyPin);
        menu.Opening += (s, e) =>
        {
            shadowItem.Checked = shadowEnabled;
            solo.Checked = IsSolo != null && IsSolo();
            groups.Visible = FillGroups != null;
            if (FillGroups != null) FillGroups(groups);
            translate.Visible = languages.Visible = CanRecognize && Translation != null;
            top.Checked = TopMost;
            lockedItem.Checked = locked;
            throughItem.Checked = through;
            thumbnailItem.Checked = !crop.IsEmpty;
            freeze.Visible = live != null || animation!=null;
            playback.Visible=animation!=null;
            playback.Text=animationPaused ? "播放动图" : "暂停动图";
            annotate.Visible = CanAnnotate;
            recognize.Visible = CanRecognize;
            resetView.Enabled = !locked && files == null;
            annotate.Checked = EditingPin;
            showMarks.Visible = CanAnnotate;
            showMarks.Enabled = ink.Info.Marks.Count != 0;
            showMarks.Checked = marksHidden;
            effects.Enabled = thumbnailItem.Enabled = live == null && files == null;
            grayItem.Checked = gray;
            inverseItem.Checked = inverse;
        };
        hover.Tick += (s, e) => PositionExitBar();
        LocationChanged += (s,e) => { PositionInkBar(); SyncGlow(); };
        SizeChanged += (s,e) => { PositionInkBar(); SyncGlow(); };
    }
    ToolStripMenuItem ActionItem(ToolStripItemCollection items, string label, string hint, Action action)
    {
        var item = new ToolStripMenuItem(label) { ShortcutKeyDisplayString = hint };
        item.Click += (s, e) => Guard(action);
        items.Add(item);
        return item;
    }
    void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            JadeDialog.Show(this, ex.Message, "贴图");
        }
    }
    void Isolate()
    {
        if (IsolateRequested != null)
            IsolateRequested();
    }
    void Freeze()
    {
        if (animation!=null)
        {
            var still = (Bitmap)(animationFrame ?? original).Clone();
            DisposeAnimation();
            original.Dispose();
            original=still;
            RefreshOrientation();
            Invalidate();
            return;
        }
        if (live == null)
            return;
        var frame = live.CaptureFrame();
        live.Dispose();
        live = null;
        original.Dispose();
        original = frame;
        Invalidate();
    }
    internal bool IsLive
    {
        get {
            return live != null;
        }
    }
    Bitmap savedOriginal;
    byte[] savedPhoto;
    internal PinRecord Record()
    {
        var r = new PinRecord { Bounds = Bounds,   Crop = crop,       Rotation = rotation,     Brightness = brightness,
                                Mirror = mirror,   Gray = gray,       Inverse = inverse,       Locked = locked,
                                Through = through, TopMost = TopMost, Shadow = shadowEnabled, Title = customTitle, Opacity = normalOpacity, Visible = Visible };
        r.Files = files;
        r.Marks = ink.Info.Marks.Count == 0 ? null : ink.Info.Marks.ConvertAll(m => m.Copy()).ToArray();
        r.MarksHidden = marksHidden;
        r.Animation = animation==null ? null : animation.Bytes;
        r.AnimationPaused=animation!=null && animationPaused;
        if (r.AnimationPaused) r.AnimationFrame=animation.Frame;
        r.SelectedFile = selectedFile;
        r.ColorText = colorText;
        if (plainText != null) r.TextUtf8 = System.Text.Encoding.UTF8.GetBytes(plainText);
        if (savedOriginal != original)
        {
            using (var stream = new MemoryStream())
            using (var copy = (Bitmap)original.Clone())
            {
                copy.Save(stream, ImageFormat.Png);
                savedPhoto = stream.ToArray();
            }
            savedOriginal = original;
        }
        r.Photo = savedPhoto;
        return r;
    }
    internal void Restore(PinRecord r)
    {
        Color color;
        if (r.Files != null && r.Files.Length > 0)
        {
            ConfigureFiles(r.Files,r.SelectedFile);
            var refreshed = PinCards.FilesCard(files,selectedFile);
            original.Dispose();
            original = refreshed;
        }
        else if (PinColor.TryParse(r.ColorText,out color)) ConfigureColor(r.ColorText,color);
        else if (r.TextUtf8 != null && r.TextUtf8.Length > 0) ConfigureText(System.Text.Encoding.UTF8.GetString(r.TextUtf8));
        rotation = r.Rotation & 3;
        brightness = Math.Max(-10, Math.Min(10, r.Brightness));
        mirror = r.Mirror;
        gray = r.Gray;
        inverse = r.Inverse;
        marksHidden = r.MarksHidden;
        LoadMarks(r.Marks);
        crop = Rectangle.Intersect(new Rectangle(Point.Empty, Source.Size), r.Crop);
        if (crop.Width <= 0 || crop.Height <= 0)
            crop = Rectangle.Empty;
        locked = r.Locked;
        if (!string.IsNullOrWhiteSpace(r.Title)) Text = customTitle = r.Title;
        if (shadowEnabled != r.Shadow) ToggleShadow();
        TopMost = r.TopMost;
        normalOpacity = Math.Max(.1, Math.Min(1, r.Opacity));
        Opacity = normalOpacity;
        StartPosition = FormStartPosition.Manual;
        Bounds = r.Bounds;
        if (!Array.Exists(Screen.AllScreens,
                          screen => Rectangle.Intersect(Bounds, screen.WorkingArea).Width >= Math.Min(16, Width) &&
                                    Rectangle.Intersect(Bounds, screen.WorkingArea).Height >= Math.Min(16, Height)))
            Location = Screen.PrimaryScreen.WorkingArea.Location;
        SetThrough(r.Through);
    }
    internal void UpdateDefaultOpacity(double opacity)
    {
        if (Math.Abs(opacity - defaultOpacity) > .0001)
            SetDefaultOpacity(opacity);
    }
    public void Follow(Anchor anchor)
    {
        live = new LivePin(Handle, anchor, ClientSize);
        SizeChanged += (s, e) =>
        {
            if (live != null)
                live.Resize(ClientSize);
        };
    }
    internal void SetDefaultOpacity(double opacity)
    {
        defaultOpacity = normalOpacity = opacity;
        Opacity = through ? Math.Min(.5, opacity) : opacity;
    }
    internal double Zoom
    {
        get {
            return ClientSize.Width / (double)View.Width;
        }
    }
    void ResizeView(double zoom)
    {
        ClientSize =
            new Size(Math.Max(1, (int)Math.Round(View.Width * zoom)), Math.Max(1, (int)Math.Round(View.Height * zoom)));
        Invalidate();
    }
    void Effect(int action)
    {
        if (live != null || files != null)
            return;
        double zoom = Zoom;
        switch (action)
        {
        case 5:
            gray = !gray;
            break;
        case 6:
            inverse = !inverse;
            break;
        case 7:
            brightness = Math.Min(10, brightness + 1);
            break;
        case 8:
            brightness = Math.Max(-10, brightness - 1);
            break;
        default:
            int w = Source.Width, h = Source.Height;
            var r = crop;
            switch (action)
            {
            case 0:
                rotation = brightness = 0;
                mirror = gray = inverse = false;
                crop = Rectangle.Empty;
                SetDefaultOpacity(defaultOpacity);
                break;
            case 1:
            case 2:
                int turn = action == 1 ? 1 : -1;
                rotation = (rotation + (mirror ? -turn : turn) + 4) % 4;
                if (!r.IsEmpty)
                    crop =
                        new Rectangle(turn > 0 ? h - r.Bottom : r.Y, turn > 0 ? r.X : w - r.Right, r.Height, r.Width);
                break;
            case 3:
            case 4:
                mirror = !mirror;
                if (action == 4)
                    rotation = (rotation + 2) % 4;
                if (!r.IsEmpty)
                    crop = action == 3 ? new Rectangle(w - r.Right, r.Y, r.Width, r.Height)
                                       : new Rectangle(r.X, h - r.Bottom, r.Width, r.Height);
                break;
            }
            RefreshOrientation();
            ResizeView(zoom);
            break;
        }
        Invalidate(true);
    }
    void RefreshOrientation()
    {
        Bitmap next = null;
        if (!marksHidden && ink.Info.Marks.Count != 0)
        {
            next = ink.Image(false);
        }
        if (rotation != 0 || mirror)
        {
            if (next == null) next = (Bitmap)(animationFrame ?? original).Clone();
            next.RotateFlip((RotateFlipType)(rotation + (mirror ? 4 : 0)));
        }
        if (oriented != null)
            oriented.Dispose();
        oriented = next;
    }
    void Draw(Graphics g, Rectangle bounds, float alpha, Bitmap frame = null)
    {
        float sign = inverse ? -1f : 1f, offset = (inverse ? 1f : 0f) + brightness / 10f;
        var matrix = new ColorMatrix();
        if (gray)
        {
            matrix.Matrix00 = matrix.Matrix01 = matrix.Matrix02 = .299f * sign;
            matrix.Matrix10 = matrix.Matrix11 = matrix.Matrix12 = .587f * sign;
            matrix.Matrix20 = matrix.Matrix21 = matrix.Matrix22 = .114f * sign;
        }
        else
            matrix.Matrix00 = matrix.Matrix11 = matrix.Matrix22 = sign;
        matrix.Matrix40 = matrix.Matrix41 = matrix.Matrix42 = offset;
        matrix.Matrix33 = alpha;
        var view = View;
        using (var attributes = new ImageAttributes())
        {
            attributes.SetColorMatrix(matrix);
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(frame ?? Source, bounds, view.X, view.Y, view.Width, view.Height, GraphicsUnit.Pixel,
                        attributes);
        }
    }
    public Bitmap Snapshot()
    {
        if ((long)ClientSize.Width * ClientSize.Height > 100000000)
            throw new InvalidOperationException("当前尺寸过大，请缩小贴图后导出，或选择原图。");
        if(live==null && normalOpacity==1 && brightness==0 && !gray && !inverse && ClientSize==View.Size)
            return Source.Clone(View,PixelFormat.Format32bppArgb);
        var result = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var frame = live == null ? null : live.CaptureFrame()) using (var g = Graphics.FromImage(result))
                Draw(g, new Rectangle(Point.Empty, result.Size), (float)normalOpacity, frame);
        }
        catch
        {
            result.Dispose();
            throw;
        }
        return result;
    }
    internal Action<Pin, Bitmap> TextRecognition;
    bool CanRecognize { get { return TextRecognition != null && files == null && plainText == null && colorText == null; } }

    void RecognizePin()
    {
        if (!CanRecognize) return;
        // Preserve source resolution when a pin is reduced for viewing.
        using (var image = PinInput())
            TextRecognition(this, image);
    }

    void ToggleOriginalView()
    {
        if (locked || files != null) return;
        if (previousZoom.HasValue)
        {
            ResizeView(previousZoom.Value);
            normalOpacity = previousOpacity.Value;
            previousZoom = previousOpacity = null;
        }
        else
        {
            previousZoom = Zoom;
            previousOpacity = normalOpacity;
            ResizeView(1);
            normalOpacity = 1;
        }
        Opacity = normalOpacity;
    }
    void Copy(bool raw)
    {
        using (var image = raw ? (Bitmap)(animationFrame ?? original).Clone() : Snapshot()) CopyToClipboard(image);
    }
    internal static void CopyToClipboard(Bitmap image)
    {
        using (var png = new MemoryStream())
            Clipboard.SetDataObject(CopyFormats(image, png), true, 5, 70);
    }
    internal static DataObject CopyFormats(Bitmap image, Stream png)
    {
        image.Save(png, ImageFormat.Png);
        png.Position = 0;
        var data = new DataObject();
        data.SetImage(image);
        data.SetData("PNG", false, png);
        return data;
    }
    internal Action<Bitmap> QuickSaveImage;
    void OutputPin(bool print)
    {
        using(var image=Snapshot())
        {
            if(print) ImageOutput.Print(this,image);
            else if(QuickSaveImage!=null) QuickSaveImage(image);
            else ImageOutput.QuickSave(image,new Preferences());
        }
    }
    void Save(bool raw)
    {
        using(var image=raw ? (Bitmap)(animationFrame ?? original).Clone() : Snapshot())
            ImageSaveWindow.Save(this,image,"",raw?"贴图原图":"贴图");
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Draw(e.Graphics, ClientRectangle, 1);
        if (selecting && !dragRegion.IsEmpty)
            using (var pen = new Pen(Aurora.Mint, 2)) e.Graphics.DrawRectangle(pen, dragRegion);
    }
    Point Pixel(Point p)
    {
        var v = View;
        return new Point(v.X + (int)Math.Round((double)p.X * v.Width / ClientSize.Width),
                         v.Y + (int)Math.Round((double)p.Y * v.Height / ClientSize.Height));
    }
    void ChangeCrop(Rectangle next)
    {
        var old = View;
        double zoom = Zoom;
        crop = next;
        if (!locked)
            Location = new Point(Left + (int)Math.Round((View.X - old.X) * zoom),
                                 Top + (int)Math.Round((View.Y - old.Y) * zoom));
        ResizeView(zoom);
    }
    void ToggleCrop()
    {
        if (live != null || files != null)
            return;
        if (!crop.IsEmpty)
        {
            ChangeCrop(Rectangle.Empty);
            return;
        }
        var v = View;
        int w = Math.Min(v.Width, Math.Max(1, (int)(160 / Zoom))),
            h = Math.Min(v.Height, Math.Max(1, (int)(100 / Zoom)));
        var point = ClientRectangle.Contains(PointToClient(Cursor.Position)) ? Pixel(PointToClient(Cursor.Position))
                                                                             : new Point(v.Width / 2, v.Height / 2);
        ChangeCrop(new Rectangle(Math.Max(0, Math.Min(v.Width - w, point.X - w / 2)),
                                 Math.Max(0, Math.Min(v.Height - h, point.Y - h / 2)), w, h));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        down = e.Location;
        moving = false;
        if (files != null && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right))
        {
            int y = Pixel(e.Location).Y - PinCards.Header;
            if (y >= 0 && y < PinCards.Row * PinCards.PageSize)
                SelectFile(selectedFile / PinCards.PageSize * PinCards.PageSize + y / PinCards.Row);
        }
        if (e.Button == MouseButtons.Right && live == null && files == null)
        {
            selecting = true;
            dragRegion = Rectangle.Empty;
            Capture = true;
        }
        if (e.Button == MouseButtons.Left && !locked)
        {
            startCrop = crop;
            panning = !crop.IsEmpty && (ModifierKeys & Keys.Shift) != 0;
            resizeEdge = panning ? Point.Empty : EdgeAt(e.Location);
            resizeOrigin = PointToScreen(e.Location);
            resizeStart = Bounds;
            moving = true;
            Capture = true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture)
        {
            var edge = EdgeAt(e.Location);
            Cursor = edge.X == 0 ? (edge.Y == 0 ? Cursors.Default : Cursors.SizeNS)
                   : edge.Y == 0 ? Cursors.SizeWE : edge.X == edge.Y ? Cursors.SizeNWSE : Cursors.SizeNESW;
            return;
        }
        if (selecting)
        {
            dragRegion =
                Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(down.X, e.X), Math.Min(down.Y, e.Y),
                                                                        Math.Max(down.X, e.X), Math.Max(down.Y, e.Y)));
            Invalidate();
        }
        else if (panning)
        {
            crop.X = Math.Max(0, Math.Min(Source.Width - crop.Width, startCrop.X - (int)((e.X - down.X) / Zoom)));
            crop.Y = Math.Max(0, Math.Min(Source.Height - crop.Height, startCrop.Y - (int)((e.Y - down.Y) / Zoom)));
            Invalidate();
        }
        else if (!resizeEdge.IsEmpty && !locked)
        {
            var screen = PointToScreen(e.Location);
            var view = View.Size;
            double dx = (screen.X - resizeOrigin.X) * resizeEdge.X;
            double dy = (screen.Y - resizeOrigin.Y) * resizeEdge.Y;
            // Project diagonal drags onto the image diagonal to preserve the aspect ratio.
            double width = resizeEdge.X == 0 ? 0 : view.Width;
            double height = resizeEdge.Y == 0 ? 0 : view.Height;
            double zoom = resizeStart.Width / (double)view.Width + (dx*width + dy*height)/(width*width + height*height);
            zoom = Math.Max(.1, Math.Min(8, zoom));
            var size = new Size(Math.Max(1,(int)Math.Round(view.Width*zoom)), Math.Max(1,(int)Math.Round(view.Height*zoom)));
            var x = resizeEdge.X < 0 ? resizeStart.Right - size.Width : resizeStart.Left;
            var y = resizeEdge.Y < 0 ? resizeStart.Bottom - size.Height : resizeStart.Top;
            if (resizeEdge.X == 0) x += (resizeStart.Width-size.Width)/2;
            if (resizeEdge.Y == 0) y += (resizeStart.Height-size.Height)/2;
            Bounds = new Rectangle(new Point(x,y),size);
            Invalidate();
        }
        else if (moving && !locked)
            Location = new Point(Left + e.X - down.X, Top + e.Y - down.Y);
    }
    Point EdgeAt(Point p)
    {
        if (locked || through || EditingPin || files != null || (ModifierKeys & Keys.Shift) != 0)
            return Point.Empty;
        int x = Math.Min(6,ClientSize.Width/4), y = Math.Min(6,ClientSize.Height/4);
        return new Point(p.X < x ? -1 : p.X >= ClientSize.Width-x ? 1 : 0,
                         p.Y < y ? -1 : p.Y >= ClientSize.Height-y ? 1 : 0);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Middle) ToggleOriginalView();
        if (selecting)
        {
            selecting = false;
            if (dragRegion.Width >= 4 && dragRegion.Height >= 4)
            {
                Point a = Pixel(dragRegion.Location), b = Pixel(new Point(dragRegion.Right, dragRegion.Bottom));
                var r = Rectangle.FromLTRB(a.X, a.Y, Math.Min(Source.Width, Math.Max(a.X + 1, b.X)),
                                           Math.Min(Source.Height, Math.Max(a.Y + 1, b.Y)));
                if (r.Width > 0 && r.Height > 0)
                {
                    suppressMenu = true;
                    ChangeCrop(r);
                }
            }
        }
        moving = panning = Capture = false;
        resizeEdge = Point.Empty;
        Invalidate();
        base.OnMouseUp(e);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left)
            return;
        if ((ModifierKeys & Keys.Shift) != 0)
            ToggleCrop();
        else if (!locked && DoubleClickCloses)
            Close();
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomByWheel(e.Delta);
    }
    internal void ZoomByWheel(int delta)
    {
        double steps = delta / 120.0;
        if (!crop.IsEmpty && ModifierKeys == Keys.Shift)
        {
            crop.Y = Math.Max(0, Math.Min(Source.Height - crop.Height,
                crop.Y - (int)Math.Round(steps * Math.Max(8, crop.Height / 5))));
            Invalidate();
            return;
        }
        previousZoom = previousOpacity = null;
        if ((ModifierKeys & Keys.Control) != 0)
        {
            normalOpacity = Math.Min(1, Math.Max(.1, normalOpacity + .05 * steps));
            Opacity = normalOpacity;
        }
        else
        {
            var point = PointToClient(Cursor.Position);
            double x = (double)point.X / Math.Max(1, ClientSize.Width), y = (double)point.Y / Math.Max(1, ClientSize.Height);
            var before = ClientSize;
            ResizeView(Math.Max(.1, Math.Min(8, Zoom + steps * ((ModifierKeys & Keys.Alt) != 0 ? .01 : .1))));
            if (!locked && x >= 0 && x <= 1 && y >= 0 && y <= 1)
                Location = new Point(Left - (int)Math.Round((ClientSize.Width - before.Width) * x),
                                     Top - (int)Math.Round((ClientSize.Height - before.Height) * y));
        }
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == Keys.Y) { ToggleShadow(); return true; }
        if (keys == Keys.F2) { Guard(RenamePin); return true; }
        if (keys == (Keys.Shift | Keys.Escape)) { if (!locked) Guard(DestroyPin); return true; }
        if (keys == (Keys.Control | Keys.Q) && CanRecognize && Translation != null)
        {
            Guard(() => TranslatePin(null));
            return true;
        }
        if (HandleInkKey(keys)) return true;
        if (keys == (Keys.Shift | Keys.C) && CanRecognize)
        {
            Guard(RecognizePin);
            return true;
        }
        if (keys == (Keys.Control | Keys.C))
        {
            if (files != null) Guard(() => CopyFiles(false));
            else if (colorText != null) Guard(() => Clipboard.SetText(colorText));
            else if (plainText != null) Guard(() => Clipboard.SetText(plainText));
            else Guard(() => Copy(false));
            return true;
        }
        if (files != null && (keys == Keys.PageUp || keys == Keys.PageDown))
        {
            Guard(() => TurnPage(keys == Keys.PageUp ? -1 : 1));
            return true;
        }
        if (keys == (Keys.Control | Keys.S))
        {
            Guard(() => Save(false));
            return true;
        }
        if(keys==(Keys.Control|Keys.Shift|Keys.S) || keys==(Keys.Control|Keys.P))
        {
            Guard(()=>OutputPin(keys==(Keys.Control|Keys.P)));
            return true;
        }
        if (keys >= Keys.NumPad0 && keys <= Keys.NumPad8)
            keys = Keys.D0 + (keys - Keys.NumPad0);
        if (keys >= Keys.D0 && keys <= Keys.D8)
        {
            Guard(() => Effect(keys - Keys.D0));
            return true;
        }
        switch (keys)
        {
        case Keys.V:
            Isolate();
            return true;
        case Keys.T:
            TopMost = !TopMost;
            return true;
        case Keys.L:
            locked = !locked;
            return true;
        case Keys.R:
            ToggleCrop();
            return true;
        case Keys.Escape:
            if (!locked)
                Close();
            return true;
        case Keys.Left:
        case Keys.Right:
        case Keys.Up:
        case Keys.Down:
            if (!locked)
                Location = new Point(Left + (keys == Keys.Left    ? -1
                                             : keys == Keys.Right ? 1
                                                                  : 0),
                                     Top + (keys == Keys.Up     ? -1
                                            : keys == Keys.Down ? 1
                                                                : 0));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }
    [DllImport("user32")]
    static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    internal void SetThrough(bool enabled)
    {
        if (through == enabled)
            return;
        if (enabled) EndPinEditor();
        through = enabled;
        Opacity = through ? Math.Min(.5, normalOpacity) : normalOpacity;
        int style = GetWindowLong(Handle, -20);
        SetWindowLong(Handle, -20, through ? style | 0x80000 | 0x20 : style & ~0x20);
        if (through)
        {
            hover.Start();
            PositionExitBar();
        }
        else
        {
            hover.Stop();
            if (exitBar != null)
                exitBar.Hide();
        }
    }
    sealed class RecoveryBar : AuroraWindow
    {
        protected override bool ShowWithoutActivation
        {
            get {
                return true;
            }
        }
        protected override CreateParams CreateParams
        {
            get {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000;
                return p;
            }
        }
    }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        SyncGlow();
        if (!Visible && exitBar != null)
            exitBar.Hide();
        if (inkBar != null)
        {
            if (!Visible) inkBar.Hide();
            else if (!inkBar.Visible) { PositionInkBar(); inkBar.Show(this); }
        }
    }
    void PositionExitBar()
    {
        if (!Visible || ((moveThroughPin == null || !moveThroughPin.Capture) && !Bounds.Contains(Cursor.Position) &&
                         (exitBar == null || !exitBar.Visible || !exitBar.Bounds.Contains(Cursor.Position))))
        {
            if (exitBar != null)
                exitBar.Hide();
            return;
        }
        if (exitBar == null)
        {
            exitBar = new RecoveryBar { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                                        StartPosition = FormStartPosition.Manual, ClientSize = new Size(156, 34) };
            var done = new SoftButton { Text = "退出鼠标穿透", Dock = DockStyle.Fill };
            done.Click += (s, e) => SetThrough(false);
            moveThroughPin = new Label { Name = "moveThroughPin", AccessibleName = "拖动贴图", Text = "⠿",
                Dock = DockStyle.Left, Width = 27, ForeColor = Aurora.Light, BackColor = Aurora.Panel,
                Cursor = Cursors.SizeAll, TextAlign = ContentAlignment.MiddleCenter };
            Point dragOffset = Point.Empty;
            moveThroughPin.MouseDown += (s,e) => {
                if (locked || e.Button != MouseButtons.Left) return;
                var screen = moveThroughPin.PointToScreen(e.Location);
                dragOffset = new Point(screen.X-Left,screen.Y-Top);
                moveThroughPin.Capture = true;
            };
            moveThroughPin.MouseMove += (s,e) => {
                if (locked || !moveThroughPin.Capture) return;
                var screen = moveThroughPin.PointToScreen(e.Location);
                Location = new Point(screen.X-dragOffset.X,screen.Y-dragOffset.Y);
                PositionExitBar();
            };
            moveThroughPin.MouseUp += (s,e) => moveThroughPin.Capture = false;
            exitBar.Controls.Add(done);
            exitBar.Controls.Add(moveThroughPin);
        }
        moveThroughPin.Enabled = !locked;
        var work = Screen.FromControl(this).WorkingArea;
        exitBar.Location = new Point(Math.Max(work.Left, Math.Min(Left, work.Right - exitBar.Width)),
                                     Top >= work.Top + exitBar.Height ? Top - exitBar.Height
                                                                      : Math.Min(work.Bottom - exitBar.Height, Bottom));
        if (!exitBar.Visible)
            exitBar.Show(this);
    }
    internal bool PassiveShow;
    protected override bool ShowWithoutActivation { get { return PassiveShow; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x7B && (suppressMenu || (selecting && dragRegion.Width >= 4 && dragRegion.Height >= 4)))
        {
            suppressMenu = false;
            return;
        }
        if (m.Msg == 0x204)
            suppressMenu = false;
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseGlow();
            EndPinEditor();
            DisposeAnimation();
            hover.Dispose();
            if (exitBar != null)
                exitBar.Dispose();
            if (live != null)
            {
                live.Dispose();
                live = null;
            }
            if (oriented != null)
                oriented.Dispose();
            original.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
