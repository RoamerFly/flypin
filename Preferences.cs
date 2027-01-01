using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Xml.Serialization;

public enum SelectionMouseAction { None, Copy, Pin, Save, Recognize, QuickSave, Cancel }

public class Preferences
{
    public FlyPinTheme Theme = FlyPinTheme.System;
    public CaptureSetup CaptureSetup = new CaptureSetup();
    public bool CloseToTray = true, Animations = true, EditorSky = true, Hotkeys = true, PauseFullscreen = false,
                ConfirmPinClose = false;
    public int Delay = 3, PinOpacity = 100, ArrowWidth = 8, BoxWidth = 5,
               InkArgb = Color.FromArgb(216, 74, 47).ToArgb();
    public float TextPixels = 16.603f;
    public int PenWidth = 62, MosaicSize = 28;
    public int FeedbackFormat;
    public bool CaptureTextButtons, CaptureCursor, CaptureDetectElements = true;
    public bool NestedCaptureCursor=true, OcrDirectCopy;
    public SelectionMouseAction CaptureDoubleClick = SelectionMouseAction.Copy, CaptureMiddleClick;
    public bool CheckUpdatesOnStartup = true;
    public bool HideFromCapture;
    public string SkippedUpdateVersion = "";
    public int GuideMode, MagnifierZoom=11;
    public bool GuideCursor=true, GuideCenter=true, GuideEdges=true, GuideMagnifier=true, GuideThirds;
    public string CaptureToolbarLayout="";
    public string QuickFolder="", QuickName=ImageOutput.DefaultName;
    public bool QuickOverwrite, QuickNotify=true;
    public bool AutoSave, AutoOverwrite, AutoClean;
    public int AutoCleanDays=7;
    public ArchiveEvent AutoEvents=ArchiveEvent.All;
    public string AutoFolder=@"env\data\自动保存", AutoName=ImageOutput.DefaultName;
    internal string ArchiveDirectory {get {return ImageOutput.Folder(string.IsNullOrWhiteSpace(AutoFolder) ? @"env\data\自动保存" : AutoFolder);}}
    public int HistoryLimit = 100, RegionHistoryLimit=100;
    public bool LongHorizontal, LongTrimReverse, LongIncludeCursor = true, LongShortcuts = true;
    public string VisionEndpoint = "http://127.0.0.1:1234/v1/chat/completions", VisionModel = "";
    public string ProtectedVisionKey = "", ProtectedYoudaoKey = "", YoudaoAppId = "", YoudaoLanguage = "zh-CHS";
    public bool CustomTranslation;
    public string TranslationAddress="", TranslationModel="", ProtectedTranslationKey="";
    internal string VisionKey() { return ServiceCredentials.Read(ProtectedVisionKey, "FlyPin.Vision:" + VisionEndpoint); }
    internal string YoudaoKey() { return ServiceCredentials.Read(ProtectedYoudaoKey, "FlyPin.Youdao:" + YoudaoAppId); }
    internal string TranslationKey() { return ServiceCredentials.Read(ProtectedTranslationKey,"FlyPin.Translation:"+TranslationAddress); }
    internal void SaveVisionKey(string value) { ProtectedVisionKey = ServiceCredentials.Protect(value, "FlyPin.Vision:" + VisionEndpoint); }
    internal void SaveYoudaoKey(string value) { ProtectedYoudaoKey = ServiceCredentials.Protect(value, "FlyPin.Youdao:" + YoudaoAppId); }
    internal void SaveTranslationKey(string value) { ProtectedTranslationKey=ServiceCredentials.Protect(value,"FlyPin.Translation:"+TranslationAddress); }
    internal Preferences ForExport()
    {
        var copy = Copy();
        copy.ProtectedVisionKey = copy.ProtectedYoudaoKey = copy.ProtectedTranslationKey = "";
        return copy;
    }
    public string ChatInstructions = "回答我截图中的问题，给出答案和简要理由。";
    public bool DoubleClickPin = true, RestoreSession = true;
    public string SaveFolder = "", CaptureKey = "F1", PinKey = "Ctrl+2", DelayKey = "Alt+1", RestoreKey = "Ctrl+3",
                  ClosePinsKey = "Alt+2", CopyKey = "";
    internal void StyleMark(Mark mark)
    {
        mark.ColorArgb = InkArgb;
        mark.Width = mark.Kind == "arrow" ? ArrowWidth : mark.Kind == "pen" ? PenWidth : BoxWidth;
        mark.TextSize = mark.Kind == "watermark" ? Math.Max(20,TextPixels) : TextPixels;
        if (mark.Kind == "watermark") mark.ColorArgb = Color.White.ToArgb();
        if (mark.Kind == "mosaic") mark.BlockSize = MosaicSize;
    }
    public static string FilePath
    {
        get {
            return Path.Combine(Portable.Data, "settings.xml");
        }
    }
    public string ExportDirectory
    {
        get {
            return Directory.Exists(SaveFolder) ? SaveFolder : "";
        }
    }
    public Preferences Copy()
    {
        return (Preferences)MemberwiseClone();
    }
    public string[] Bindings()
    {
        return new[] { CaptureKey, PinKey, DelayKey, RestoreKey, ClosePinsKey, CopyKey };
    }
    public static Keys KeyValue(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Keys.None;
        Keys key = Keys.None, mods = Keys.None;
        foreach (string raw in input.Split('+'))
        {
            string part = raw.Trim();
            switch (part.ToUpperInvariant())
            {
            case "CTRL":
            case "CONTROL":
                mods |= Keys.Control;
                continue;
            case "ALT":
                mods |= Keys.Alt;
                continue;
            case "SHIFT":
                mods |= Keys.Shift;
                continue;
            }
            if (key != Keys.None)
                throw new InvalidDataException("快捷键只能包含一个主键。");
            if (part.Length == 1 && part[0] >= '0' && part[0] <= '9')
                key = (Keys)part[0];
            else if (!Enum.TryParse<Keys>(part, true, out key) || !Enum.IsDefined(typeof(Keys), key) || (int)key < 8 ||
                     (int)key > 254 || key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu)
                throw new InvalidDataException("无法识别快捷键：" + input);
        }
        if (key == Keys.None)
            throw new InvalidDataException("快捷键缺少主键：" + input);
        return mods | key;
    }
    public void Validate()
    {
        ImageOutput.Name(QuickName,new Size(320,180),DateTime.Now);
        ImageOutput.Folder(QuickFolder);
        ImageOutput.Name(AutoName,new Size(320,180),DateTime.Now);
        Path.GetFullPath(ArchiveDirectory);
        if(AutoCleanDays<1 || AutoCleanDays>365 || (AutoEvents & ~ArchiveEvent.All)!=0)
            throw new InvalidDataException("自动保存设置超出允许范围。");
        if (GuideMode < 0 || GuideMode > 2 || MagnifierZoom < 1 || MagnifierZoom > 100 || PenWidth < 1 || PenWidth > 128 || MosaicSize < 2 || MosaicSize > 128 || HistoryLimit < 0 ||
            HistoryLimit > 99999 || RegionHistoryLimit < 0 || RegionHistoryLimit > 99999 || FeedbackFormat < 0 || FeedbackFormat > 2 || Delay < 0 || Delay > 30 ||
            PinOpacity < 20 || PinOpacity > 100 || ArrowWidth < 1 || ArrowWidth > 48 || BoxWidth < 1 || BoxWidth > 48 ||
            float.IsNaN(TextPixels) || TextPixels < 8 || TextPixels > 96)
            throw new InvalidDataException("配置值超出允许范围。");
        var seen = new HashSet<Keys>();
        foreach (var s in Bindings())
        {
            var k = KeyValue(s);
            if (k != Keys.None && !seen.Add(k))
                throw new InvalidDataException("两个动作使用了相同的快捷键：" + s);
        }
    }
    public static Preferences Read(string path)
    {
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                                                          MaxCharactersInDocument = 65536, XmlResolver = null };
        using (var reader = System.Xml.XmlReader.Create(path, settings))
        {
            var p = (Preferences) new XmlSerializer(typeof(Preferences)).Deserialize(reader);
            p.Validate();
            return p;
        }
    }
    internal void LoadUpdatePreferences(string data)
    {
        try
        {
            CheckUpdatesOnStartup = PortableLaunch.ReadStartupCheck(data) ?? CheckUpdatesOnStartup;
            SkippedUpdateVersion = PortableLaunch.ReadSkipped(data, SkippedUpdateVersion);
        }
        catch (Exception)
        {
            // A broken preference must not enable an automatic check.
            CheckUpdatesOnStartup = false;
        }
    }

    internal void WriteSettings(string path, Preferences previous)
    {
        var data = Path.GetDirectoryName(path);
        string startup = Path.Combine(data, "update-startup.txt");
        if (CheckUpdatesOnStartup == previous.CheckUpdatesOnStartup || (!File.Exists(startup) && !Directory.Exists(startup)))
        {
            Write(path);
            return;
        }
        if (Directory.Exists(startup)) throw new IOException("更新设置路径被目录占用。");

        // Keep the original XML until the cross-platform override is durable.
        string backup = File.Exists(path) ? path + "." + Guid.NewGuid().ToString("N") + ".bak" : null;
        WriteXml(path, backup);
        try { PortableLaunch.SaveStartupCheck(data, CheckUpdatesOnStartup); }
        catch
        {
            if (backup != null) File.Replace(backup, path, null);
            else File.Delete(path);
            throw;
        }
        if (backup != null)
        {
            try { File.Delete(backup); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal void SkipUpdate(string data, string version, bool managed)
    {
        string skip = Path.Combine(data, "update-skip.txt");
        if (managed || File.Exists(skip) || Directory.Exists(skip))
            PortableLaunch.Skip(data, version);
        else
        {
            var changed = Copy();
            changed.SkippedUpdateVersion = version;
            changed.Write(Path.Combine(data, "settings.xml"));
        }
        SkippedUpdateVersion = version;
    }

    public void Write(string path) { WriteXml(path, null); }

    void WriteXml(string path, string backup)
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var f = File.Create(tmp)) new XmlSerializer(typeof(Preferences)).Serialize(f, this);
            if (File.Exists(path))
                File.Replace(tmp, path, backup);
            else
                File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}

internal partial class SettingsWindow : AuroraWindow
{
    internal Action RequestUpdate;
    internal Action RequestRollback;
    internal bool RollbackAfterSave;
    internal bool CheckPortableAfterSave;
    internal StagedUpdate PendingUpdate;
    internal Preferences Draft;
    internal bool AutoStart, ExplorerMenu, ExplorerMenuChanged;
    readonly FlowLayoutPanel nav = new FlowLayoutPanel(), rows = new FlowLayoutPanel();
    sealed class SectionHeading : Label
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Sky(e.Graphics, ClientRectangle);
            using (var shade = new SolidBrush(Color.FromArgb(74,Aurora.Night)))
                e.Graphics.FillRectangle(shade,ClientRectangle);
        }
    }
    readonly Label heading = new SectionHeading();
    string page;
    static readonly string[] sections = { "系统",         "外观",       "截图", "贴图",     "保存",       "标注",
                                          "快捷键与动作", "内置快捷键", "鼠标", "视觉识别", "导入与导出", "关于" };
    public SettingsWindow(Preferences current, bool autoStart)
    {
        Draft = current.Copy();
        AutoStart = autoStart;
        ExplorerMenu = ExplorerIntegration.Installed();
        Text = "FlyPin 设置";
        Icon = Canvas.BrandIcon;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        ForeColor = Aurora.Light;
        BackColor = Aurora.Panel;
        ClientSize = new Size(860, 590);
        MinimumSize = new Size(740, 540);
        StartPosition = FormStartPosition.CenterParent;
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 2 };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 185));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        Controls.Add(shell);
        nav.BackColor = Aurora.Night;
        nav.FlowDirection = FlowDirection.TopDown;
        nav.WrapContents = false;
        nav.AutoScroll = true;
        DarkScrollbars(nav);
        nav.Padding = new Padding(12, 12, 4, 0);
        nav.Dock = DockStyle.Fill;
        nav.Margin = Padding.Empty;
        shell.Controls.Add(nav, 0, 0);
        shell.SetRowSpan(nav, 3);
        nav.Controls.Add(new Label { Text = "FlyPin  设置", Font = new Font("Microsoft YaHei UI", 15, FontStyle.Bold),
                                     Size = new Size(154, 47), TextAlign = ContentAlignment.MiddleLeft });
        foreach (var item in sections)
        {
            var b = new SoftButton { Navigation = true, Text = item, Size = new Size(150, 34), Margin = new Padding(2) };
            b.Click += (s, e) => Display(item);
            nav.Controls.Add(b);
        }
        heading.Dock = DockStyle.Fill;
        heading.TextAlign = ContentAlignment.MiddleLeft;
        heading.Font = new Font("Microsoft YaHei UI", 21, FontStyle.Bold);
        heading.Padding = new Padding(23, 0, 0, 0);
        heading.Margin = Padding.Empty;
        shell.Controls.Add(heading, 1, 0);
        rows.Dock = DockStyle.Fill;
        rows.Padding = new Padding(14);
        rows.AutoScroll = true;
        DarkScrollbars(rows);
        rows.FlowDirection = FlowDirection.TopDown;
        rows.WrapContents = false;
        rows.SizeChanged += (s, e) => ResizeRows();
        shell.Controls.Add(rows, 1, 1);
        var foot = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                                         Padding = new Padding(4) };
        shell.Controls.Add(foot, 1, 2);
        ActionButton(foot, "应用设置",
                     () =>
                     {
                         Draft.Validate();
                         DialogResult = DialogResult.OK;
                     },
                     true);
        ActionButton(foot, "取消", () => DialogResult = DialogResult.Cancel, false);
        ActionButton(foot, "恢复默认",
                     () =>
                     {
                         if (JadeDialog.Show(this, "恢复 FlyPin 的默认偏好？点击应用设置后生效。", "恢复默认",
                                             MessageBoxButtons.YesNo) == DialogResult.Yes)
                         {
                             Draft = new Preferences();
                             AutoStart = false;
                             if (ExplorerMenu) ExplorerMenuChanged=true;
                             ExplorerMenu=false;
                             Display(page);
                         }
                     },
                     false);
        Display(sections[0]);
    }
    void ResizeRows()
    {
        foreach (Control c in rows.Controls)
            c.Width = Math.Max(350, rows.ClientSize.Width - 53);
    }
    void ActionButton(Control panel, string title, Action action, bool primary)
    {
        var b = new SoftButton { Text = title, Primary = primary, Size = new Size(105, 37) };
        b.Click += (s, e) =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                JadeDialog.Show(this, ex.Message, "FlyPin 设置");
            }
        };
        panel.Controls.Add(b);
    }
    void Row(string caption, Control choice)
    {
        var card = new Panel { Height = 58, BackColor = Aurora.Panel, Margin = new Padding(0, 0, 0, 8),
                               Padding = new Padding(15, 10, 15, 10) };
        card.SizeChanged += (s, e) =>
        {
            using (var path = Aurora.Rounded(card.ClientRectangle, 13))
            {
                var old = card.Region;
                card.Region = new Region(path);
                if (old != null)
                    old.Dispose();
            }
        };
        choice.Dock = DockStyle.Right;
        choice.Width = 188;
        var label = new Label { Text = caption, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        card.Controls.Add(label);
        card.Controls.Add(choice);
        rows.Controls.Add(card);
    }
    void Switch(string text, bool initial, Action<bool> apply)
    {
        var toggle = new ToggleSwitch { Checked = initial, AccessibleName = text };
        toggle.CheckedChanged += (s, e) => apply(toggle.Checked);
        Row(text, toggle);
    }
    void Group(string text)
    {
        rows.Controls.Add(new Label { Text = text, Height = 32, TextAlign = ContentAlignment.MiddleLeft,
                                      ForeColor = Aurora.Mint, Font = new Font(Font, FontStyle.Bold) });
    }
    void Number(string text, decimal value, int lo, int hi, Action<decimal> apply)
    {
        var box = new NumericUpDown { Minimum = lo, Maximum = hi, Value = value, BackColor = Aurora.Night,
                                      ForeColor = Aurora.Light };
        box.ValueChanged += (s, e) => apply(box.Value);
        Row(text, new JadeStepper(box, text));
    }
    TextBox TextRow(string text, string value, Action<string> apply, bool password = false, int width = 188)
    {
        var box = new TextBox { AccessibleName=text, Text = value, BackColor = Aurora.Night, ForeColor = Aurora.Light,
            MaxLength = 512, UseSystemPasswordChar = password };
        box.TextChanged += (s, e) => apply(box.Text.Trim());
        var field = new JadeField(box);
        Row(text, field);
        field.Width = width;
        return box;
    }
    void Info(string t)
    {
        rows.Controls.Add(new Label { Text = t, Height = 54, ForeColor = Aurora.Muted,
                                      TextAlign = ContentAlignment.MiddleLeft });
    }
    void Display(string name)
    {
        page = name;
        heading.Text = name;
        while (rows.Controls.Count > 0)
            rows.Controls[0].Dispose();
        foreach (Control c in nav.Controls)
        {
            var b = c as SoftButton;
            if (b != null)
            {
                b.Primary = b.Text == name;
                b.Invalidate();
            }
        }
        switch (name)
        {
        case "系统":
            Group("启动与窗口");
            Switch("关闭主窗口时收至托盘", Draft.CloseToTray, b => Draft.CloseToTray = b);
            Switch("录制隐形", Draft.HideFromCapture, b => Draft.HideFromCapture = b);
            Info("默认关闭。开启后，截图、录屏和屏幕共享可能看不到 FlyPin 窗口、错误弹窗和标注。点击应用设置后生效。");
            Switch("登录 Windows 后启动", AutoStart, b => AutoStart = b);
            Switch("启动时检查更新", Draft.CheckUpdatesOnStartup, b => Draft.CheckUpdatesOnStartup = b);
            Switch("在资源管理器右键菜单中显示 FlyPin", ExplorerMenu, b => {
                ExplorerMenu=b;
                ExplorerMenuChanged=true;
            });
            Group("全局快捷键");
            Switch("启用全局快捷键", Draft.Hotkeys, b => Draft.Hotkeys = b);
            Switch("全屏应用前台时暂停", Draft.PauseFullscreen, b => Draft.PauseFullscreen = b);
            Group("剪贴板");
            var mode = new JadeSelect("图片和文字", "仅图片", "仅文字") { AccessibleName = "复制图文反馈时" };

            mode.SelectedIndex = Draft.FeedbackFormat;
            mode.SelectedIndexChanged += (s, e) => Draft.FeedbackFormat = mode.SelectedIndex;
            Row("复制图文反馈时", mode);
            break;
        case "内置快捷键":
            Group("工作台");
            Info("Ctrl+C   复制截图\nCtrl+S   保存 PNG");
            Info("Ctrl+Z 撤销　Ctrl+Y 重做　Ctrl+Shift+Z 清空标注\nDelete 删除选中标注　Esc 取消选择或正在绘制的折线");
            break;
        case "鼠标":
            Group("截图选区");
            SelectionMouseRow("左键双击", Draft.CaptureDoubleClick, action => Draft.CaptureDoubleClick = action);
            SelectionMouseRow("中键单击", Draft.CaptureMiddleClick, action => Draft.CaptureMiddleClick = action);
            Group("贴图");
            Switch("双击关闭贴图", Draft.DoubleClickPin, b => Draft.DoubleClickPin = b);
            Info("中键切换原始大小与之前的视图，Shift + 滚轮可在缩略图内浏览。");
            break;
        case "外观":
            var theme=new JadeSelect("跟随系统","浅色","深色") {AccessibleName="界面主题",SelectedIndex=(int)Draft.Theme};
            theme.SelectedIndexChanged+=(s,e)=>Draft.Theme=(FlyPinTheme)theme.SelectedIndex;
            Row("界面主题",theme);
            Switch("按钮悬停动画", Draft.Animations, b => Draft.Animations = b);
            Switch("编辑画布显示极光背景", Draft.EditorSky, b => Draft.EditorSky = b);
            break;
        case "截图":
            var toolbarMode = new JadeSelect("图标模式","文本按钮模式") { AccessibleName="选区工具栏样式", SelectedIndex=Draft.CaptureTextButtons ? 1 : 0 };
            toolbarMode.SelectedIndexChanged += (s,e) => Draft.CaptureTextButtons=toolbarMode.SelectedIndex==1;
            Row("选区工具栏样式",toolbarMode);
            var customize=new SoftButton {Text="编辑按钮…",Name="customizeLayout"};
            customize.Click+=(s,e)=>{
                var layout=CaptureLayoutEditor.Choose(this,Draft.CaptureToolbarLayout);
                if(layout!=null) Draft.CaptureToolbarLayout=layout;
            };
            Row("工具栏按钮",customize);
            Switch("优先吸附到控件（F2 临时切换）", Draft.CaptureDetectElements, b => Draft.CaptureDetectElements = b);
            Switch("截图默认包含鼠标指针",Draft.CaptureCursor,b=>Draft.CaptureCursor=b);
            Switch("多层截图包含鼠标指针",Draft.NestedCaptureCursor,b=>Draft.NestedCaptureCursor=b);
            Switch("识字后直接复制",Draft.OcrDirectCopy,b=>Draft.OcrDirectCopy=b);
            Number("历史截图数量（0 关闭）", Draft.HistoryLimit, 0, 99999, n => Draft.HistoryLimit = (int)n);
            Number("历史选区数量（0 关闭）", Draft.RegionHistoryLimit, 0, 99999, n => Draft.RegionHistoryLimit = (int)n);
            Number("默认延时（秒）", Draft.Delay, 0, 30, n => Draft.Delay = (int)n);
            Info("托盘的「自定义 / 延时截图」可临时调整倒计时，并选择固定尺寸。");
            Group("选区辅助线");
            var guides=new JadeSelect("按住 Alt 显示","始终显示","关闭") {AccessibleName="显示辅助线",SelectedIndex=Draft.GuideMode};
            guides.SelectedIndexChanged+=(s,e)=>Draft.GuideMode=guides.SelectedIndex;
            Row("显示辅助线",guides);
            Switch("光标十字线",Draft.GuideCursor,b=>Draft.GuideCursor=b);
            Switch("选区中心线",Draft.GuideCenter,b=>Draft.GuideCenter=b);
            Switch("选区边缘延长线",Draft.GuideEdges,b=>Draft.GuideEdges=b);
            Switch("三分构图网格",Draft.GuideThirds,b=>Draft.GuideThirds=b);
            Switch("光标放大镜",Draft.GuideMagnifier,b=>Draft.GuideMagnifier=b);
            Number("放大倍数",Draft.MagnifierZoom,1,100,n=>Draft.MagnifierZoom=(int)n);
            Group("长截图");
            var axis=new JadeSelect("垂直","水平") { AccessibleName="默认拼接方向", SelectedIndex=Draft.LongHorizontal ? 1 : 0 };
            axis.SelectedIndexChanged+=(s,e)=>Draft.LongHorizontal=axis.SelectedIndex==1;
            Row("默认拼接方向",axis);
            Switch("反向滚动时裁去末端",Draft.LongTrimReverse,b=>Draft.LongTrimReverse=b);
            Switch("长图保留一个鼠标指针",Draft.LongIncludeCursor,b=>Draft.LongIncludeCursor=b);
            Switch("长截图控制窗启用快捷键",Draft.LongShortcuts,b=>Draft.LongShortcuts=b);
            break;
        case "贴图":
            Number("置顶贴图不透明度（%）", Draft.PinOpacity, 20, 100, n => Draft.PinOpacity = (int)n);
            Switch("下次启动时恢复贴图与分组", Draft.RestoreSession, b => Draft.RestoreSession = b);
            Switch("关闭贴图前询问", Draft.ConfirmPinClose, b => Draft.ConfirmPinClose = b);
            break;
        case "保存":
            var dir = new SoftButton { Text = "选择目录…" };
            dir.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog())
                {
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        Draft.SaveFolder = d.SelectedPath;
                        Display(name);
                    }
                }
            };
            Row("PNG 默认保存目录", dir);
            Info(string.IsNullOrEmpty(Draft.SaveFolder) ? "使用 Windows 保存对话框的默认目录。" : Draft.SaveFolder);
            Group("快速保存");
            var preview=new Label {Height=54,ForeColor=Aurora.Muted,TextAlign=ContentAlignment.MiddleLeft};
            Action showPath=()=>{
                try {preview.Text=Path.Combine(ImageOutput.Folder(Draft.QuickFolder),ImageOutput.Name(Draft.QuickName,new Size(320,180),DateTime.Now));}
                catch(Exception ex){preview.Text=ex.Message;}
            };
            TextRow("输出目录（留空使用桌面）",Draft.QuickFolder,v=>{Draft.QuickFolder=v;showPath();});
            TextRow("文件名模板",Draft.QuickName,v=>{Draft.QuickName=v;showPath();});
            var quickDir=new SoftButton {Text="浏览文件夹…"};
            quickDir.Click+=(s,e)=>{
                using(var picker=new FolderBrowserDialog())
                    if(picker.ShowDialog(this)==DialogResult.OK) {Draft.QuickFolder=picker.SelectedPath;Display(name);}
            };
            Row("选择快速保存目录",quickDir);
            rows.Controls.Add(preview); showPath();
            Info("文件名支持日期时间、%width%、%height% 和 %uuid%。相对目录从 FlyPin.exe 所在位置计算。");
            var duplicate=new JadeSelect("添加数字后缀","覆盖同名文件"){AccessibleName="快速保存重名处理",SelectedIndex=Draft.QuickOverwrite?1:0};
            duplicate.SelectedIndexChanged+=(s,e)=>Draft.QuickOverwrite=duplicate.SelectedIndex==1;
            Row("遇到同名文件",duplicate);
            Switch("保存后通知，点击定位文件",Draft.QuickNotify,b=>Draft.QuickNotify=b);
            AddAutoSaveSettings();
            break;
        case "标注":
            var color = new SoftButton { Swatch = Color.FromArgb(Draft.InkArgb), Text = "#" + (Draft.InkArgb & 0xffffff).ToString("X6") };
            color.Click += (s, e) =>
            {
                using (var d = new ColorDialog { Color = Color.FromArgb(Draft.InkArgb) }) if (d.ShowDialog(this) ==
                                                                                              DialogResult.OK)
                {
                    Draft.InkArgb = d.Color.ToArgb();
                    Display(name);
                }
            };
            Row("标注颜色", color);
            Number("箭头线宽（像素）", Draft.ArrowWidth, 1, 48, n => Draft.ArrowWidth = (int)n);
            Number("矩形线宽（像素）", Draft.BoxWidth, 1, 48, n => Draft.BoxWidth = (int)n);
            Number("画笔宽度（像素）", Draft.PenWidth, 1, 128, n => Draft.PenWidth = (int)n);
            Number("马赛克块大小（像素）", Draft.MosaicSize, 2, 128, n => Draft.MosaicSize = (int)n);
            Number("文字大小（像素）", (decimal)Draft.TextPixels, 8, 96, n => Draft.TextPixels = (float)n);
            break;
        case "快捷键与动作":
            Switch("启用全局快捷键", Draft.Hotkeys, b => Draft.Hotkeys = b);
            Switch("全屏应用前台时暂停快捷键", Draft.PauseFullscreen, b => Draft.PauseFullscreen = b);
            TextRow("截图", Draft.CaptureKey, x => Draft.CaptureKey = x);
            TextRow("自定义 / 延时截图", Draft.DelayKey, x => Draft.DelayKey = x);
            TextRow("截图并复制", Draft.CopyKey, x => Draft.CopyKey = x);
            TextRow("贴出剪贴板内容", Draft.PinKey, x => Draft.PinKey = x);
            TextRow("恢复上次贴图", Draft.RestoreKey, x => Draft.RestoreKey = x);
            TextRow("关闭全部贴图", Draft.ClosePinsKey, x => Draft.ClosePinsKey = x);
            Info("输入 F1、Ctrl+2 等组合，留空可解除绑定。");
            break;
        case "视觉识别":
            ServiceRows();
            break;
        case "导入与导出":
            ActionButton(rows, "导出配置…",
                         () =>
                         {
                             using (var d = new SaveFileDialog {
                                 Filter = "FlyPin 配置|*.xml", FileName = "flypin-settings.xml"
                             }) if (d.ShowDialog(this) == DialogResult.OK) Draft.ForExport().Write(d.FileName);
                         },
                         false);
            ActionButton(rows, "导入配置…",
                         () =>
                         {
                             using (var d =
                                        new OpenFileDialog { Filter = "FlyPin 配置|*.xml" }) if (d.ShowDialog(this) ==
                                                                                                 DialogResult.OK)
                             {
                                 var loaded = Preferences.Read(d.FileName).ForExport();
                                 if (loaded.VisionEndpoint == Draft.VisionEndpoint) loaded.ProtectedVisionKey = Draft.ProtectedVisionKey;
                                 if (loaded.YoudaoAppId == Draft.YoudaoAppId) loaded.ProtectedYoudaoKey = Draft.ProtectedYoudaoKey;
                                 Draft = loaded;
                                 Display("系统");
                             }
                         },
                         false);
            Info("配置文件包含快捷键、标注与外观偏好。导入后点击「应用设置」生效。");
            break;
        default:
            Group("FlyPin  " + FlyPinInfo.Version + "  ·  Windows x64");
            Info("截图、置顶和复拍对照。开发者 RoamerFly");
            var update = new SoftButton { Text = "检查更新…", Primary = true, Enabled = RequestUpdate != null };
            update.Click += (s,e) => { if (RequestUpdate != null) RequestUpdate(); };
            Row("版本更新", update);
            if (PortableLaunch.Managed)
            {
                var rollback = new SoftButton { Text = "检查旧版备份…", Enabled = RequestRollback != null };
                rollback.Click += (s,e) => { if (RequestRollback != null) RequestRollback(); };
                Row("版本回退", rollback);
            }
            AboutLink("开发者", "RoamerFly", FlyPinInfo.Developer);
            AboutLink("项目主页", "在 GitHub 打开", FlyPinInfo.Repository);
            AboutLink("问题反馈", "查看与提交问题", FlyPinInfo.Repository + "/issues");
            break;
        }
        ResizeRows();
    }
    void SelectionMouseRow(string caption, SelectionMouseAction selected, Action<SelectionMouseAction> change)
    {
        var options = new JadeSelect("无动作", "复制截图", "置顶贴图", "另存为…", "识字", "快速保存", "取消截图")
        { AccessibleName = caption, SelectedIndex = (int)selected };
        options.SelectedIndexChanged += (s, e) => change((SelectionMouseAction)options.SelectedIndex);
        Row(caption, options);
    }
    void AboutLink(string label, string text, string url)
    {
        var button = new SoftButton { Text = text };
        button.Click += (s,e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { JadeDialog.Show(this, ex.Message, "FlyPin 设置"); }
        };
        Row(label, button);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && PendingUpdate != null)
            PendingUpdate.Cleanup();
        if (disposing && heading.BackgroundImage != null)
            heading.BackgroundImage.Dispose();
        base.Dispose(disposing);
    }
}
