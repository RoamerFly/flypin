using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private const int MaxTitle = 96;
    private string? customTitle;
    private double normalOpacity = 1, defaultOpacity = 1;
    private bool locked, shadowEnabled = true, throughPreference, doubleClickCloses = true;
    internal string DisplayTitle => customTitle ?? GroupTitle;
    // 1.0.1 numbers each newly tracked pin once, including cards. Its title
    // keeps the original client size even when the view is later resized.
    private string? initialTitle;
    internal string TrayTitle => customTitle ?? initialTitle ?? DisplayTitle;
    internal void AssignTrayTitle(int number)
    {
        var size = SnapshotSize;
        int Pixels(int value) => Math.Max(1,(int)Math.Round(value * zoom * RenderScaling));
        initialTitle = paths != null ? "文件贴图" : Translation != null ? "译文贴图" :
            original != null ? PinColor.TryParse(original, out _) ? "颜色贴图 · " + original.Trim() : "文字贴图" :
            $"贴图 {number} · {Pixels(size.Width)} × {Pixels(size.Height)}";
    }
    private readonly MenuItem topItem = new() { Header = "窗口置顶", InputGesture = new KeyGesture(Key.T),
        ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
    // A Wayland toplevel cannot offset itself to compensate for changing the
    // frame. Leave its transparent margin in place while the glow is off.
    // At 125% and 175%, ten logical points end halfway through a device
    // pixel. Leave two transparent points outside the original glow so both
    // image edges land on the native grid, without stretching the bitmap.
    private int OuterInset => rasterScale is 1.25 or 1.75 ? 12 : 10;
    private double ShadowPadding => shadowEnabled || DesktopCapture.UsesPortal ? Math.Max(OuterInset,9/RenderScaling) : 0;
    // AppKit keeps the entire window below the menu bar. At the
    // restored work origin only, clip the upper glow inside the frame.
    private int clippedTop;
    private Thickness PinMargin => new(ShadowPadding,ShadowPadding-clippedTop,
        ShadowPadding,ShadowPadding+clippedTop);

    private void RestoreTopGlow()
    {
        if (clippedTop==0 || resizing!=null || !IsVisible || editingForSave) return;
        var next = new PixelPoint(Position.X,Position.Y-clippedTop);
        if (Screens.ScreenFromWindow(this) is not { } screen || next.Y<screen.WorkingArea.Y) return;
        clippedTop=0;
        Position=next;
        RefreshAppearance();
        InvalidateVisual();
    }

    private static int GlowPixels(double scale) => Math.Max(9,(int)Math.Round(10*scale));
    private int InsetPixels(double scale) => shadowEnabled || DesktopCapture.UsesPortal ? Math.Max(9,(int)Math.Round(OuterInset*scale)) : 0;

    // PinGlow.cs (1.0.1) draws four strips outside the image. Top and bottom
    // include the corners. The first corner pixel is one column past the edge,
    // not the darkest point of a stack of square shadows.
    private static readonly IBrush[] glowPalette = Enumerable.Range(0,221)
        .Select(a => (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb((byte)a,0,117,81)))
        .ToArray();

    private static IBrush GlowTint(int distanceSquared,int pad)
    {
        double d2 = distanceSquared * 100d / (pad * pad);
        return glowPalette[(int)Math.Round(130*Math.Exp(-d2/16)+90*Math.Exp(-d2/.8))];
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!shadowEnabled || editingForSave) return;
        double scale = RenderScaling;
        int pad = InsetPixels(scale);
        int glow = GlowPixels(scale);
        int width = (int)Math.Round(Bounds.Width * scale), height = (int)Math.Round(Bounds.Height * scale);
        if (width <= 2*pad || height <= 2*pad) return;
        void Fill(IBrush tint,int x,int y,int w,int h) =>
            context.FillRectangle(tint,new Rect(x/scale,y/scale-clippedTop,w/scale,h/scale));
        for (int i=0; i<pad; i++)
        {
            int top=pad-i-1, bottom=height-pad+i;
            var tint=GlowTint(i*i,glow);
            if (tint==glowPalette[0]) break;
            Fill(tint,pad,top,width-2*pad,1);
            Fill(tint,pad,bottom,width-2*pad,1);
            Fill(tint,pad-i-1,pad,1,height-2*pad);
            Fill(tint,width-pad+i,pad,1,height-2*pad);
            for (int j=1; j<=pad; j++)
            {
                var corner=GlowTint(i*i+j*j,glow);
                if (corner==glowPalette[0]) break;
                Fill(corner,pad-j,top,1,1);
                Fill(corner,pad-j,bottom,1,1);
                Fill(corner,width-pad+j-1,top,1,1);
                Fill(corner,width-pad+j-1,bottom,1,1);
            }
        }
    }
    private readonly MenuItem pass = new() { Header = "鼠标穿透", InputGesture = new KeyGesture(Key.P) };
    private readonly MenuItem close = new() { Header = "关闭", InputGesture = new KeyGesture(Key.Escape) };
    private readonly MenuItem lockItem = new() { Header = "锁定", InputGesture = new KeyGesture(Key.L) };
    private readonly MenuItem opacityItem = new() { Header = "不透明度 100%" };
    private readonly MenuItem toggleView = new() { Header = "切换原始视图    中键" };
    private readonly MenuItem shadowItem = new() { Header = "开启阴影", InputGesture = new KeyGesture(Key.Y) };

    private static double NormalOpacity(double value) => double.IsFinite(value) ? Math.Clamp(value, .1, 1) : 1;

    private static string? CleanTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string title = new string(value.Where(c => !char.IsControl(c)).Take(MaxTitle).ToArray()).Trim();
        if (title.Length > 0 && char.IsHighSurrogate(title[^1])) title = title[..^1];
        return title.Length == 0 ? null : title;
    }

    private Layout CurrentLayout(PixelPoint point) => new(point.X, point.Y-clippedTop, zoom, selected,
        animation != null && paused ? frame : null, effects, Groups, GroupHidden, customTitle,
        normalOpacity, locked, shadowEnabled, throughPreference, Topmost);

    internal void ApplyPreferences(PinSessionSettings settings)
    {
        doubleClickCloses = settings.DoubleClickCloses;
        if (defaultOpacity != settings.PinOpacity / 100d)
        {
            defaultOpacity = settings.PinOpacity / 100d;
            ChangeOpacity(defaultOpacity);
        }
    }

    private void RestoreAppearance(Layout layout)
    {
        customTitle = CleanTitle(layout.Title);
        normalOpacity = NormalOpacity(layout.Opacity);
        locked = layout.Locked;
        shadowEnabled = layout.Shadow;
        Topmost = layout.TopMost;
        // Never silently make a restored pin unclickable. Keep a one-click
        // resume entry until the user enables pass-through or chooses Recover.
        throughPreference = layout.Through;
        RefreshAppearance();
        ResizeTo(zoom);
    }

    private void RefreshAppearance()
    {
        // GNOME/KWin identify an individual pin using its original opaque title.
        if (DesktopCapture.UsesPortal)
            UpdateWaylandPinTitle();
        else
            Title = customTitle != null ? "FlyPin 贴图 · " + customTitle : paths != null ? "文件贴图" :
                Translation is { Length: > 0 } ? "译文贴图" : original == null ? "FlyPin 贴图" :
                PinColor.TryParse(original, out _) ? "颜色贴图 · " + original.Trim() : "文字贴图";
        lockItem.IsChecked = locked;
        toggleView.IsEnabled = !locked && paths == null;
        topItem.IsChecked = Topmost;
        close.IsEnabled = !locked;
        pass.Header = throughPreference && IsHitTestVisible ? "恢复上次鼠标穿透" : "鼠标穿透";
        shadowItem.Header = "窗口阴影";
        shadowItem.IsChecked = shadowEnabled;
        opacityItem.Header = $"不透明度 {normalOpacity:P0}";
        Opacity = IsHitTestVisible ? normalOpacity : Math.Min(.5, normalOpacity);
        if (Content is Border border)
        {
            border.Margin = PinMargin;
            InvalidateVisual();
        }
    }

    private void AddAppearance(List<MenuItem> menu, MenuItem more)
    {
        var rename = new MenuItem { Header = "设置标题", InputGesture = new KeyGesture(Key.F2) };
        rename.Click += (_, _) => RenamePin();
        lockItem.ToggleType = shadowItem.ToggleType = MenuItemToggleType.CheckBox;
        topItem.Click += (_, _) => ToggleTop();
        lockItem.Click += (_, _) => ToggleLock();
        shadowItem.Click += (_, _) => ToggleShadow();
        foreach (int n in new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10 })
        {
            var choice = new MenuItem { Header = $"{n}%" };
            choice.Click += (_, _) => { originalView = null; ChangeOpacity(n / 100d); };
            opacityItem.Items.Add(choice);
        }
        more.Items.Add(opacityItem);
        menu.AddRange([shadowItem, topItem, solo, groupsItem]);
        if (cropMenu != null) menu.Add(cropMenu);
        menu.AddRange([rename,lockItem]);
    }

    // Return false when the image view should track the captured pointer itself.
    private bool TryWindowMove(PointerPressedEventArgs e)
    {
        if (locked || e.Handled) return true;
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            // The image host handles Shift + double-click for thumbnails.
            // On a card or live frame the same chord must never close the pin.
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && doubleClickCloses) Close();
            return true;
        }
