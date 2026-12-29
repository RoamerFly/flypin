using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool workbench;
    private WrapPanel? savePlaces;
    private TextBox? workbenchNote;
    private static T Place<T>(Grid parent, T control, int column = 0, int row = 0,
        int span = 1, int rows = 1) where T : Control
    {
        if (control.Parent is Panel old) old.Children.Remove(control);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, span);
        Grid.SetRowSpan(control, rows);
        parent.Children.Add(control);
        return control;
    }

    private static Button ClassicButton(string label, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 13, Padding = new Thickness(11, 4), MinHeight = 28,
            CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1)
        };
        button.Bind(BackgroundProperty, button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
        button.Bind(ForegroundProperty, button.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
        button.Bind(BorderBrushProperty, button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinEdge"));
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock ClassicText(string text) => new()
    {
        Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    internal static Border ClassicTitleStrip(string title)
    {
        var label = ClassicText(title);
        label.Margin = new Thickness(19,0,0,0);
        label.FontWeight = FontWeight.SemiBold;
        label.Bind(TextBlock.ForegroundProperty,label.GetResourceObservable("FlyPinLight"));
        return new Border { Height = 41, ClipToBounds = true,
            Child = new Grid { Children = { new AuroraSky(), label } } };
    }

    internal void ConfigureWorkbench()
    {
        if (workbench) return;
        workbench = true;
        // The editing surface never inherits a lossy format from the most recent export.
        Format.SelectedIndex = 0;
        Title = "FlyPin · 截图与复拍";
        MinWidth = 730; MinHeight = 525;
        Width = 1030; Height = 700;
        var root = new Grid { RowDefinitions = new("62,*,36"), ColumnDefinitions = new("182,*") };
        var sky = Place(root, new AuroraSky { IsVisible = DesktopTheme.EditorSky }, span: 2);
        Activated += (_, _) => sky.IsVisible = DesktopTheme.EditorSky;
        var header = Place(root, new Grid { ColumnDefinitions = new("Auto,*,156,76"), Margin = new(16,0,12,0),
            ColumnSpacing = 6 }, span: 2);
        var logo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        using (var stream = typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Tray.png"))
        {
            if (stream != null)
            {
                var icon = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 40);
                logo.Children.Add(new Image { Source = icon, Width = 28, Height = 28 });
                Closed += (_, _) => icon.Dispose();
            }
        }
        var brand = ClassicText("FlyPin");
        logo.Children.Add(brand);
        Place(header,logo);
        brand.FontSize = 25; brand.FontWeight = FontWeight.Bold;
        Place(header, Info, 1);
        Info.HorizontalAlignment = HorizontalAlignment.Right;
        Place(header, ClassicButton("打开图片为贴图…", () => OpenImagePins(this, new RoutedEventArgs())), 2);
        Place(header, ClassicButton("设置", ShowPreferences), 3);
        var actions = new StackPanel { Spacing = 5, Margin = new Thickness(8,8,12,8) };
        Place(root, new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, row: 1);
        void Add(string name, Action click, bool requires = true, bool primary = false)
        {
            var button = ClassicButton(name, click, primary);
            button.Height = 34;
            if (requires)
            {
                button.IsEnabled = source != null;
                Hint.PropertyChanged += (_, change) =>
                {
                    if (change.Property == IsVisibleProperty) button.IsEnabled = !Hint.IsVisible;
                };
            }
            actions.Children.Add(button);
        }
        Add("新截图    F1", () => ActivateDesktop(DesktopAction.Capture), false, true);
        Add("复制截图", () => CopyImageOutput(this, new RoutedEventArgs()));
        Add("置顶贴图", () => PinCurrent(this, new RoutedEventArgs()));
        Add("导出图片…", ExportWorkbench);
        Add("快速保存", () => QuickEditor(this, new RoutedEventArgs()));
        Add("打印…", () => PrintImage(this, new RoutedEventArgs()));
        var previewPrint = new MenuItem { Header = "打印预览 / 分页 PDF…",
            InputGesture = new KeyGesture(Key.P, KeyModifiers.Shift |
                (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) };
        previewPrint.Click += PrintPreviewImage;
        actions.Children[^1].ContextMenu = new ContextMenu { Items = { previewPrint } };
        Add("识别图片文字", () => RecognizeText(this, new RoutedEventArgs()));
        Add("翻译图片", () => TranslateImage(this, new RoutedEventArgs()));
        Add("公式 / 版面", OpenClassicFormula);
        Add("表格转 Excel", OpenClassicTable);
        Add("识别二维码 / 条码", () => ReadCode(this, new RoutedEventArgs()));
        var media = actions.Children.Count;
        Add("长截图 / 录屏…", () => ShowMediaMenu(actions.Children[media]));
        Add("多图拼接…", () => JoinImages(this, new RoutedEventArgs()), false);
        var advanced = new MenuItem { Header = "高级拼接 / 分页 PDF…" };
        advanced.Click += AdvancedJoinImages;
        actions.Children[^1].ContextMenu = new ContextMenu { Items = { advanced } };
        Add("保存为基准", () => SaveEditorBaseline(this, new RoutedEventArgs()));
        Add("打开上次基准", OpenLastBaseline, false);
        Add("复拍原位置", RetakeOriginal);
        Add("重新定位复拍", RelocateRetake);
        Add("复制图文反馈", CopyWorkbenchFeedback);
        Add("对照复拍", ReopenComparison);
        Add("截图历史…", ShowReviewHistory, false);
        Add("打开图片…", () => ChooseImage(this, new RoutedEventArgs()), false);
        var body = Place(root, new Grid { RowDefinitions = new("*,Auto,48,26") }, 1, 1);
        body.Bind(Panel.BackgroundProperty, body.GetResourceObservable("FlyPinPanel"));
        Place(body, PreviewArea);
        Hint.Text = "按 F1 截图，或打开图片";
        Hint.DoubleTapped += (_, _) => ChooseImage(this, new RoutedEventArgs());
        var tools = Place(body, new WrapPanel { Margin = new(5,3) }, row: 1);
        BindBoard(tools);
        var noteRow = Place(body, new Grid { ColumnDefinitions = new("45,*"), Margin = new(6,4) }, row: 2);
        Place(noteRow, ClassicText("备注"));
        workbenchNote = Place(noteRow, new TextBox { AcceptsReturn = true, MaxLength = 800 }, 1);
        ConfigureEditor(workbenchNote);
        workbenchNote.LostFocus += async (_,_) =>
        {
            if (baselineStored && (workbenchNote.Text ?? "") != storedNote) await SaveStoredEdits();
        };
        Place(body, ClassicText("   F1 截图    Ctrl+C 复制    Ctrl+T 贴图    Ctrl+S 导出图片"), row: 3);
        Place(root, Message, row: 2, span: 2);
        Message.Margin = new(12,0);
        Message.VerticalAlignment = VerticalAlignment.Center;
        Content = root;
    }

    private void ShowMediaMenu(Control target) => BuildMediaMenu().Open(target);

    private ContextMenu BuildMediaMenu()
    {
        var menu = new ContextMenu();
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("向下滚动长截图", () => StartLongCapture(false));
        Add("向右滚动长截图", () => StartLongCapture(true));
        Add("网页录课…", () => OpenLessonRecorder(this,new RoutedEventArgs()));
        Add("录制 MP4 / GIF / WebP", () => RecordRegion(this,new RoutedEventArgs()));
        Add("实时窗口贴图", StartLive);
        if (menu.Items[4] is MenuItem live) live.IsEnabled = LocalWindowCast.Supported;
        menu.Items.Add(new Separator());
        var recover = new MenuItem { Header="恢复录屏…", InputGesture = new KeyGesture(Key.E,
            KeyModifiers.Shift | (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) };
        recover.Click += RecoverRecording;
        menu.Items.Add(recover);
        return menu;
    }

    private async void ExportWorkbench()
    {
        if (closed || source == null || pinEditor != null || capturing || loadingImage || editingInk) return;
        try
        {
            var ticket = currentArchive;
            using var pixels = workbenchAfter != null ? await ComparisonSheet() :
                CurrentPixels() ?? throw new IOException("无法读取当前视图。");
            if (!closed && !capturing && !savingImage && IsEnabled) await ShowImageSave(pixels, ticket);
        }
        catch (Exception error) { ShowDesktopError(error.Message); }
    }

    private static ReviewAnchor ResolveRecordingAnchor(ReviewAnchor anchor, PixelRect[] displays)
    {
        // Wayland must obtain a new authorization. Never treat a previous
        // window grant or unconfirmed screen position as a new recording.
        if (anchor.Shape != null || anchor.Backend is "portal" or "window")
            throw new IOException("请重新框选矩形录屏区域。");
        var screen = anchor.Resolve(displays);
        anchor.Region(anchor.Frame);
        if (displays.Contains(screen)) return anchor;
        var box = SelectionBounds(screen,anchor.Frame,anchor.Selection);
        var monitor = displays.FirstOrDefault(d => d.Contains(box));
        if (monitor.Width <= 0) throw new IOException("请在单个屏幕上重新框选录屏区域。");
        return new ReviewAnchor(monitor, monitor.Size,
            new PixelRect(box.X-monitor.X,box.Y-monitor.Y,box.Width,box.Height),anchor.Backend);
    }

    private bool launchNotice;
    private async void RepeatLaunch()
    {
        if (closed || capturing || launchNotice) return;
        if (CaptureDialog != null) { settingsCaptures.LastOrDefault().Dialog?.Activate(); return; }
        if (tray == null || (OperatingSystem.IsLinux() && !await HasLinuxTrayHost()))
        {
            if (!closed && !capturing) ActivateEditor(false);
            return;
        }
        if (closed || capturing || launchNotice) return;
        launchNotice = true;
        try { await ShowDesktopNotice("FlyPin 已在运行，可单击托盘图标截图。","FlyPin"); }
        finally { launchNotice = false; }
    }

    internal async void CheckDesktopAccess()
    {
        if ((tray == null || (OperatingSystem.IsLinux() && !await HasLinuxTrayHost())) &&
            !closed && !capturing && !IsVisible && CaptureDialog == null) ActivateEditor(false);
    }

    internal async void ShowDesktopError(string message) => await ShowDesktopNotice(message,"截图");

    private async Task ShowDesktopNotice(string message, string title)
    {
        if (closed) return;
        Report(message);
        var dialog = new Window { Title = title, Width = 410, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = ClassicButton("确定", () => dialog.Close(), true);
        ok.Width = 90; ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.IsDefault = true;
        dialog.Content = new StackPanel { Margin = new Thickness(18), Spacing = 18,
            Children = { ClassicText(message), ok } };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        try { await ShowSettingsDialog(dialog, this); }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }
}
