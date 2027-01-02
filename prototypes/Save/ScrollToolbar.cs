using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class ScrollToolbar
{
#if CLASSIC_NATIVE
    // The private desktop launcher supplies deterministic frames without
    // asking the native capture backend for a desktop, cursor or wheel.
    internal static Func<CancellationToken,Task<SKBitmap?>>? SyntheticScrollFrame;
    internal static Func<bool>? TestScrollPermission { get; set; }
    internal static Func<Window,(string?,PixelRect,double,bool,int)[]>? TestScrollScreens;
#endif
    // Recorder placement is deliberately separate. Its compact mode depends
    // on a null result and the recorder has a different inset and alignment.
    internal static PixelPoint? Placement(PixelRect area, PixelRect target, double scale, int toolbarWidth = 514, int toolbarHeight = 60)
    {
        int width = (int)Math.Ceiling(toolbarWidth * scale), height = (int)Math.Ceiling(toolbarHeight * scale);
        if (width>area.Width || height>area.Height) return null;
        int gap = (int)Math.Ceiling(12 * scale);
        int x = Math.Clamp(target.X, area.X, Math.Max(area.X, area.Right - width));
        int y = Math.Clamp(target.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        if (area.Bottom - target.Bottom >= height + gap) return new(x, target.Bottom + gap);
        if (target.Y - area.Y >= height + gap) return new(x, target.Y - height - gap);
        if (area.Right - target.Right >= width + gap) return new(target.Right + gap, y);
        if (target.X - area.X >= width + gap) return new(target.X - width - gap, y);
        return null;
    }

    // LongWindow.cs (1.0.1): outer padding, grip, dimensions, direction,
    // automatic scroll and ten 36px commands with 2px margins on each side.
    private const int CaptureWidth = 8 + 17 + 98 + (96+4) + (67+4) + 10*(36+4);

    // LongCaptureLayout operates in desktop coordinates. Windows and X11
    // already give physical pixels. Mac uses points with desktop scale 1.
    // The portal has no absolute placement and docks its preview separately.
    internal const int CaptureGap = 10;

    // Only the direct Windows and X11 paths read a single physical rectangle
    // on subsequent frames. Retina and portal sources use per-output rasters.
    internal static bool CoveredDesktop(PixelRect box,PixelRect[] displays) =>
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal) &&
        box.Box().CoveredBy(displays.Select(d=>d.Box()).ToArray());

    internal readonly record struct Output(PixelRect Bounds, PixelRect Work, double Scale);

    internal static Output Home(Output[] outputs,PixelRect target) => outputs.MaxBy(output =>
    {
        var part=output.Bounds.Intersect(target);
        return (long)part.Width*part.Height;
    });

    internal static Output[] Outputs(Screens screens,PixelRect[] displays) => displays.Select(bounds =>
    {
        // RandR can split a single X11 framebuffer before the UI backend has
        // separate Screen instances. Never let its work area straddle a seam.
        var screen=screens.All.FirstOrDefault(s=>s.Bounds==bounds) ??
            screens.ScreenFromPoint(new PixelPoint(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2));
        var work=screen?.WorkingArea.Intersect(bounds) ?? bounds;
        return new Output(bounds,work.Width>0 && work.Height>0 ? work : bounds,screen?.Scaling ?? 1);
    }).ToArray();

    internal static PixelRect CapturePlacement(PixelRect work, PixelRect target, double scale,
        int stripWidth, int stripHeight)
    {
        int w = (int)Math.Ceiling(stripWidth*scale), h = (int)Math.Ceiling(stripHeight*scale);
        const int gap = CaptureGap;
        PixelRect Fit(int x,int y) => new(
            Math.Clamp(x,work.X,Math.Max(work.X,work.Right-w)),
            Math.Clamp(y,work.Y,Math.Max(work.Y,work.Bottom-h)),w,h);
        if (w <= work.Width && h <= work.Height)
        {
            int left = work.X+gap, right = work.Right-w-gap, top = work.Y+gap, bottom = work.Bottom-h-gap;
            PixelRect[] choices = [
                Fit(target.Right-w,target.Bottom+gap), Fit(target.Right-w,target.Y-h-gap),
                Fit(target.Right+gap,target.Y), Fit(target.X-w-gap,target.Y),
                Fit(left,top), Fit(right,top), Fit(left,bottom), Fit(right,bottom)
            ];
            foreach (var box in choices) if (!box.Intersects(target)) return box;
        }
        // No clear slot. Keep the strip reachable and hide it before reading
        // the next frame, rather than shrinking the user's capture rectangle.
        return Fit(target.Right-w,work.Bottom-h-gap);
    }

    internal static (int Width,int Height,PixelPoint Position,bool Manual) CaptureLayout(
        PixelRect work, PixelRect? target, double scale, bool shared, bool differentScale)
    {
        int available = Math.Max(1,(int)(work.Width/scale));
        int width = Math.Min(available,CaptureWidth);
        // A narrow screen keeps a single horizontally scrollable row.
        int height = width < CaptureWidth ? 60 : 44;
        var position = target is { } box ? CapturePlacement(work,box,scale,width,height) : default;
        bool manual = !shared && (differentScale || target == null || position.Intersects(target.Value));
        if (manual)
        {
            width = Math.Min(available,CaptureWidth+74);
            height = 60;
            if (target is { } selected) position = CapturePlacement(work,selected,scale,width,height);
        }
        return (width,height,target.HasValue ? position.Position : work.Position,manual);
    }

    internal static void EnableMove(Window bar,Control handle)
    {
        handle.Cursor = new Cursor(StandardCursorType.SizeAll);
        handle.PointerPressed += (_,e) => {
            if (e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) bar.BeginMoveDrag(e);
        };
    }

    internal static async Task<SKBitmap?> Run(ScrollSession session, PixelRect area, PixelRect region,
        PixelSize desktop, double scale, bool horizontal, WindowCast? cast = null,
        SaveWindow.ArchiveTicket? archive = null, Action<bool>? directionChanged = null)
    {
#if CLASSIC_NATIVE
        if (SyntheticScrollFrame is { } read)
            return await RunSession(session,area,region,desktop,scale,horizontal,null,archive,default,read,directionChanged);
#endif
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var mapped = desktop == area.Size ? target : CastMonitor.Map(area,desktop,region);
        var (guard,release) = cast == null && mapped is PixelRect rect ? DesktopCapture.GuardScroll(rect) : default;
        try
        {
            return await RunSession(session, area, region, desktop, scale, horizontal, cast, archive, cast?.Revoked ?? default,
                token => GrabNext(area, target, desktop, region, cast, token), directionChanged,guard);
        }
        finally { release?.Invoke(); }
    }

    internal static async Task<SKBitmap?> RunSession(ScrollSession session, PixelRect area, PixelRect region,
        PixelSize desktop, double scale, bool horizontal, WindowCast? cast, SaveWindow.ArchiveTicket? archive,
        CancellationToken revoked, Func<CancellationToken, Task<SKBitmap?>> read, Action<bool>? directionChanged = null,
        ScrollVisibility? guard = null, Func<IScrollWheel>? virtualWheel = null)
    {
        LongCaptureSettings settings;
        try { settings = LongCaptureSettings.Read(Portable.Data); }
        catch (Exception) { settings = LongCaptureSettings.Defaults; }
        var target = new PixelRect(area.X + region.X, area.Y + region.Y, region.Width, region.Height);
        var placementTarget = desktop == area.Size ? target : CastMonitor.Map(area, desktop, region);
        var editor = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
        var panelArea = area;
        Output[]? panelOutputs = null;
        if (cast==null && !OperatingSystem.IsMacOS() && !DesktopCapture.UsesPortal && editor!=null && desktop==area.Size)
        {
            var displays=DesktopCapture.Displays(editor.Screens,false).Areas;
            if (displays.Length>1 && !displays.Contains(area) && DesktopCapture.Combined(displays)==area)
            {
                if (!CoveredDesktop(target,displays)) throw new IOException("选区包含屏幕之间的空隙，请重新框选。");
                panelOutputs=Outputs(editor.Screens,displays);
            }
        }
        var work = area;
        if (panelOutputs!=null)
        {
            var home=Home(panelOutputs,target);
            panelArea=home.Bounds;
            work=home.Work;
            scale=home.Scale;
        }
        else if (!DesktopCapture.UsesPortal && editor?.Screens.All.FirstOrDefault(s => s.Bounds == area) is { } screen)
        {
            var inset = screen.WorkingArea.Intersect(area);
            if (inset.Width > 0 && inset.Height > 0) work = inset;
        }
        // A native Retina screenshot has backing pixels, but the window,
        // working area and CastMonitor.Map result all use desktop points.
        // Only that exact mapping can keep the live 1.0.1 scroll workflow.
        bool retina = OperatingSystem.IsMacOS() && cast == null && scale > 1 &&
            desktop.Width == Math.Round(area.Width*scale) && desktop.Height == Math.Round(area.Height*scale);
        double units = MacPointer.DesktopScale(scale);
        var (stripWidth,stripHeight,position,manual) = CaptureLayout(work,DesktopCapture.UsesPortal ? null : placementTarget,
            units,cast != null,desktop != area.Size && !retina);
        var status = new TextBlock { Name = "dimensions", Width = 98, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        string Dimensions() => session.Horizontal ? $"{session.Length} × {session.Cross}" : $"{session.Cross} × {session.Length}";
        status.Text = Dimensions();
        var axis = new ComboBox { Name = "direction", ItemsSource = new[] { "垂直", "水平" },
            SelectedIndex = horizontal ? 1 : 0, Width = 96, Height = 34, IsEnabled = !session.HasScrolled };
        Avalonia.Automation.AutomationProperties.SetName(axis,"拼接方向");
        using var pointer = new ScrollPointer(horizontal, finalCanvas:true);
        var trim = new MenuItem { Header = "反向滚动时裁去末端", ToggleType = MenuItemToggleType.CheckBox, IsChecked = settings.LongTrimReverse };
        bool canStamp = !DesktopCapture.UsesPortal || cast?.HasScrollCursor == true;
        var include = new MenuItem { Header = "长图保留一个鼠标指针", IsVisible = canStamp, ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = canStamp && settings.LongIncludeCursor };
        include.Click += (_,_) => pointer.Clear();
        bool needsMacAccess = OperatingSystem.IsMacOS() && virtualWheel==null && !MacPointer.CanPostScroll();
        bool CanAuto() => !needsMacAccess && (!DesktopCapture.UsesPortal || cast?.CanScroll == true);
        var auto = new CheckBox { Name = "auto", Content = "自动", Width = 67, Height = 34, MinHeight = 24,
            IsEnabled = CanAuto() };
        if (needsMacAccess) Avalonia.Automation.AutomationProperties.SetHelpText(auto,MacPointer.ScrollPermissionHint);
        Avalonia.Automation.AutomationProperties.SetName(auto, "自动滚动");
        void UpdateAutoTip()
        {
            string label = auto.IsChecked == true ? "停止自动滚动" : "开始自动滚动";
            if (settings.LongShortcuts) label += "（A）";
            if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal && auto.IsChecked != true)
                label += "。点击后指针移到选区中心";
            ToolTip.SetTip(auto, needsMacAccess ? MacPointer.ScrollPermissionHint : !auto.IsEnabled ? "在设置 → 截图 → 长截图允许共享窗口滚动，需桌面授权。"
                : label + "。"+ (cast != null ? "把指针移到共享选区中心并滚动。移回控制栏可停止。"
                : horizontal ? "向右滚动选区中心的窗口。" : "滚动选区中心的窗口，沿用上一次手动滚动方向。"));
        }
        UpdateAutoTip();
        var grip = new TextBlock { Text = "⠿", Width = 17, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,Padding = new Thickness(0,7) };
        ToolTip.SetTip(grip,"拖动工具栏");
        Avalonia.Automation.AutomationProperties.SetName(grip,"拖动工具栏");
        string Hint(string name,string key) => settings.LongShortcuts ? name+"（"+key+"）" : name;
        string ctrl = OperatingSystem.IsMacOS() ? "Cmd+" : "Ctrl+";
        var restart = ScrollPanels.Icon("restart","重新开始",Hint("重新开始","L"),RegionAction.Refresh);
        var preview = ScrollPanels.Icon("toggleLongPreview","预览","拼接预览","M2 2 H20 V20 H2 Z M6 8 H16 M6 12 H16 M6 16 H12");
        var pdf = ScrollPanels.Icon("splitPdf","分片 PDF","分片 PDF","M4 1 H14 L19 6 V21 H4 Z M14 1 V6 H19 M7 10 H16 M7 14 H16 M7 18 H13");
        var quick = ScrollPanels.Icon("quickLong","快速保存",Hint("快速保存",ctrl+"Shift+S"),RegionAction.QuickSave);
        var ocr = ScrollPanels.Icon("ocrLong","识字",Hint("识字","Shift+C"),RegionAction.Ocr);
        var pin = ScrollPanels.Icon("pinLong","贴图",Hint("贴图",ctrl+"T"),RegionAction.Pin);
        var save = ScrollPanels.Icon("saveLong","保存",Hint("保存",ctrl+"S"),RegionAction.Save);
        // LongWindow uses the E70F pen glyph for the workbench command.
        var done = ScrollPanels.Icon("done","完成",Hint("送到工作台","E"),RegionAction.Pen);
        var copy = ScrollPanels.Icon("copyLong","复制",Hint("复制",ctrl+"C"),RegionAction.Copy,true);
        var cancel = ScrollPanels.Icon("closeLong","取消","结束（Esc）",RegionAction.Cancel);
        var next = new Button { Width = 70, Content = "下一帧", Padding = new Thickness(6,3), IsVisible = manual };
        var outputs = new[] { pdf,quick,ocr,pin,save,copy };
        foreach (var item in outputs) item.IsEnabled = editor != null;
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4,0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { grip,status,axis,auto,restart,preview,pdf,quick,ocr,pin,save,done,copy,cancel,next } };
        foreach (var control in controls.Children.Skip(2)) control.Margin = new Thickness(2,0);
        var detail = new MenuItem { Header = "查看完整长图…" };
        controls.ContextMenu = new ContextMenu { ItemsSource = new Control[] { detail,trim,include } };
        var grid = new ScrollViewer { Content = controls,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        // Wayland does not allow absolute desktop positioning. Keep the
        // thumbnail on the toolbar's surface. A nested xdg_popup must not
        // outlive its parent when acquiring a frame or showing a modal.
        Grid? portalDock = DesktopCapture.UsesPortal ?
            new Grid { RowDefinitions=new RowDefinitions("Auto,Auto"), Children = { grid } } : null;
        using var feedback = new ScrollFeedback((Control?)portalDock ?? grid,status);
        var bar = new Window {
            Title = "FlyPin 滚动截图", Width = stripWidth,
            Height = stripHeight, CanResize = false,
            WindowDecorations = WindowDecorations.None, Topmost = true, ShowActivated = false,
            ShowInTaskbar = false, Content = feedback, WindowStartupLocation = WindowStartupLocation.Manual
        };
        if (portalDock != null)
        {
            grid.Height=bar.Height;
            grid.Bind(ScrollViewer.BackgroundProperty,bar.GetResourceObservable("FlyPinPanel"));
            bar.TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
            bar.Background=Brushes.Transparent;
        }
        else
        {
            bar.Bind(Window.BackgroundProperty,bar.GetResourceObservable("FlyPinPanel"));
            bar.Position = position;
        }
        using var mask=cast is { HideRecordingControls:true }
            ? cast.Monitor is { } output && output.Logical==area &&
                area.Size==desktop && scale==1 && area.Contains(target)
                ? new ScrollMask(bar,area,target)
                : throw new IOException("显示器坐标或共享尺寸不符，无法启动长图遮罩。")
            : null;
        if (mask!=null)
        {
            var source=read;
            read=token=>mask.Guard(source,token);
        }
        EnableMove(bar,grip);
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(bar,picker:true);
        using var panels = new ScrollPanels(bar,panelArea,cast == null && !DesktopCapture.UsesPortal ? placementTarget : null,
            units,portalDock,region,desktop,preview,maskSelection: mask != null ? target : null,outputs:panelOutputs);
        // Sharing ends independently of the document. It must cancel the wheel
        // and any pending read, but never an active save or the user's decision.
        using var stop = new CancellationTokenSource();
        using var capture = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, revoked);
        bool accepted = false, take = false, closed = false, previewRequested = false;
        bool reviewing = false, matched = true;
        // screencapture may be authorized separately from the host. Only a
        // positive preflight followed by denial establishes a revocation.
        bool hadPermission=false;
        bool LostPermission()
        {
            if (!OperatingSystem.IsMacOS() || cast!=null) return false;
#if CLASSIC_NATIVE
            bool allowed=TestScrollPermission?.Invoke() ?? MacPointer.CanReadScreen();
#else
            bool allowed=MacPointer.CanReadScreen();
#endif
            hadPermission |= allowed;
            return hadPermission && !allowed;
        }
        // Direct desktop capture uses absolute coordinates. Once the layout
        // changes they may point at a different source, even on the same root.
        var originalLayout = cast==null && !DesktopCapture.UsesPortal && !OperatingSystem.IsMacOS()
            ? RecordingControlsWin.LayoutOf(bar) : null;
        using var x11Layout = originalLayout!=null && OperatingSystem.IsLinux()
            ? new DesktopCapture.X11RecordingLayout() : null;
        TaskCompletionSource? resumeAction = null;
        ScrollDriver? driver = null;
        int direction = 1, missed = 0;
        void Message(string text) => feedback.Report(bar,Dimensions(),text,panelArea,
            cast==null ? placementTarget : null, reviewing || text=="滚动后点下一帧");
        void RememberShared(int prepended)
        {
            if (include.IsChecked != true || cast?.HasScrollCursor != true) return;
            var cursor = cast.ScrollCursor;
            pointer.RememberSample(session.Position,prepended,session.Length,cursor?.Sample(region),cursor?.Hotspot ?? default);
        }
        void RememberPointer(SKBitmap frame, int prepended)
        {
            if (include.IsChecked != true) return;
            if (DesktopCapture.UsesPortal) { RememberShared(prepended); return; }
            var bounds = OperatingSystem.IsMacOS() ? region : target;
            pointer.Remember(bounds,session.Position,prepended,frame,desktop.Width,area,
                documentLength:session.Length);
        }
        void StopAuto(string? message = null)
        {
            var previous = driver;
            driver = null;
            previous?.Dispose();
            auto.IsChecked = false;
            next.IsEnabled = !previewRequested;
            if (message != null) Message(message);
        }
        auto.IsCheckedChanged += (_, _) =>
        {
            UpdateAutoTip();
            if (auto.IsChecked == true && auto.IsEnabled && !capture.IsCancellationRequested && !previewRequested)
            {
                PixelRect? startButton=null;
                if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal && cast==null &&
                    virtualWheel==null && auto.IsPointerOver && bar.IsVisible)
                {
                    var origin=auto.PointToScreen(default);
                    var end=auto.PointToScreen(new Point(auto.Bounds.Width,auto.Bounds.Height));
                    startButton=new PixelRect(origin.X,origin.Y,end.X-origin.X,end.Y-origin.Y);
                }
                IScrollWheel? target=virtualWheel?.Invoke();
                if (OperatingSystem.IsMacOS() && cast==null && virtualWheel==null)
                {
                    // Bind while the user enables scrolling, before the next
                    // capture can yield to a different foreground window.
                    try { target=new MacScrollWheel(ScrollDriver.Center(area,desktop,region)); }
                    catch (IOException ex) { StopAuto(ex.Message); return; }
                }
                driver = new ScrollDriver(area, desktop, region, cast, horizontal, direction, capture.Token,target)
                    { X11StartButton=startButton };
                take = false;
                next.IsEnabled = false;
                Message(horizontal ? "正在向右滚动" :
                    direction > 0 ? "正在向下滚动" : "正在向上滚动");
            }
            else if (driver != null) StopAuto("已停止自动滚动");
        };
        if (cast?.CanScroll == true)
            bar.PointerEntered += (_, _) => { if (driver != null) StopAuto("指针已返回，自动滚动停止。"); };
        void Complete() { accepted = true; stop.Cancel(); }
        ScrollAction requested = ScrollAction.Preview;
        using var controller = editor?.AttachScrollController(bar, Complete,stop.Cancel,
            () => RequestAction(ScrollAction.Configure),placementTarget);
        done.Click += (_, _) => Complete();
        cancel.Click += (_, _) => stop.Cancel();
        next.Click += (_, _) => take = true;
        void UpdateAvailability(bool ready)
        {
            preview.IsEnabled = detail.IsEnabled = done.IsEnabled = ready;
            foreach (var item in outputs) item.IsEnabled = ready && editor != null;
            restart.IsEnabled = ready && !reviewing;
            next.IsEnabled = restart.IsEnabled && driver == null;
            axis.IsEnabled = ready && !reviewing && !session.HasScrolled;
            auto.IsEnabled = ready && !reviewing && CanAuto();
        }
        Button? resumeFocus = null;
        void RequestAction(ScrollAction action)
        {
            if (!preview.IsEnabled || stop.IsCancellationRequested) return;
            if (action is ScrollAction.Restart or ScrollAction.ChangeAxis && capture.IsCancellationRequested) return;
            // Disabling a command removes keyboard focus, so remember the
            // originating button before a child dialog changes its owner.
            resumeFocus = outputs.FirstOrDefault(item => item.IsKeyboardFocusWithin);
            requested = action;
            previewRequested = true;
            if (action != ScrollAction.TogglePreview || !panels.CanShowLive)
            {
                if (driver != null) StopAuto("操作结束后可重新开启自动滚动。");
                take = false;
            }
            UpdateAvailability(false);
            resumeAction?.TrySetResult();
        }
        void KeepResult(string? detail = null, string? reason = null)
        {
            if (reviewing || stop.IsCancellationRequested) return;
            reviewing = true;
            capture.Cancel();
            if (mask!=null)
            {
                // The user may keep the last image open for review.
                // End the whole-monitor grant now. The enclosing await
                // using joins this same idempotent disposal on exit.
                mask.Dispose();
                _=cast!.DisposeAsync().AsTask();
            }
            StopAuto();
            take = false;
            if (requested is ScrollAction.Restart or ScrollAction.ChangeAxis) previewRequested = false;
            auto.IsEnabled = next.IsEnabled = false;
            auto.IsVisible = next.IsVisible = trim.IsVisible = include.IsVisible = false;
            panels.Dispose();
            UpdateAvailability(!previewRequested);
            ToolTip.SetTip(preview, "预览或保存当前长图，不再读取屏幕");
            bar.Title = "FlyPin · 长截图已停止";
            Message((reason ?? (revoked.IsCancellationRequested ? "共享已结束" : "取帧已停止")) +
                $" · 已保留 {session.Length} px，可保存或完成");
            if (!string.IsNullOrWhiteSpace(detail)) ToolTip.SetTip(status, Avalonia.Automation.AutomationProperties.GetHelpText(status) + "\n" + detail);
        }
        axis.SelectionChanged += (_,_) => {
            if (axis.IsEnabled && axis.SelectedIndex != (horizontal ? 1 : 0)) RequestAction(ScrollAction.ChangeAxis);
        };
        restart.Click += (_,_) => RequestAction(ScrollAction.Restart);
        preview.Click += (_,_) => RequestAction(ScrollAction.TogglePreview);
        detail.Click += (_,_) => RequestAction(ScrollAction.Preview);
        pdf.Click += (_,_) => RequestAction(ScrollAction.Pdf);
        quick.Click += (_,_) => RequestAction(ScrollAction.QuickSave);
        ocr.Click += (_,_) => RequestAction(ScrollAction.Ocr);
        pin.Click += (_,_) => RequestAction(ScrollAction.Pin);
        save.Click += (_,_) => RequestAction(ScrollAction.Save);
        copy.Click += (_,_) => RequestAction(ScrollAction.Copy);
        bar.Closed += (_, _) => { closed = true; stop.Cancel(); };
        bar.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            var action = ScrollActions.ToolbarCommand(e.Key,e.KeyModifiers,settings.LongShortcuts && preview.IsEnabled);
            if (action == null) return;
            e.Handled = true;
            switch (action.Value)
            {
                case ScrollAction.Cancel: stop.Cancel(); break;
                case ScrollAction.Done: Complete(); break;
                case ScrollAction.Auto:
                    if (auto.IsEnabled) auto.IsChecked = auto.IsChecked != true;
                    else if (needsMacAccess) Message(MacPointer.ScrollPermissionHint);
                    break;
                default:
                    if (editor != null) RequestAction(action.Value);
                    break;
            }
        },RoutingStrategies.Tunnel);
        const string blocked = "目标被遮挡，请移开其他窗口后继续。";
        bool StopForSourceLoss(string? detail = null)
        {
            if (LostPermission())
            {
                KeepResult(detail,"屏幕录制权限已撤回");
                return true;
            }
            if (originalLayout==null) return false;
#if CLASSIC_NATIVE
            var current=TestScrollScreens?.Invoke(bar) ?? RecordingControlsWin.LayoutOf(bar);
#else
            var current=RecordingControlsWin.LayoutOf(bar);
#endif
            if (originalLayout.SequenceEqual(current) && x11Layout?.Matches()!=false) return false;
            KeepResult(detail,"屏幕布局已改变");
            var screens=bar.Screens;
            var bounds=new PixelRect(bar.Position,PixelSize.FromSize(bar.ClientSize,bar.RenderScaling));
            if (!screens.All.Any(s=>s.WorkingArea.Intersect(bounds)==bounds) &&
                (screens.Primary ?? screens.All.FirstOrDefault()) is { } home)
                bar.Position=home.WorkingArea.Position;
            return true;
        }
        bool Occluded()
        {
            if (guard == null || guard.Visible()) return false;
            StopAuto(blocked);
            if (matched) panels.Update(session,false);
            matched = false;
            missed = 0;
            return true;
        }
        bool HideOverlays()
        {
            bool hideBar=manual || panels.OverlapsSelection;
            // An attached Wayland preview hides with its parent. Keep its
            // layout intact until the replacement frame arrives.
            bool hidePreview=panels.PreviewOverlapsSelection;
            if (hidePreview) panels.Suspend();
            if (hideBar) bar.Hide();
            return hideBar || hidePreview;
        }
        var token = stop.Token;
        try
        {
            RememberShared(0);
            panels.Start();
            bar.Show();
            panels.Update(session,true);
            if (manual) Message("滚动后点下一帧");
            if (!revoked.IsCancellationRequested) await Task.Delay(450, token);
            if (mask!=null && !revoked.IsCancellationRequested) await mask.Start(token);
            while (!token.IsCancellationRequested)
            {
                if (revoked.IsCancellationRequested) KeepResult();
                if (!reviewing) StopForSourceLoss();
                if (reviewing && !previewRequested)
                {
                    // No polling or acquisition while reviewing the last good frame.
                    resumeAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await resumeAction.Task.WaitAsync(token);
                    resumeAction = null;
                    continue;
                }
                if (previewRequested)
                {
                    // Serialize every output with frame acquisition. No pending
                    // Append can mutate the document while its snapshot is used.
                    previewRequested = false;
                    var action = requested;
                    if (!reviewing && action != ScrollAction.TogglePreview) Message("已暂停拼接");
                    try
                    {
                        if (action == ScrollAction.TogglePreview)
                        {
                            if (panels.Toggle(session,matched)) continue;
                            if (driver != null) StopAuto();
                            action = ScrollAction.Preview;
                        }
                        if (action == ScrollAction.Configure && editor != null)
                        {
                            // The controller serializes settings with acquisition. The bar
                            // cannot send a wheel event or append a settings window frame.
                            if (!bar.IsVisible) bar.Show();
                            bar.Activate();
                            await editor.ConfigureActiveScroll(bar);
                            if (closed || token.IsCancellationRequested) continue;
                            var updated = LongCaptureSettings.Read(Portable.Data);
                            if (updated.LongTrimReverse != settings.LongTrimReverse)
                                trim.IsChecked = updated.LongTrimReverse;
                            if (updated.LongIncludeCursor != settings.LongIncludeCursor)
                            {
                                include.IsChecked = updated.LongIncludeCursor && canStamp;
                                pointer.Clear();
                            }
                            settings = updated;
                            UpdateAutoTip();
                            ToolTip.SetTip(restart,Hint("重新开始","L"));
                            ToolTip.SetTip(quick,Hint("快速保存",ctrl+"Shift+S"));
                            ToolTip.SetTip(ocr,Hint("识字","Shift+C"));
                            ToolTip.SetTip(pin,Hint("贴图",ctrl+"T"));
                            ToolTip.SetTip(save,Hint("保存",ctrl+"S"));
                            ToolTip.SetTip(done,Hint("送到工作台","E"));
                            ToolTip.SetTip(copy,Hint("复制",ctrl+"C"));
                            Message($"已拼接 {session.Length} px");
                            continue;
                        }
                        if (action is ScrollAction.ChangeAxis or ScrollAction.Restart)
                        {
                            bool changing=action==ScrollAction.ChangeAxis;
                            if (changing && session.HasScrolled) { Message("已滚动，无法更改方向"); continue; }
                            bool across=changing ? axis.SelectedIndex==1 : horizontal;
                            ScrollSession.CheckSize(across ? region.Height : region.Width,
                                across ? region.Width : region.Height);
                            if (session.HasScrolled && !await ConfirmRestart(bar,editor,capture.Token))
                            {
                                Message("已取消，拼接结果已保留");
                                continue;
                            }
                            HideOverlays();
                            await Task.Delay(350, capture.Token);
                            if (bar.IsVisible && panels.OverlapsSelection || panels.PreviewOverlapsSelection || Occluded()) continue;
                            using var request = CancellationTokenSource.CreateLinkedTokenSource(capture.Token);
                            request.CancelAfter(TimeSpan.FromSeconds(90));
                            int beforeRead = panels.CoverageVersion;
                            // Confirmation and compositor delays can outlive the
                            // original grant. Never replace the last good document.
                            if (StopForSourceLoss()) continue;
                            using var fresh = await read(request.Token);
                            request.Token.ThrowIfCancellationRequested();
                            if (StopForSourceLoss()) continue;
                            if (beforeRead != panels.CoverageVersion || Occluded()) continue;
                            if (fresh == null) Message("未获得新画面，已保留原拼接");
                            else if (fresh.Width!=region.Width || fresh.Height!=region.Height)
                                Message("选区大小已变化，已保留原拼接");
                            else
                            {
                                // Both changes start from the current screen. Leave
                                // the old session and axis intact on a failed read.
                                var replacement = await Task.Run(() => new ScrollSession(fresh,across), request.Token);
                                request.Token.ThrowIfCancellationRequested();
                                if (StopForSourceLoss()) continue;
                                session = replacement;
                                horizontal=across;
                                if (changing) directionChanged?.Invoke(horizontal);
                                UpdateAutoTip();
                                pointer.Reset(horizontal);
                                RememberPointer(fresh,0);
                                direction = 1;
                                missed = 0;
                                matched = true;
                                panels.Update(session,true);
                                Message(changing ? $"已拼接 {session.Length} px" : "已从当前画面重新开始");
                            }
                        }
                        else
                        {
                            using var snapshot = await Task.Run(session.Finish, token);
                            token.ThrowIfCancellationRequested();
                            if (include.IsChecked == true) pointer.Draw(snapshot,allowPartial:true);
                            snapshot.SetImmutable();
                            if (action == ScrollAction.Preview)
                            {
                                await SaveWindow.ShowScrollPreview(bar, snapshot, horizontal, token, archive,
                                    session.Position, horizontal ? region.Width : region.Height, capture.Token);
                                if (!capture.IsCancellationRequested) Message("已继续拼接");
                            }
                            else if (editor != null)
                            {
                                bool ok = await editor.RunScrollAction(action, bar, snapshot, horizontal, token, archive);
                                if (ok && action is ScrollAction.Copy or ScrollAction.Pin or ScrollAction.Save or ScrollAction.QuickSave)
                                {
                                    stop.Cancel();
                                    continue;
                                }
                                Message(reviewing
                                    ? !ok ? "已取消，仍可保存或完成" : action == ScrollAction.Ocr
                                        ? "识字已结束，可保存或完成" : ScrollActions.Message(action)
                                    : ok ? ScrollActions.Message(action) : "已取消，继续拼接");
                            }
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        Message("本次操作已取消，拼接结果已保留");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Message(ex.Message); }
                    finally
                    {
                        if (!closed && !bar.IsVisible && !token.IsCancellationRequested) bar.Show();
                        if (!closed && !token.IsCancellationRequested) panels.Resume();
                        axis.SelectedIndex = horizontal ? 1 : 0;
                        UpdateAvailability(!token.IsCancellationRequested);
                        if (!closed && !token.IsCancellationRequested && bar.IsVisible &&
                            resumeFocus is { IsEnabled:true } button && !bar.OwnedWindows.Any(w => w.IsVisible))
                            button.Focus();
                        resumeFocus = null;
                    }
                    // Let the compositor remove the preview before reading the desktop again.
                    if (!capture.IsCancellationRequested) await Task.Delay(450, token);
                    continue;
                }
                var pulse = driver;
                if (manual && !take && pulse == null) { await Task.Delay(100, token); continue; }
                if (HideOverlays())
                {
                    take = false;
                    await Task.Delay(350, token);
                }
                try
                {
                    capture.Token.ThrowIfCancellationRequested();
                    if (Occluded()) { await Task.Delay(220,token); continue; }
                    if (pulse != null && missed == 0)
                    {
                        if (pulse != driver || previewRequested) continue;
                        try
                        {
                            if (StopForSourceLoss()) continue;
                            await pulse.Step();
                            await Task.Delay(280, capture.Token);
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            if (pulse == driver) StopAuto(ex is OperationCanceledException
                                ? "自动滚动超时，已停止。" : ex.Message);
                            continue;
                        }
                        if (token.IsCancellationRequested || previewRequested) continue;
                    }
                    bool cut = trim.IsChecked == true;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(capture.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    if (bar.IsVisible && panels.OverlapsSelection || panels.PreviewOverlapsSelection) continue;
                    int version = panels.CoverageVersion;
                    if (StopForSourceLoss()) continue;
                    using var frame = await read(timeout.Token);
                    capture.Token.ThrowIfCancellationRequested();
                    if (StopForSourceLoss()) continue;
                    if (version != panels.CoverageVersion || Occluded()) { await Task.Delay(220,token); continue; }
                    if (frame == null)
                    {
                        if (matched && cast?.CursorOnly == true) RememberShared(0);
                        if (pulse != null && pulse == driver && pulse.Observe(0) is string idle) StopAuto(idle);
                        if (manual) Message("已取消，可重试");
                        else await Task.Delay(220,capture.Token);
                        continue;
                    }
                    int previous = session.Position, length = session.Length;
                    int? delta = await Task.Run(() => session.Append(frame, cut), capture.Token);
                    capture.Token.ThrowIfCancellationRequested();
                    bool recovered = !matched && delta != null;
                    if (delta != 0 || !matched)
                    {
                        matched = delta.HasValue;
                        panels.Update(session,matched);
                    }
                    axis.IsEnabled = !session.HasScrolled && !previewRequested;
                    if (delta is int shift) RememberPointer(frame,Math.Max(0, -previous - shift));
                    if (delta == null)
                    {
                        // Let a slow page finish repainting before sending another wheel event.
                        if (++missed < 3) Message("正在重新读取当前画面…");
                        else StopAuto("画面重叠不足，请慢慢回滚到上一处，再继续。");
                    }
                    else
                    {
                        missed = 0;
                        if (length > session.Length && driver != null) StopAuto("反向滚动已裁去末端，自动滚动已停止。");
                        else if (pulse != null && pulse == driver && pulse.Observe(delta) is string end) StopAuto(end);
                        else if (delta != 0 || manual || recovered) Message($"已拼接 {session.Length} px");
                    }
                    // 1.0.1 sends horizontal wheel events to the right even after a manual rollback.
                    if (pulse == null && !horizontal && delta is int moved && moved != 0) direction = Math.Sign(moved);
                }
                catch (Exception) when (revoked.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    KeepResult();
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    StopAuto("取帧超时，可重试");
                }
                catch (ScrollLimitException ex)
                {
                    StopAuto(ex.Message);
                    matched = false;
                    panels.Update(session,false);
                    manual = true;
                    next.IsVisible = true;
                    bar.Height = 60;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (cast != null) KeepResult(ex.Message);
                    else if (StopForSourceLoss(ex.Message)) continue;
                    else
                    {
                        StopAuto(ex.Message);
                        manual = true;
                        next.IsVisible = true;
                        bar.Height = 60;
                    }
                }
                finally
                {
                    if (!closed && !bar.IsVisible && !token.IsCancellationRequested) bar.Show();
                    if (!closed && !token.IsCancellationRequested) panels.Resume();
                }
                if (!capture.IsCancellationRequested) await Task.Delay(220, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            driver?.Dispose();
            panels.Dispose();
            if (!closed) bar.Close();
        }
        if (!accepted && (session.Length <= (horizontal ? region.Width : region.Height) ||
            archive?.Wants(ArchiveTrigger.Long) != true)) return null;
        var result = session.Finish();
        if (include.IsChecked == true) pointer.Draw(result,allowPartial:true);
        if (!accepted)
        {
            using (result) archive?.Save(ArchiveTrigger.Long, result);
            return null;
        }
        return result;
    }

    private static async Task<bool> ConfirmRestart(Window owner, SaveWindow? editor, CancellationToken token)
    {
        var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
        var confirm = new Button { Content = "重新开始" };
        var dialog = new Window { Title = "重新开始长截图", Width = 385, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true, CanResize = false,
            Content = new StackPanel { Margin = new(18), Spacing = 16, Children = {
                new TextBlock { Text = "清空已经拼接的长图，从当前画面重新开始？", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel,confirm } }
            } } };
        cancel.Click += (_,_) => dialog.Close(false);
        confirm.Click += (_,_) => dialog.Close(true);
        dialog.Opened += (_,_) => cancel.Focus();
        using var stop = token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (dialog.IsVisible) dialog.Close(false);
        }));
        token.ThrowIfCancellationRequested();
        return editor != null ? await editor.ShowSettingsDialog(dialog,owner) : await dialog.ShowDialog<bool>(owner);
    }

    private static async Task<SKBitmap?> GrabNext(PixelRect area, PixelRect target, PixelSize size,
        PixelRect region, WindowCast? cast, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() && !DesktopCapture.UsesPortal && size == area.Size)
            return await DesktopCapture.Grab(target, false, token);
        using var frame = cast == null ? await DesktopCapture.Grab(area, false, token) : await cast.Read(false,token);
        if (frame == null) return null;
        using var crop = new SKBitmap();
        if (frame.Width != size.Width || frame.Height != size.Height ||
            !frame.ExtractSubset(crop, new SKRectI(region.X, region.Y, region.Right, region.Bottom)))
            throw new IOException("屏幕已变化，请重新选择。");
        return crop.Copy();
    }
}