#if CLASSIC_NATIVE
        if (TestMoveRequest != null) { TestMoveRequest(e); return true; }
#endif
        // Keep the pointer grab inside the image on X11 too. A window
        // manager move started by a short click can consume the next key.
        if ((OperatingSystem.IsWindows() || (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)) &&
            e.Pointer.Type == PointerType.Mouse &&
            bitmap != null && original == null && paths == null && animation == null &&
            !IsLive && !editingForSave && WindowState == WindowState.Normal) return false;
        requestedPosition = null;
        base.BeginMoveDrag(e);
        RestoreTopGlow();
        return true;
    }

    private bool AppearanceKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Key == Key.Y) { ToggleShadow(); return true; }
        switch (e.Key)
        {
            case Key.F2: RenamePin(); return true;
            case Key.L: ToggleLock(); return true;
            case Key.T: ToggleTop(); return true;
            case Key.Left or Key.Right or Key.Up or Key.Down when paths == null:
                if (!locked) MoveOnePixel(e.Key);
                return true;
            default: return false;
        }
    }

    // X11 confirms a move in a later ConfigureNotify. A second key can
    // arrive first, so accumulate relative to the last requested point.
    private PixelPoint? requestedPosition;
    private long lastPositionRequest;
    private bool positionQueued;

    // A grip, wheel or glow toggle can follow a key before ConfigureNotify.
    // Use the requested origin, then make the gesture's target the new base.
    private PixelPoint InputOrigin() =>
        requestedPosition is { } pending && (positionQueued || Environment.TickCount64-lastPositionRequest<400)
            ? pending : Position;

    private void PositionAfterGesture(PixelPoint target)
    {
        if (requestedPosition != null)
        {
            requestedPosition = target;
            lastPositionRequest = Environment.TickCount64;
            positionQueued = false;
        }
        Position = target;
    }

    // Wayland has no global client-side Position. Send relative steps in
    // order, only for our focused native pin. Never replay after a timeout.
    private readonly Queue<Key> pinSteps = new();
    private bool sendingSteps;

    private bool cancelPlacement;

    private MessageBuffer PinMoveMessage(DBusConnection connection,string method,int x,int y,int? quarters=null)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader("org.gnome.Shell","/org/flypin/Pin","org.flypin.Pin",method,quarters.HasValue ? "siii" : "sii");
        writer.WriteString(id.ToString("N")[..12]);
        writer.WriteInt32(x);
        writer.WriteInt32(y);
        if (quarters.HasValue) writer.WriteInt32(quarters.Value);
        return writer.CreateMessage();
    }

    // Mutter maps and focuses an xdg_toplevel after Show returns. Wait for
    // that surface, but never move it back after a pointer or key gesture.
    // Accept a seam only if every image pixel belongs to exactly one
    // output. An enclosing desktop rectangle can contain unlit gaps.
    private static bool CanPlaceSelection(IEnumerable<PixelRect> outputs,PixelRect bounds)
    {
        var parts=new List<PixelRect>();
        long covered=0;
        foreach (var screen in outputs)
        {
            var part=screen.Intersect(bounds);
            if (part.Width<=0 || part.Height<=0) continue;
            if (parts.Any(r=>r.Intersects(part))) return false;
            parts.Add(part);
            covered+=(long)part.Width*part.Height;
        }
        return covered>0 && covered==(long)bounds.Width*bounds.Height;
    }

    private async Task PlaceGnomeSelection(PixelRect bounds)
    {
        if (DBusAddress.Session is not { } address) return;
        bool CanPosition()
        {
            var current=PortalPinOrigin.Layout(Screens);
            if ((SelectionOrigin==null || SelectionOrigin.Matches(current,rasterScale)) &&
                CanPlaceSelection(current,bounds)) return true;
            report("无法确定选区在桌面上的位置，已由系统放置贴图。可拖动调整。");
            return false;
        }
        if (!CanPosition()) return;
        int margin=InsetPixels(1);
        try
        {
            using var bus=new DBusConnection(address);
            using var timeout=new CancellationTokenSource(850);
            await bus.ConnectAsync().AsTask().WaitAsync(timeout.Token);
            while (!cancelPlacement && IsVisible && !locked)
            {
                await Task.Delay(35,timeout.Token);
                if (cancelPlacement || !IsVisible || locked) break;
                if (!IsActive) continue;
                if (!CanPosition()) break;
                var request=rasterScale is 1 or 2
                    ? PinMoveMessage(bus,rasterScale==2 ? "PlaceDouble" : "Place",bounds.X-margin,bounds.Y-margin)
                    : PinMoveMessage(bus,"PlaceFraction",bounds.X-margin,bounds.Y-margin,(int)(4*rasterScale));
                if (await bus.CallMethodAsync(request,static (reply,_)=>reply.GetBodyReader().ReadBool())
                    .WaitAsync(timeout.Token)) break;
            }
        }
        catch (Exception) { /* Keep the compositor's default placement. */ }
    }

    private int wheelShiftX, wheelShiftY;
    private bool sendingWheel;

    // Coalesce high-frequency wheel input while an earlier relative move
    // is in flight. Never replay that move if its reply times out.
    private async Task AnchorGnomeWheel(int dx,int dy)
    {
        wheelShiftX += dx;
        wheelShiftY += dy;
        if (sendingWheel) return;
        sendingWheel = true;
        try
        {
            while ((wheelShiftX != 0 || wheelShiftY != 0) && IsActive && IsVisible && !locked && resizing == null)
            {
                (dx,dy) = (wheelShiftX,wheelShiftY);
                wheelShiftX = wheelShiftY = 0;
                await AnchorGnomeResize(dx,dy);
            }
        }
        finally
        {
            wheelShiftX = wheelShiftY = 0;
            sendingWheel = false;
        }
    }

    private async Task AnchorGnomeResize(int dx,int dy)
    {
        if (DBusAddress.Session is not { } address) return;
        try
        {
            using var bus=new DBusConnection(address);
            using var timeout=new CancellationTokenSource(700);
            await bus.ConnectAsync().AsTask().WaitAsync(timeout.Token);
            if (locked || !IsActive || !IsVisible || resizing!=null) return;
            if (rasterScale is 1.25 or 1.75)
            {
                // The grip delta is logical, but the frame has a 12-point
                // inset. The compositor needs that inset for its edge check.
                try
                {
                    await bus.CallMethodAsync(PinMoveMessage(bus,"AnchorFraction",dx,dy,(int)(4*rasterScale)),
                        static (reply,_)=>reply.GetBodyReader().ReadBool()).WaitAsync(timeout.Token);
                    return;
                }
                catch (DBusErrorReplyException e) when (e.ErrorName=="org.freedesktop.DBus.Error.UnknownMethod")
                {
                    // Only an unknown method guarantees the relative move
                    // was never applied. Older extensions still offer Anchor.
                    if (locked || !IsActive || !IsVisible || resizing!=null || timeout.IsCancellationRequested) return;
                }
            }
            await bus.CallMethodAsync(PinMoveMessage(bus,"Anchor",dx,dy),static (reply,_)=>reply.GetBodyReader().ReadBool())
                .WaitAsync(timeout.Token);
        }
        catch (Exception) { /* Preserve the new size without a placement adapter. */ }
    }

    private async Task NudgeGnome(Key key)
    {
        cancelPlacement=true;
        if (DBusAddress.Session is not { } address) { ShowNudgeHint(); return; }
        if (pinSteps.Count>=64) return;
        pinSteps.Enqueue(key);
        if (sendingSteps) return;
        sendingSteps=true;
        try
        {
            using var bus=new DBusConnection(address);
            var limit=TimeSpan.FromMilliseconds(700);
            await bus.ConnectAsync().AsTask().WaitAsync(limit);
            while (IsActive && !locked && IsVisible && pinSteps.TryDequeue(out var step))
            {
                if (!await bus.CallMethodAsync(PinMoveMessage(bus,"Nudge",
                    step==Key.Left ? -1 : step==Key.Right ? 1 : 0,
                    step==Key.Up ? -1 : step==Key.Down ? 1 : 0),static (reply,_)=>reply.GetBodyReader().ReadBool())
                    .WaitAsync(limit))
                {
                    ShowNudgeHint();
                    break;
                }
                HideNudgeHint();
            }
        }
        catch (Exception) { ShowNudgeHint(); }
        finally { pinSteps.Clear(); sendingSteps=false; }
    }

    private void MoveOnePixel(Key key)
    {
        long now = Environment.TickCount64;
        if (PinInput.IsGnomeWayland(this)) { _ = NudgeGnome(key); return; }
        if (PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland")
        {
            ShowNudgeHint();
            return;
        }
        bool x11 = OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal;
        var from = InputOrigin();
        var target = new PixelPoint(from.X + (key==Key.Left ? -1 : key==Key.Right ? 1 : 0),
            from.Y + (key==Key.Up ? -1 : key==Key.Down ? 1 : 0));
        if (x11)
        {
            requestedPosition = target;
            lastPositionRequest = now;
            // Window.PositionChanged can be raised optimistically before
            // the X server has processed the move. Coalesce one input turn.
            if (!positionQueued)
            {
                positionQueued = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => {
                    if (!positionQueued) return;
                    positionQueued = false;
                    if (IsVisible && requestedPosition is { } point) Position = point;
                }, Avalonia.Threading.DispatcherPriority.Input);
            }
            return;
        }
        Position = target;
    }

    // An xdg_toplevel has no portable always-on-top toggle. The optional
    // GNOME adapter observes this same opaque id across title and surface changes.
    private string? waylandBatch;

    internal void JoinWaylandBatch(PinWindow first,int index)
    {
        if (!PinInput.IsGnomeWayland(this) || index <= 0 || index >= DesktopActivation.MaxDocuments) return;
        // Only fresh multi-open windows carry this placement hint. It is
        // never saved in the session and contains no paths or coordinates.
        waylandBatch = $" · {first.id.ToString("N")[..12]}/{index}";
        UpdateWaylandPinTitle();
    }

    private void UpdateWaylandPinTitle() =>
        Title = $"FlyPin 贴图 · {id.ToString("N")[..12]}" + waylandBatch + (Topmost ? "" : " · 不置顶");

    private void ToggleTop()
    {
        Topmost = !Topmost;
        if (DesktopCapture.UsesPortal) UpdateWaylandPinTitle();
        if (OperatingSystem.IsMacOS()) UpdateMacPinSpaces();
        topItem.IsChecked = Topmost;
        SaveLayout();
    }

    private void ToggleLock()
    {
        locked = !locked;
        if (locked) HideNudgeHint();
        RefreshAppearance();
        SaveLayout();
        report(locked ? "贴图已锁定。再次选择“锁定”或按 L 解锁。" : "已解除贴图锁定。");
    }

    private void ChangeOpacity(double value)
    {
        normalOpacity = NormalOpacity(value);
        RefreshAppearance();
        ScheduleSave();
    }

    private void ToggleShadow()
    {
        var scale = MacPointer.DesktopScale(RenderScaling);
        int old = InsetPixels(scale);
        int previousClip=clippedTop;
        clippedTop=0;
        shadowEnabled = !shadowEnabled;
        if (OperatingSystem.IsMacOS() && shadowEnabled &&
            Screens.ScreenFromWindow(this)?.WorkingArea.Y==Position.Y)
            clippedTop=InsetPixels(scale);
        RefreshAppearance();
        ResizeTo(zoom);
        if (!DesktopCapture.UsesPortal)
        {
            int delta = old - InsetPixels(scale);
            var origin = InputOrigin();
            PositionAfterGesture(new PixelPoint(origin.X + delta, origin.Y + delta - previousClip + clippedTop));
        }
        SaveLayout();
    }

    private async void RenamePin()
    {
        try
        {
            var field = new TextBox { Text = TrayTitle, MaxLength = MaxTitle };
            var dialog = SaveWindow.PinTitlePrompt(field);
            dialog.Topmost = Topmost;
            bool accepted = SessionOwner is { } editor ? await editor.ShowSettingsDialog(dialog,this) : await dialog.ShowDialog<bool>(this);
            if (!accepted || exiting || CleanTitle(field.Text) is not { } title) return;
            customTitle = title;
            RefreshAppearance();
            SaveLayout();
            SessionOwner?.PinTitleChanged();
        }
        catch (Exception error) { report("无法设置贴图标题。" + error.Message); }
    }
}

