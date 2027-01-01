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
        ClassicCaptureFields.Apply(this);
        // The editing surface never inherits a lossy format from the most recent export.
        Format.SelectedIndex = 0;
        Title = "FlyPin · 截图与复拍";
        MinWidth = 730; MinHeight = 525;
        Width = 1030; Height = 700;
        var root = workbenchRoot = new Grid { RowDefinitions = new("62,*,36"), ColumnDefinitions = new("182,*") };
        Place(root, new AuroraSky(), span: 2);
        var header = Place(root, new Grid { ColumnDefinitions = new("170,*,156,76") }, span: 2);
        var logo = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(17,0,0,0),
            Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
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
        workbenchTitle = Place(header, WorkbenchLabel("",40d/3,"FlyPinMuted"),1);
        workbenchTitle.Margin = new(10,0,20,0);
        workbenchTitle.TextAlignment = TextAlignment.Right;
        var pin = Place(header, WorkbenchButton("打开图片为贴图…", () => OpenImagePins(this, new RoutedEventArgs())), 2);
        var settings = Place(header, WorkbenchButton("设置", ShowPreferences), 3);
        pin.Height = settings.Height = 62;
        pin.FontSize = settings.FontSize = 12;
        // The 1.0.1 left column has exactly eighteen commands. Keep the
        // extra file/history shortcuts available without appending more rows.
        pin.ContextMenu = new ContextMenu { Items = {
            WorkbenchItem("打开图片…", () => ChooseImage(this, new RoutedEventArgs())),
            WorkbenchItem("截图历史…", ShowReviewHistory),
            WorkbenchItem("多图拼接…", () => JoinImages(this, new RoutedEventArgs())) } };
        var actions = new StackPanel { Margin = new Thickness(8,8,0,8) };
        workbenchActions = Place(root, new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, row: 1);
        Button Add(string name, Action click, bool primary = false)
        {
            var button = WorkbenchButton(name,click,primary,navigation:true);
            button.Width = 154;
            button.Height = 31;
            button.Margin = new Thickness(0,1,0,2);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            actions.Children.Add(button);
            workbenchCommands.Add(name,button);
            return button;
        }
        Add("新截图    F1", () => ActivateDesktop(DesktopAction.Capture), true);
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
        Add("多图拼接…", () => JoinImages(this, new RoutedEventArgs()));
        var advanced = new MenuItem { Header = "高级拼接 / 分页 PDF…" };
        advanced.Click += AdvancedJoinImages;
        actions.Children[^1].ContextMenu = new ContextMenu { Items = { advanced } };
        Add("保存为基准", () => SaveEditorBaseline(this, new RoutedEventArgs()));
        Add("打开上次基准", OpenLastBaseline);
        Add("复拍原位置", RetakeOriginal);
        Add("重新定位复拍", RelocateRetake);
        Add("复制图文反馈", CopyWorkbenchFeedback);
        workbenchCommands["复拍原位置"].ContextMenu = new ContextMenu
            { Items = { WorkbenchItem("对照复拍", ReopenComparison) } };
        var body = workbenchBody = Place(root, new Grid { RowDefinitions = new("*,Auto,0,48,26") }, 1, 1);
        body.Bind(Panel.BackgroundProperty, body.GetResourceObservable("FlyPinPanel"));
        var stage = Place(body, new Grid { ClipToBounds = true });
        workbenchSky = Place(stage, new WorkbenchSky());
        Place(stage, PreviewArea);
        PreviewArea.Margin = new Thickness(16);
        workbenchHero = Place(stage, WorkbenchWelcome());
        workbenchTools = Place(body, new WrapPanel { Margin = new(5,3) }, row: 1);
        BindBoard(workbenchTools);
        workbenchMemo = Place(body, new Grid { ColumnDefinitions = new("45,*"), Margin = new(3) }, row: 3);
        Place(workbenchMemo, WorkbenchLabel("备注",12,"FlyPinLight")).TextAlignment = TextAlignment.Center;
        workbenchNote = Place(workbenchMemo, new TextBox { AcceptsReturn = true, MaxLength = 800,
            FontSize = 12, TextWrapping = TextWrapping.Wrap }, 1);
        ConfigureEditor(workbenchNote);
        workbenchNote.LostFocus += async (_,_) =>
        {
            if (baselineStored && (workbenchNote.Text ?? "") != storedNote) await SaveStoredEdits();
        };
        workbenchKeys = Place(body, WorkbenchLabel("",12,"FlyPinMuted"), row: 4);
        workbenchKeys.Margin = new(12,0,0,0);
        Place(root, Message, row: 2, span: 2);
        Message.Margin = new(12,0,0,0);
        Message.VerticalAlignment = VerticalAlignment.Center;
        Message.FontSize = 12;
        Message.Classes.Remove("status");
        Message.Bind(TextBlock.ForegroundProperty,Message.GetResourceObservable("FlyPinLight"));
        Message.TextWrapping = TextWrapping.NoWrap;
        Message.TextTrimming = TextTrimming.CharacterEllipsis;
        Content = root;
        Activated += (_, _) => workbenchSky.InvalidateVisual();
        PortalKeysChanged += () => RefreshWorkbenchKeys(false);
        RefreshWorkbenchKeys(false);
        ResetWorkbenchLayout();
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
        if (menu.Items[4] is MenuItem live)
            live.IsEnabled = LocalWindowCast.Supported && (!OperatingSystem.IsWindows() ||
                CurrentReviewAnchor() is { Shape: null, ActiveWindow: not null });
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
        if (OperatingSystem.IsMacOS())
        {
            // A combined Retina image can contain an odd pixel crop that
            // cannot round-trip through desktop points. Preserve Retina pixels
            // and project expanded 1x screens back to their native raster.
            if (MacPointer.CombinedFrame(displays,out var expanded)!=anchor.Frame)
                throw new ReviewAnchor.LayoutChangedException();
            foreach (var display in displays)
            {
                var pixels = MacPointer.DisplayPixels(screen,anchor.Frame,display);
                var crop = anchor.Selection;
                if (pixels.Intersect(crop) != crop) continue;
                var local=new PixelRect(crop.X-pixels.X,crop.Y-pixels.Y,crop.Width,crop.Height);
                return expanded.Contains(display)
                    ? new ReviewAnchor(display,display.Size,MacPointer.NativeBox(local),anchor.Backend)
                    : new ReviewAnchor(display,pixels.Size,local,anchor.Backend);
            }
            throw new IOException("请在单个屏幕上重新框选录屏区域。");
        }
        var box = SelectionBounds(screen,anchor.Frame,anchor.Selection);
        var monitor = displays.FirstOrDefault(d => d.Contains(box));
        if (monitor.Width <= 0) throw new IOException("请在单个屏幕上重新框选录屏区域。");
        return new ReviewAnchor(monitor, monitor.Size,
            new PixelRect(box.X-monitor.X,box.Y-monitor.Y,box.Width,box.Height),anchor.Backend);
    }

    private (Window Dialog, TaskCompletionSource Closed)? launchNotice;

    // 1.0.1 displayed this notice in the second process. It must not block
    // a later file handoff or turn --capture-custom into a dialog snapshot.
    private Task DismissLaunchNotice()
    {
        if (launchNotice is not { } notice ||
            settingsCaptures.LastOrDefault().Dialog != notice.Dialog) return Task.CompletedTask;
        // ShowCapturableDialog can defer closing during an F1 selection.
        // Wait until its own snapshot callback has been removed.
        if (notice.Dialog.IsVisible) notice.Dialog.Close();
        return notice.Closed.Task;
    }

    private async void RepeatLaunch()
    {
        if (closed || capturing || launchNotice != null) return;
        if (CaptureDialog != null) { settingsCaptures.LastOrDefault().Dialog?.Activate(); return; }
        if (!await CanReturnToTray())
        {
            if (!closed && !capturing) ActivateEditor(false);
            return;
        }
        if (closed || capturing || launchNotice != null) return;
        await ShowDesktopNotice("FlyPin 已在运行，可单击托盘图标截图。","FlyPin", repeat:true);
    }

    internal async void CheckDesktopAccess()
    {
        if ((tray == null || (OperatingSystem.IsLinux() && !await HasLinuxTrayHost())) &&
            !closed && !capturing && !IsVisible && CaptureDialog == null) ActivateEditor(false);
    }

    internal async void ShowDesktopError(string message) => await ShowDesktopNotice(message,"截图",captureError:true);

    private async Task ShowDesktopNotice(string message, string title, bool repeat = false, bool captureError = false)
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
        // A hidden Wayland workbench has no mapped parent. Creating a 1x1
        // owner after a portal failure can take focus from this error dialog.
        bool standalone = (repeat || captureError) && WaylandTrayDialog;
        if (!standalone) dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        if (repeat) launchNotice = (dialog, new(TaskCreationOptions.RunContinuationsAsynchronously));
        try
        {
            if (standalone) await ShowWaylandTrayDialog(dialog, () => false);
            else await ShowSettingsDialog(dialog, this);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
        finally
        {
            if (repeat && launchNotice is { } notice)
            {
                launchNotice = null;
                notice.Closed.TrySetResult();
            }
        }
    }
}
