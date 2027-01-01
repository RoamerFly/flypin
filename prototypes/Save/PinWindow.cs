using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform.Storage;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow : Window
{
    private sealed record Layout(int X, int Y, double Scale, int Selected = 0, int? PausedFrame = null,
        PinTransform Effects = default, string[]? Groups = null, bool GroupHidden = false,
        string? Title = null, double Opacity = 1, bool Locked = false, bool Shadow = false, bool Through = false,
        bool TopMost = true);
    private static string Store => Path.Combine(Portable.Data, "pin-prototype");
    private readonly Guid id;
    internal Action<PinWindow>? QuickPin;
    private Bitmap? bitmap;
    private readonly Action<string> report;
    // All destinations receive an immutable PNG snapshot, never the moving
    // selection or the disposable bitmap backing this window.
    private sealed record ImageActions(Func<Window,byte[],Task> Copy,Action<PinWindow,byte[]> Recognize,
        Func<PinWindow,byte[],int?,Task> Translate);
    private ImageActions photo = new(PublishBitmap,
        (pin,png) => new OcrWindow(SkiaSharp.SKImage.FromEncodedData(png),0,workbenchReview:true) { Archive=pin.Archive }.Show(pin),
        async (pin,png,language) =>
        {
            if (pin.SessionOwner is { } host) await host.TranslatePin(pin,png,pin.Archive,language);
            else
            {
                var dialog = new LanguageWindow("", () => SkiaSharp.SKBitmap.Decode(png)
                    ?? throw new IOException("无法读取贴图快照。"), null, pin.Archive);
                await dialog.ShowDialog(pin);
            }
        });
    private readonly MenuItem keep = new() { Header = "重启后保留" };
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Viewbox? nudgeHint;
    private IDisposable? nudgeTimeout;

    private void HideNudgeHint()
    {
        nudgeTimeout?.Dispose();
        nudgeTimeout = null;
        if (nudgeHint != null) nudgeHint.IsVisible = false;
    }

    private void ShowNudgeHint()
    {
        if (!IsActive || !IsVisible || locked || exiting || editingForSave || !IsHitTestVisible ||
            Content is not Border { Child: Grid host }) return;
        if (nudgeHint == null)
        {
            // Keep the notice outside the image, text card and annotation layers.
            nudgeHint = new Viewbox {
                IsHitTestVisible = false, Focusable = false, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Child = new Border {
                    Background = Brush.Parse("#EB18232F"), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10,6),
                    Child = new TextBlock { Name = "PinNudgeHint", Text = "无法微调，请拖动贴图",
                        FontSize = 13, Foreground = Brushes.White, IsHitTestVisible = false }
                }
            };
            host.Children.Add(nudgeHint);
        }
        nudgeHint.IsVisible = true;
        nudgeTimeout?.Dispose();
        nudgeTimeout = DispatcherTimer.RunOnce(HideNudgeHint, TimeSpan.FromMilliseconds(1800));
    }
    private double zoom;
    private bool persisted;
    private bool exiting;
    private string FileName(string extension) => Path.Combine(CurrentStore, id.ToString("N") + extension);

    internal PinWindow(Bitmap snapshot, Action<string> report, Guid? restoredId = null, GifFrames? frames = null)
        : this(snapshot, report, restoredId, null, null, frames:frames) { }

    private PinWindow(Bitmap? snapshot, Action<string> report, Guid? restoredId, string[]? files, Func<string[],Task>? expand, string? text = null, GifFrames? frames = null)
    {
        this.report = report;
        bitmap = snapshot;
        animation = frames;
        paths = files;
        original = text;
        this.expand = expand;
        id = restoredId ?? Guid.NewGuid();
        persisted = restoredId.HasValue;
        // A remapped GNOME surface gets a new compositor identity. Give its
        // replacement an opaque label which never contains the image path.
        Title = "FlyPin 贴图";
        WindowDecorations = WindowDecorations.None;
        if (OperatingSystem.IsLinux()) WaylandProperties.SetAppId(this, "org.flypin.pin");
        Topmost = true;
        if (DesktopCapture.UsesPortal) UpdateWaylandPinTitle();
        Focusable = true;
        Activated += (_, _) => Focus();
        Deactivated += (_, _) => HideNudgeHint();
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        var copy = new MenuItem { Header = "复制当前图像", InputGesture = new KeyGesture(Key.C, DesktopKeys.Primary) };
        copy.Click += (_, _) => Copy();
        pass.Click += (_, _) => PassThrough();
        close.Click += (_, _) => Close();
        keep.Click += (_, _) => TogglePersistence();
        UpdateMenu();
        var menu = new List<MenuItem>();
        var more = new MenuItem { Header = "更多操作" };
        var recognize = new MenuItem { Header = "文字", InputGesture = new KeyGesture(Key.C, KeyModifiers.Shift) };
        var translate = new MenuItem { Header = "翻译", InputGesture = new KeyGesture(Key.Q, DesktopKeys.Primary) };
        Control body;
        if (text != null)
        {
            textCard = BuildTextPin(menu,text);
            AddEffects(menu);
            picture = new Image { IsVisible = false, Stretch = Stretch.Uniform };
            var cardHost = (Grid)WithCrop(picture,menu);
            cardHost.Children.Insert(0,textCard);
            body = cardHost;
        }
        else if (files == null)
        {
            var read = new MenuItem { Header = "识别" };
            recognize.Click += (_, _) => {
                try { photo.Recognize(this,RecognitionInput()); }
                catch (Exception ex) { report(ex.Message); }
            };
            read.Items.Add(recognize);
            async Task TranslateFrame(int? language = null)
            {
                if (exiting || !IsVisible || !IsEnabled || !translate.IsEnabled) return;
                translate.IsEnabled = false;
                try
                {
                    if (pen != null || cropping != null) throw new IOException("请先结束绘制或裁剪。");
                    await photo.Translate(this,RecognitionInput(),language);
                }
                catch (Exception error) { if (!exiting) report("无法打开翻译与提取。" + error.Message); }
                finally { if (!exiting) translate.IsEnabled = true; }
            }
            translate.Click += async (_, _) => await TranslateFrame();
            var translationTarget = new MenuItem { Header = "翻译为" };
            for (int i = 0; i < LanguageService.Names.Length; i++)
            {
                int index = i;
                var item = new MenuItem { Header = LanguageService.Names[i] };
                item.Click += async (_, _) => await TranslateFrame(index);
                translationTarget.Items.Add(item);
            }
            var barcode = new MenuItem { Header = "二维码 / 条码" };
            barcode.Click += async (_, _) => {
                try { await new BarcodeWindow(SkiaSharp.SKImage.FromEncodedData(RecognitionInput()),true).ShowDialog(this); }
                catch (Exception ex) { report(ex.Message); }
            };
            read.Items.Add(barcode);
            menu.AddRange([read,translate,translationTarget]);
            stopLive.Click+=(_,_)=>FreezeLive();
            focusSource.Click+=(_,_)=>FocusSource();
            menu.Add(stopLive);
            if (animation != null) SetUpPlayback(menu);
            AddEffects(menu);
            menu.Add(copy);
            picture = new Image { Source = snapshot, Stretch = Stretch.Uniform };
            body = WithCrop(picture,menu);
        }
        else
        {
            body = BuildCard(menu);
            // File cards deliberately keep these two positions disabled.
            effectsMenu = new MenuItem { Header = "图像处理", IsEnabled = false };
            cropMenu = new MenuItem { Header = "缩略图模式", IsEnabled = false, InputGesture = new KeyGesture(Key.R) };
            menu.Add(effectsMenu);
        }
        if (bitmap == null)
        {
            var cardCopy = new MenuItem { Header = "复制当前图像" };
            cardCopy.Click += async (_,_) =>
            {
                try { await CopyBitmap(); report("已复制贴图。"); }
                catch (Exception error) { report(error.Message); }
            };
            menu.Add(cardCopy);
        }
        AddExports(menu, more);
        if (snapshot != null) more.Items.Add(focusSource);
        more.Items.Add(keep);
        more.Items.Add(temporary);
        solo.Click += (_, _) => SessionOwner?.TogglePinSolo(this);
        if (editInk != null) menu.AddRange([editInk,hideInk!]);
        AddAppearance(menu,more);
        temporary.Click += (_, _) => MakeTemporary();
        var discard = new MenuItem { Header = "销毁", InputGesture = new KeyGesture(Key.Escape, KeyModifiers.Shift) };
        discard.Click += (_,_) => RequestDiscard();
        menu.AddRange([close,discard]);
        var view = new Border {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(bitmap == null ? 10 : 0),
            Child = body,
            ContextMenu = new ContextMenu { ItemsSource = PinMenuEntries(menu,more) }
        };
        Content = view;
        // Keyboard and programmatic opens can skip Opening. Update the
        // group submenu before first paint on both paths, once per opening.
        bool menuPrepared = false;
        view.ContextMenu.Opening += (_, _) =>
        {
            RefreshPinMenu();
            menuPrepared = true;
        };
        view.ContextMenu.Opened += (_, _) =>
        {
            if (!menuPrepared) RefreshPinMenu();
            menuPrepared = false;
        };
        ScalingChanged += (_,_) =>
        {
            if (editingForSave) return;
            view.Margin = PinMargin;
            InvalidateVisual();
        };
        SizeChanged += (_,_) => { if (shadowEnabled && !editingForSave) InvalidateVisual(); };
        WireView(view);
        // Without a window manager (Xvfb), opening a pin need not activate
        // it. Avalonia can use the first arrow to establish keyboard focus
        // before the window's bubbling KeyDown handler gets that key.
        if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
            AddHandler(KeyDownEvent, (_,e) =>
            {
                if (bitmap == null || paths != null || editingForSave || pen != null || cropping != null ||
                    e.Source is TextBox or NumericUpDown or ComboBox ||
                    view.ContextMenu?.IsOpen == true || e.KeyModifiers != KeyModifiers.None ||
                    e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
                e.Handled = AppearanceKey(e);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) => {
            if (editingForSave)
            {
                HandleSaveEditorKey(e);
                return;
            }
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.Shift)
            {
                e.Handled = true;
                RequestDiscard();
            }
            else if (cropping != null)
            {
                if (e.Key == Key.Escape) CancelCrop();
                e.Handled = true;
            }
            else if (e.Key==Key.G && (e.KeyModifiers & (KeyModifiers.Control|KeyModifiers.Meta))!=0)
            {
                e.Handled=true;
                ManageGroups?.Invoke();
            }
            else if (IsLive && e.Key==Key.F) { FreezeLive(); e.Handled=true; }
            else if (paths == null && (original == null || e.Key!=Key.E) && e.Key is Key.S or Key.O or Key.E &&
                e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt))
            {
                e.Handled = true;
                ExportPin?.Invoke(this,e.Key switch {
                    Key.O => PinOutput.Original, Key.E => PinOutput.Layers, _ => PinOutput.View
                });
            }
            else if (SaveWindow.IsQuickSave(e))
            {
                e.Handled = true;
                QuickPin?.Invoke(this);
            }
            else if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                e.Handled = true;
                ExportPin?.Invoke(this, PinOutput.View);
            }
            else if (e.Key == Key.P && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                e.Handled = true;
                SessionOwner?.PrintPin(this);
            }
            else if (bitmap != null && original==null && (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Shift ||
                e.Key == Key.Q && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta))
            {
                e.Handled = true;
                (e.Key == Key.C ? recognize : translate).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            else if (InkKey(e)) e.Handled = true;
            else if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.None && SessionOwner != null)
            {
                e.Handled = true;
                SessionOwner.TogglePinSolo(this);
            }
            else if (AppearanceKey(e)) e.Handled = true;
            else if (paths == null && e.Key == Key.R && e.KeyModifiers == KeyModifiers.None)
            {
                ToggleCrop();
                e.Handled = true;
            }
            else if (animation != null && e.Key == Key.Space) { PauseAnimation(!paused); e.Handled = true; }
            else if (animation != null && e.Key == Key.F) { FreezeFrame(); e.Handled = true; }
            else if (EffectKey(e) || FileKey(e)) e.Handled = true;
            else if (e.Key == Key.Escape) { if (!locked) Close(); e.Handled = true; }
            else if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; PassThrough(); }
            else if (e.Key == Key.C && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                e.Handled = true;
                if (Translation is { Length: > 0 } text) CopyText(text); else Copy();
            }
        };
        PositionChanged += (_, _) => ScheduleSave();
        debounce.Tick += (_, _) => { debounce.Stop(); RestoreTopGlow(); SaveLayout(); };
        Closing += ConfirmClosing;
        Closing += (_, args) =>
        {
            if (args.Cancel || exiting || RememberClosed == null) return;
            try { RememberClosed(); }
            catch (Exception error)
            {
                args.Cancel = true;
                closingApproved = false;
                report("关闭未完成，贴图已保留。请检查最近关闭记录和目录写入权限后重试。" + error.Message);
            }
        };
        Closed += (_, _) => {
            HideNudgeHint();
            debounce.Stop();
            StopExitBar();
            if (editingForSave)
            {
                CancelStroke();
                picture!.Source = null;
                refreshTools = null;
                undo.Clear();
                redo.Clear();
            }
            RememberClosed = null;
            SessionOwner = null;
            if (!exiting && persisted) Forget();
            exiting = true;
            if (palette!=null) palette.IsOpen=false;
            StopLive();
            StopPlayback();
            adjusted?.Dispose();
            bitmap?.Dispose();
        };
    }

    private void ResizeTo(double scale)
    {
        var size = SnapshotSize;
        int longest = Math.Max(size.Width, size.Height);
        zoom = Math.Clamp(scale, 1.0 / longest, Math.Min(8, 32768.0/longest));
        double dpi = RenderScaling;
        Width = (Math.Max(1, Math.Round(size.Width * zoom * dpi)) + 2 * InsetPixels(dpi)) / dpi;
        Height = (Math.Max(1, Math.Round(size.Height * zoom * dpi)) + 2 * InsetPixels(dpi)) / dpi;
        ScheduleSave();
    }

    private void Center(int index, PixelRect? fallback = null)
    {
        var screen = (fallback is PixelRect r ? Screens.ScreenFromPoint(r.Position) : null)
            ?? Screens.Primary ?? Screens.All.First();
        var bounds = fallback ?? screen.Bounds;
        var area = screen.WorkingArea.Intersect(bounds);
        if (area.Width <= 0 || area.Height <= 0) area = bounds;
        double fit = Math.Min(area.Width / (double)SnapshotSize.Width, area.Height / (double)SnapshotSize.Height);
        if (OperatingSystem.IsMacOS()) fit *= screen.Scaling;
        ResizeTo(documentZoom is double scale ? Math.Min(scale,fit/screen.Scaling) : Math.Min(1, fit * .85) / screen.Scaling);
        documentZoom = null;
        double desktopScale = MacPointer.DesktopScale(screen.Scaling);
        int dx = Math.Max(0, (int)(area.Width - Width * desktopScale));
        int dy = Math.Max(0, (int)(area.Height - Height * desktopScale));
        Position = new PixelPoint(area.X + Math.Min(dx, dx/2 + 24*(index % 6)),
                                  area.Y + Math.Min(dy, dy/2 + 24*(index % 6)));
    }

    private bool Reachable(PixelRect area, PixelPoint point)
    {
        // Only the image, not its translucent surround, can be dragged.
        double desktopScale = MacPointer.DesktopScale(RenderScaling);
        int inset = InsetPixels(desktopScale);
        var size = new PixelSize(Math.Max(1,(int)Math.Round(Width*desktopScale)-2*inset),
            Math.Max(1,(int)Math.Round(Height*desktopScale)-2*inset));
        var visible = area.Intersect(new PixelRect(new PixelPoint(point.X+inset,point.Y+inset),size));
        return visible.Width >= Math.Min(16, size.Width) && visible.Height >= Math.Min(16, size.Height);
    }

    private bool Reachable(PixelPoint position) =>
        Screens.All.Any(s => Reachable(s.WorkingArea.Intersect(s.Bounds), position));

    internal void CheckMonitors(PixelRect[] monitors, int index)
    {
        if (exiting || !IsVisible || monitors.Length == 0 || monitors.Any(a => Reachable(a, Position))) return;
        var primary = Screens.Primary?.Bounds;
        Center(index, primary is PixelRect area && monitors.Contains(area) ? area : monitors[0]);
        ScheduleSave();
    }

    internal void CheckWorkArea(int index)
    {
        if (!exiting && IsVisible && Screens.All.Count > 0 && !Reachable(Position))
            Center(index);
    }

    internal void Display(int index)
    {
        RefreshAppearance();
        if (initialSelection is { } bounds)
            PositionSelection(bounds, Screens.ScreenFromPoint(bounds.Position)?.Scaling ?? RenderScaling);
        else Center(index);
        if (persisted) LoadInk();
        if (persisted || reopenLayout != null)
        {
            try
            {
                var layout = reopenLayout;
                reopenLayout = null;
                if (layout == null)
                {
                    var path = FileName(".json");
                    if (new FileInfo(path).Length > 4096) throw new JsonException();
                    layout = JsonSerializer.Deserialize<Layout>(File.ReadAllText(path)) ?? throw new JsonException();
                }
                if (layout.Groups is { Length: <=12 } names && names.All(GroupName))
                    Groups=names.Distinct().ToArray();
                GroupHidden=layout.GroupHidden;
                RestoreAppearance(layout);
                if (paths != null) SelectFile(layout.Selected);
                RestorePlayback(layout.PausedFrame);
                if (layout.Effects is { Rotation: >= 0 and <= 3, Brightness: >= -10 and <= 10 })
                {
                    var saved = layout.Effects;
                    if (saved!=default && original!=null && !EnsureCardPixels()) saved=default;
                    if (bitmap != null && saved.Crop is { } crop && !crop.Fits(saved.Oriented(bitmap.PixelSize)))
                        saved = saved with { Crop = null };
                    SetEffects(saved);
                    if (adjusted != null) Center(index);
                }
                var point = new PixelPoint(layout.X, layout.Y);
                if (double.IsFinite(layout.Scale) && layout.Scale > 0)
                {
                    // A larger default preview can reach the remaining screen
                    // even when the actual saved image is entirely off it.
                    ResizeTo(layout.Scale);
                    if (Reachable(point)) Position = point;
                    else if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } primary)
                    {
                        // Pin.cs restores the image to the primary work area's
                        // origin. Our shadow is inside the native window.
                        var area = primary.WorkingArea;
                        var inset = InsetPixels(MacPointer.DesktopScale(primary.Scaling));
                        point = new PixelPoint(area.X-inset,area.Y-inset);
                        Position = point;
                    }
                    if (OperatingSystem.IsMacOS() && shadowEnabled &&
                        Screens.Primary is { } main && point.Y+InsetPixels(1)==main.WorkingArea.Y)
                    {
                        clippedTop=InsetPixels(1);
                        Position=new PixelPoint(point.X,point.Y+clippedTop);
                        RefreshAppearance();
                    }
                }
            }
            catch (JsonException)
            {
                report("贴图位置记录损坏，已在主屏恢复图片。");
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            UpdateMacPinSpaces();
            Opened += (_,_) => UpdateMacPinSpaces();
        }
        if (!GroupHidden)
        {
            bool passive = OperatingSystem.IsMacOS() && ShowActivated && ForegroundFullscreen.KeepFocus();
            if (passive) ShowActivated = false;
            try { Show(); }
            finally { if (passive) ShowActivated = true; }
        }
        if (initialSelection is { } selectedBounds)
        {
            PositionSelection(selectedBounds, RenderScaling);
            if (IsVisible && PinInput.IsGnomeWayland(this)) _ = PlaceGnomeSelection(selectedBounds);
            initialSelection = null;
        }
    }

    internal void Recover(int index)
    {
        bool wasPassing = !IsHitTestVisible;
        bool wayland = PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland";
        // KWin recalculates focus in place with the pin-above rule. A new
        // mapping instead asks the compositor to pick a new position.
        bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "")
            .Split(':').Contains("KDE", StringComparer.OrdinalIgnoreCase);
        bool remap = wasPassing && wayland && !kde;
        if (!IsHitTestVisible) PinInput.SetPassThrough(this, false);
        StopExitBar();
        if (remap) Hide();
        IsHitTestVisible = true;
        throughPreference = false;
        RefreshAppearance();
        WindowState = WindowState.Normal;
        if (!wayland || !wasPassing) Center(index);
        Show();
        ResumeSoloTools();
        GroupHidden=false;
        SaveLayout();
        Activate();
        Focus();
    }

    internal void PassThrough()
    {
        if (Editing) EditInk(false);
        try { PinInput.SetPassThrough(this, true); }
        catch (Exception ex) { report(ex.Message); return; }
        IsHitTestVisible = false;
        Opacity = Math.Min(.5, normalOpacity);
        // Mutter can retain pointer focus on the old mapped surface even
        // after the empty input region has been committed. Remapping forces
        // it to pick the window underneath on the next click.
        if (PinInput.IsGnomeWayland(this))
        {
            Hide();
            Show();
            try { PinInput.SetPassThrough(this, true); }
            catch (Exception error)
            {
                IsHitTestVisible = true;
                Opacity = normalOpacity;
                report(error.Message);
                return;
            }
        }
        throughPreference = true;
        SaveLayout();
        StartExitBar();
        report(DesktopCapture.UsesPortal ? "已开启鼠标穿透。可从贴图边缘按钮、托盘菜单或工作台的贴图组（Ctrl+G）退出。" :
            "已开启鼠标穿透。使用贴图边缘按钮或托盘菜单退出。");
    }

    internal SaveWindow.ArchiveTicket? Archive { get; set; }

    internal async Task CopyBitmap()
    {
        var png = ExportSnapshot(PinOutput.View).Png;
        await photo.Copy(this, png);
        Archive?.SavePng(ArchiveTrigger.Copy, png);
    }

    static partial void ObserveBitmapRoute(bool bridge);

    internal static async Task PublishBitmap(Window sender, byte[] bytes)
    {
        var clipboard = sender.Clipboard ?? throw new IOException("无法连接剪贴板。");
        bool wayland = sender.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland";
        bool bridge = wayland && (PinInput.IsGnomeWayland(sender) || await GnomeClipboard.UsesUnlabelledMutter());
        ObserveBitmapRoute(bridge);
        if (bridge)
        {
            await GnomeClipboard.Publish("image/png", bytes);
            return;
        }
        if (wayland)
        {
            // A clipboard manager may read the image before the paste target
            // connects. Serve immutable encoded bytes for every request.
            var item = new DataTransferItem();
            item.Set(DataFormat.Bitmap, () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                return new Bitmap(input);
            });
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
            return;
        }
        using var stream = new MemoryStream(bytes);
        await clipboard.SetBitmapAsync(new Bitmap(stream));
    }

    private async void Copy()
    {
        if (original != null)
        {
            // 1.0.1 trims a recognized color before copying, but retains all
            // whitespace and line endings on an ordinary text card.
            CopyText(PinColor.TryParse(original,out _) ? original.Trim() : original);
            return;
        }
        try { await CopyBitmap(); report("已复制贴图。"); }
        catch (Exception error) { report(error.Message); }
    }

    // PinInput in 1.0.1 reads the oriented, marked crop at source resolution.
    // Black-and-white, inversion and brightness are applied only when drawing the view.
    private byte[] RecognitionInput()
    {
        var input = effects with { Gray=false, Inverse=false, Brightness=0 };
        if (input==effects) return Png();
        using var oriented = input.Render(bitmap!,inkHidden ? null : marks);
        return EncodePinPng(oriented ?? bitmap!);
    }

    internal byte[] Png(bool source = false) => EncodePinPng(source ? bitmap! : adjusted ?? bitmap!);

    private static byte[] EncodePinPng(Bitmap pixels)
    {
        using var stream = new MemoryStream();
        pixels.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private void ScheduleSave()
    {
        if (!persisted || !IsVisible || exiting) return;
        debounce.Stop();
        debounce.Start();
    }

    private void Write(string extension, byte[] data)
    {
        CheckPinFolder(CurrentStore);
        Directory.CreateDirectory(CurrentStore);
        var temp = FileName("." + Guid.NewGuid().ToString("N") + ".tmp");
        try { File.WriteAllBytes(temp, data); File.Move(temp, FileName(extension), true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void SaveLayout()
    {
        if (!persisted) return;
        try { Write(".json", JsonSerializer.SerializeToUtf8Bytes(CurrentLayout(Position))); }
        catch (Exception ex) { report("保存贴图位置失败。" + ex.Message); }
    }

    internal void TogglePersistence()
    {
        if (editingForSave) return;
        if (persisted && !automatic) { MakeTemporary(); return; }
        waitingForLive = false;
        StopLive(false);
        Persist(false);
    }

    private void Persist(bool asAutomatic)
    {
        if (editingForSave) return;
        var previous = (automatic, persisted);
        automatic = asAutomatic;
        try
        {
            if (animation != null) Write(".gif", animation.Bytes);
            else if (original != null) Write(".text", StrictUtf8.GetBytes(original));
            else if (paths == null) Write(".png", Png(source:true));
            else
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(paths);
                if (bytes.Length > MaxCardBytes) throw new IOException("文件列表太大。");
                Write(".files", bytes);
            }
            if (marks.Length>0) Write(".ink",JsonSerializer.SerializeToUtf8Bytes(new InkData(marks,inkHidden)));
            // Publish the layout last. Incomplete records are ignored at startup.
            Write(".json", JsonSerializer.SerializeToUtf8Bytes(CurrentLayout(Position)));
        }
        catch (Exception ex)
        {
            Forget();
            (automatic, persisted) = previous;
            UpdateMenu();
            report("保存贴图失败。" + ex.Message);
            return;
        }
        persisted = true;
        ephemeral = false;
        UpdateMenu();
        if (!automatic)
        {
            report("已单独保留这张贴图，关闭时移入最近关闭记录。");
            if (previous.automatic)
                try { RemoveRecord(AutoStore, id); }
                catch (Exception error) { report("已保留贴图，旧的自动副本未能移除。" + error.Message); }
        }
    }

    private bool Forget()
    {
        debounce.Stop();
        try
        {
            RemoveRecord(CurrentStore, id);
            persisted = automatic = false;
            UpdateMenu();
            return true;
        }
        catch (Exception ex) { report("清除贴图记录失败。" + ex.Message); return false; }
    }

    internal void ExitSession(bool save = true)
    {
        exiting = true;
        if (save) SaveLayout();
        Close();
    }

    internal static Bitmap ReadSnapshot(string path)
    {
        using var source = DesktopCapture.ReadImage(path);
        using var png = source.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }

    internal PixelSize SnapshotSize => adjusted?.PixelSize ?? bitmap?.PixelSize ?? (original != null ? textSize : FileCardSize);

    internal static void Restore(Action<PinWindow> add, Action<string> report, Func<string[],Task> expand, bool auto = false)
    {
        string folder = auto ? AutoStore : Store;
        if (!Directory.Exists(folder)) return;
        CheckPinFolder(folder);
        foreach (var path in Directory.GetFiles(folder, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var key)) continue;
            if (auto && File.Exists(Path.Combine(Store, key.ToString("N") + ".json"))) continue;
            try
            {
                foreach (var suffix in Parts)
                {
                    var part = new FileInfo(Path.ChangeExtension(path, suffix));
                    if (part.LinkTarget != null || (part.Exists && part.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                        throw new IOException("贴图记录不能是链接。");
                }
                var png = Path.ChangeExtension(path, ".png");
                var card = Path.ChangeExtension(path, ".files");
                var text = Path.ChangeExtension(path, ".text");
                if (File.Exists(text)) add(new PinWindow(ReadTextPin(text), report, key) { automatic = auto });
                else if (File.Exists(card)) add(new PinWindow(LoadPaths(card), report, expand, key) { automatic = auto });
                else
                {
                    var (pixels,frames) = OpenPicture(File.Exists(png) ? png : Path.ChangeExtension(path, ".gif"));
                    add(new PinWindow(pixels,report,key,frames) { automatic = auto });
                }
            }
            catch (Exception ex) { report("跳过无法恢复的贴图。" + ex.Message); }
        }
    }
}

public partial class SaveWindow
{
    private readonly List<PinWindow> pins = new();
    private DispatcherTimer? pinMonitorCheck;
    private PixelRect[] lastMonitors = [];

    private void PinScreensChanged(object? sender, EventArgs args)
    {
        lastMonitors = [];
        for (int i = 0; i < pins.Count; i++) pins[i].CheckWorkArea(i);
    }

    private void CheckPinMonitors(object? sender, EventArgs args)
    {
        // RandR logical monitor removal can leave the framebuffer unchanged
        // without a screen event. One timer serves all pins on X11 only.
        if (closed || pins.Count == 0 || Screens.All.Count == 0) return;
        PixelRect[] monitors;
        try { monitors = DesktopCapture.Displays(Screens, queryPointer: false).Areas; }
        catch (IOException) { return; }
        if (monitors.SequenceEqual(lastMonitors)) return;
        lastMonitors = monitors;
        for (int i = 0; i < pins.Count; i++) pins[i].CheckMonitors(monitors,i);
    }

    private void AddPin(PinWindow pin)
    {
        try { pin.ApplyPreferences(pinSession); pin.Display(pins.Count); }
        catch { pin.ExitSession(false); throw; }
        EndPinSolo();
        pins.Add(pin);
        WatchPinList(pin);
        WatchPinPassThrough(pin);
        pin.QuickPin = QuickPinImage;
        pin.ExportPin = ExportFromPin;
        pin.SessionOwner = this;
        pin.RememberClosed = () => RememberClosedPins([pin]);
        pin.ConfigureSession(pinSession.RestoreSession);
        pin.ManageGroups=ShowGroups;
        refreshGroups?.Invoke();
        if (pins.Count == 1) Screens.Changed += PinScreensChanged;
        RecoverPins.IsVisible = true;
        if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
        {
            lastMonitors = [];
            if (pinMonitorCheck == null)
            {
                pinMonitorCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                pinMonitorCheck.Tick += CheckPinMonitors;
            }
            pinMonitorCheck.Start();
        }
        pin.Closed += (_, _) => {
            pins.Remove(pin);
            soloHidden.Remove(pin);
            if (soloPin == pin) EndPinSolo(!closed && !batchingCloses);
            pin.ManageGroups=null;
            pin.ExportPin = null;
            pin.QuickPin = null;
            if (!closed) refreshGroups?.Invoke();
            RecoverPins.IsVisible = pins.Count != 0;
            if (pins.Count == 0)
            {
                Screens.Changed -= PinScreensChanged;
                pinMonitorCheck?.Stop();
            }
        };
    }

    private bool pastingPins;

    private async void PastePins(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (pastingPins || closed) return;
        pastingPins = true;
        try { await PasteFromClipboard(); }
        catch (IOException error) { if (!closed) Report(error.Message); }
        catch (Exception) { if (!closed) Report("无法读取剪贴板，请稍后重试。"); }
        finally { pastingPins = false; }
    }

    private async Task PasteFromClipboard(string? testDirectory = null)
    {
        var clipboard = Clipboard ?? throw new IOException("无法连接剪贴板。");
        // Read all advertised formats from one transfer. A new copy in another
        // application must not mix its text with the previous item's file list.
        using var transfer = await clipboard.TryGetDataAsync();
        if (transfer == null)
        {
            if (!closed) Report("请先复制图片、文字或文件。");
            return;
        }
        await PasteFromTransfer(transfer,testDirectory);
    }

    private async Task PasteFromTransfer(IAsyncDataTransfer transfer,string? testDirectory = null)
    {
        var items = (await transfer.TryGetFilesAsync())?.ToArray();
        string[]? paths = null;
        if (items is { Length: > 0 })
        {
            try
            {
                paths = items.Select(i => i.TryGetLocalPath()).OfType<string>()
                    .Where(Path.IsPathFullyQualified).ToArray();
                // NSURL directory paths may retain a trailing slash. A file
                // card needs the directory's own name, not an empty leaf.
                if (OperatingSystem.IsMacOS())
                    for (int i=0; i<paths.Length; i++)
                        paths[i] = Path.TrimEndingDirectorySeparator(paths[i]);
            }
            finally { foreach (var item in items) item.Dispose(); }
        }
        await PastePinContent(paths,async ()=>await transfer.TryGetBitmapAsync(),
            async ()=>await transfer.TryGetTextAsync(),testDirectory);
    }

    // Read lower-priority clipboard formats lazily. File managers often
    // advertise the same item as a file, a thumbnail and a text path.
    private async Task PastePinContent(string[]? paths,Func<Task<Bitmap?>> readImage,
        Func<Task<string?>> readText,string? testDirectory=null)
    {
        if (paths != null)
        {
            if (closed) return;
            if (testDirectory != null && paths.Any(p => Path.GetDirectoryName(p) != testDirectory))
                throw new IOException("Unexpected clipboard file location");
            if (paths.Length == 0) { Report("没有可用的本地文件路径。"); return; }
            if (paths.Length == 1 && await TryPinImage(paths[0])) return;
            if (closed) return;
            AddPin(new PinWindow(paths, Report, ExpandImages));
            Report("右键文件可打开、复制或查看所在位置。");
            return;
        }
        if (testDirectory != null) throw new IOException("Clipboard did not contain files");
        var image = await readImage();
        if (image == null)
        {
            if (closed) return;
            var text = await readText();
            if (closed) return;
            if (string.IsNullOrEmpty(text)) { Report("请先复制图片、文字或文件。"); return; }
            AddPin(new PinWindow(text, Report));
            Report($"已贴出剪贴板内容。按 {DesktopKeys.Label}+C 可复制原文，右键可复制图像。");
            return;
        }
        try
        {
            if (closed) return;
            DesktopCapture.CheckImageSize(image.PixelSize.Width, image.PixelSize.Height);
            var pin = new PinWindow(image, Report);
            image = null; // The pin now owns the bitmap.
            AddPin(pin);
        }
        finally { image?.Dispose(); }
        Report("已贴出剪贴板图片。");
    }

    private async Task<bool> TryPinImage(string path, Action<PinWindow>? opened = null, Action<string>? failed = null,
        PinWindow? batchFirst = null, int batchIndex = 0)
    {
        if (!DesktopActivation.IsImage(path)) return false;
        PinWindow? pin;
        try { pin = await PinWindow.LoadPicture(path, Report, () => closed); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            failed?.Invoke(error.Message);
            return false;
        }
        if (pin == null) return false;
        if (batchFirst != null) pin.JoinWaylandBatch(batchFirst,batchIndex);
        AddPin(pin);
        opened?.Invoke(pin);
        Report("已贴出图片。");
        return true;
    }

    private async Task<(int Added,string? Failure)> ExpandImages(string[] paths)
    {
        int added = 0;
        string? firstFailure = null;
        PixelPoint? anchor = null;
        PinWindow? batchFirst = null;
        void Place(PinWindow pin)
        {
            if (DesktopCapture.UsesPortal) { batchFirst ??= pin; return; }
            if (anchor == null) { anchor = pin.Position; return; }
            var screen = Screens.ScreenFromPoint(anchor.Value) ?? Screens.Primary;
            if (screen == null) return;
            var area = screen.WorkingArea;
            int dx = (added % 8) * 28;
            double desktopScale = MacPointer.DesktopScale(screen.Scaling);
            int maxX = Math.Max(area.X,area.Right-(int)Math.Ceiling(pin.Width*desktopScale));
            int maxY = Math.Max(area.Y,area.Bottom-(int)Math.Ceiling(pin.Height*desktopScale));
            pin.Position = new PixelPoint(Math.Clamp(anchor.Value.X+dx,area.X,maxX),Math.Clamp(anchor.Value.Y+dx,area.Y,maxY));
        }
        foreach (var path in paths)
        {
            if (closed) return (added,firstFailure);
            string? reason = null;
            if (await TryPinImage(path,Place,text => reason = text,batchFirst,added)) added++;
            else firstFailure ??= Path.GetFileName(path) + (reason == null ? "" : " " + reason);
        }
        if (!closed) Report($"已置顶 {added} 张图片。" +
            (firstFailure == null ? "" : $"有 {paths.Length-added} 个文件无法读取。{firstFailure}"));
        return (added,firstFailure);
    }

    private const string PendingPinNotice = "预览正在生成，请稍后贴图。";

    private void PinCurrent(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (workbench && source != null && suspended == null && rawCrop == null && rotation == 0 && !flipX && !flipY)
        {
            try
            {
                var image = CopyInkBase(uncropped ?? source);
                PinWindow current;
                try { current = new PinWindow(image,Report) { Archive = currentArchive }; }
                catch { image.Dispose(); throw; }
                try
                {
                    if (CurrentReviewAnchor() is { Backend: not ("portal" or "window") } anchor)
                        current.PrepareSelection(SelectionBounds(anchor.Display,anchor.Frame,anchor.Selection),editorMarks);
                    else current.PrepareLayers(editorMarks);
                }
                catch { current.ExitSession(false); throw; }
                AddPin(current);
                currentArchive?.Save(ArchiveTrigger.Pin,source);
                Report("已贴出图片。空格继续标注，H 显隐标注。");
            }
            catch (Exception error) { Report(error.Message); }
            return;
        }
        if (preview == null || !Save.IsEnabled)
        {
            Report(loadingImage || rendering != null ? PendingPinNotice : "请先打开图片或截图。");
            return;
        }
        try
        {
            var copy = new WriteableBitmap(preview.PixelSize, preview.Dpi,
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            try
            {
                using var buffer = copy.Lock();
                preview.CopyPixels(buffer);
            }
            catch { copy.Dispose(); throw; }
            var pin = new PinWindow(copy, Report) { Archive = currentArchive };
            AddPin(pin);
            if (currentArchive?.Wants(ArchiveTrigger.Pin) == true)
                currentArchive.SavePng(ArchiveTrigger.Pin, pin.Png());
            Report("拖动移动 · 滚轮缩放 · 右键查看贴图操作");
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    private void RestoreInteraction(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        EndPinSolo(false);
        try { for (int i = 0; i < pins.Count; i++) pins[i].Recover(i); }
        catch (Exception ex) { Report(ex.Message); return; }
        Report("已找回贴图并恢复鼠标操作。");
    }

    internal void RestorePins()
    {
        foreach (bool auto in pinSession.RestoreSession ? new[] { false, true } : new[] { false })
        {
            try { PinWindow.Restore(AddPin, Report, ExpandImages, auto); }
            catch (Exception error) { Report("无法读取贴图会话。" + error.Message); }
        }
    }
}