public partial class SaveWindow
{
    internal static Window PinTitlePrompt(TextBox field)
    {
        const string title = "设置标题", label = "贴图标题";
        var dialog = new Window { Title=title, Width=410, SizeToContent=SizeToContent.Height,
            CanResize=false,CanMaximize=false,CanMinimize=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        ClassicCaptureFields.Apply(dialog);
        ConfigureEditor(field);
        Avalonia.Automation.AutomationProperties.SetName(field,label);
        var cancel = ClassicButton("取消",()=>dialog.Close(false));
        var save = ClassicButton("确定",()=>dialog.Close(true),true);
        cancel.IsCancel = save.IsDefault = true;
        cancel.Width=76;
        save.Width=85;
        cancel.Height=save.Height=33;
        var body = new Grid { Margin=new Thickness(14,8),RowDefinitions=new("32,40,42") };
        Place(body,ClassicText(label));
        Place(body,field,row:1);
        Place(body,new StackPanel { Orientation=Orientation.Horizontal,Spacing=6,
            HorizontalAlignment=HorizontalAlignment.Right,Children={cancel,save} },row:2);
        dialog.Content = new StackPanel { Children={ ClassicTitleStrip(title),body } };
        dialog.Opened += (_,_) => { field.Focus(); field.SelectAll(); };
        return dialog;
    }
}
