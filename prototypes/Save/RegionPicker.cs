using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

// Keep the source fixed while the user selects. Account for letterboxing on a
// monitor whose aspect ratio differs from the desktop image supplied by a portal.
internal sealed partial class RegionPicker : Decorator
{
    private Bitmap image;
    private string switches = "";
    private RegionHistory? history;
    private SnapTargets? targets;
    private SKBitmap? snapPixels;
    private PixelRect? hover;
    private string? hoverMode;
    private (PixelPoint Point, PixelRect Box)? snapHit;
    private bool hasPointer;
    private CaptureGuideSettings guides = new();
    private bool showAltGuides;
    private bool guideWarning;
    private SelectionMouseSettings mouseSettings = new();
    private RegionToolbarSettings toolbar = RegionToolbarSettings.Defaults;
    private bool toolbarOnRelease;
    private bool passive;
    private bool passiveSnap;
    private bool Interactive => Focusable || passive;

    private void PreserveSourceFocus(bool keep)
    {
        passive = keep;
        if (!keep && passiveSnap)
        {
            passiveSnap = false;
            hover = null;
            hoverMode = null;
        }
        Focusable = !keep;
        if (!keep && layerWarning == PassiveTextHint) layerWarning = null;
        InvalidateVisual();
    }

    private string? layerKeyLabel;
    private Action? cancelSelection;

    private bool KeepSelection(KeyModifiers modifiers) =>
        (!passive || regionAction != null) && toolbarOnRelease != modifiers.HasFlag(KeyModifiers.Shift);

    private void LoseSelectionFocus()
    {
        ClearCaption();
        DeactivateGrip();
        // Some backends keep the logical pointer capture when another
        // window activates. Don't complete a stale press on returning.
        if (draftPointer?.Captured == this && (anchor != null || ink is { Active:true, DrawingPath:false }))
            draftPointer.Capture(null);
        SetGuideModifier(false);
    }
    private void SetGuideModifier(bool pressed)
    {
        if (showAltGuides == pressed) return;
        showAltGuides = pressed;
        if (guides.GuideMode == 0) InvalidateVisual();
    }

    private void TrackPointer(PointerEventArgs e)
    {
        hasPointer = true;
        var physical = e.GetPosition(this);
        if (virtualFrom != physical)
        {
            virtualFrom = null;
            cursor = physical;
        }
        SetGuideModifier((e.KeyModifiers & KeyModifiers.Alt) != 0);
        if (Interactive && (recalled == null || magnify || guides.GuideMode == 1 || guides.GuideMode == 0 && showAltGuides))
            InvalidateVisual();
    }
    private bool CanSnap => targets != null && mode is CaptureShapeMode.Rectangle or CaptureShapeMode.Ellipse or CaptureShapeMode.Blocks;

    private PixelPoint SnapPoint(Point point) => SamplePoint(ContentRect(), selectionSize, point);

    // BeginSnap is only a preflight. The Shell confirms the focused fullscreen
    // source and the F2 binding after matching this selector. A portal may still
    // return a crop, so recheck the single output at hover and commit.
    private bool FullscreenSnap => passive && passiveSnap && targets?.VisualOnly == true &&
        depth == 0 && !Browsing && !combinedDisplay && !custom && !confirmPortal &&
        physicalBounds is { } desktop && desktop.Size == selectionSize &&
        TopLevel.GetTopLevel(this) is Window host && host.Screens.All is [var screen] &&
        screen.Bounds == desktop;
    private string? SnapMode => targets is { Elements: false } && FullscreenSnap ? "整窗" : targets?.Mode;

    private PixelRect? Hit(Point point, bool commit = false)
    {
        if (!CanSnap || !ContentRect().Contains(point)) return null;
        if (!targets!.Elements && FullscreenSnap) return new PixelRect(selectionSize);
        return targets.Hit(snapPixels!,SnapPoint(point),commit);
    }

    private void Hover(Point point)
    {
        cursor = point;
        hasPointer = true;
        if (relocation != null) { PreviewRetake(); return; }
        if (CanSnap && targets is { } scene && ContentRect().Contains(point))
            _ = scene.LoadControls(SnapPoint(point),() => {
                if (scene == targets && CanSnap && hasPointer && anchor == null && recalled == null && IsVisible)
                    Hover(cursor);
            });
        else targets?.CancelControls();
        var next = Hit(point);
        // A provider refusal can change the hint without changing the box.
        if (hover == next && hoverMode==SnapMode) return;
        hover = next;
        hoverMode = SnapMode;
        InvalidateVisual();
    }
    private int regionIndex = -1;

    private async Task RecallArea(Window host, RegionHistory entries, int direction)
    {
        if (entries.Areas.Length == 0)
        {
            layerWarning = entries.Notice;
            InvalidateVisual();
            return;
        }
        if (ink is { Marks.Length: > 0 })
        {
            reviewingText = true;
            try
            {
                var dialog = new Window { Title = "切换选区", Width = 364, CanResize = false, Topmost = host.Topmost,
                    SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    ShowInTaskbar = false };
                var yes = new Button { Content = "是", MinWidth = 76, IsDefault = true };
                var no = new Button { Content = "否", MinWidth = 76, IsCancel = true };
                yes.Classes.Add("accent");
                yes.Click += (_, _) => dialog.Close(true);
                no.Click += (_, _) => dialog.Close(false);
                dialog.Content = new Avalonia.Controls.StackPanel {
                    Margin = new Thickness(18), Spacing = 18, Children = {
                        new TextBlock { Text = "切换历史选区会清除当前选区中的标注。继续？", TextWrapping = TextWrapping.Wrap },
                        new Avalonia.Controls.StackPanel {
                            Spacing = 8, Orientation = Avalonia.Layout.Orientation.Horizontal,
                            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { yes, no }
                        }
                    }
                };
                if (!await dialog.ShowDialog<bool>(host) || !host.IsVisible || selectionToken.IsCancellationRequested) return;
            }
            catch (Exception error) { layerWarning = error.Message; InvalidateVisual(); return; }
            finally { reviewingText = false; if (host.IsVisible && !passive) Focus(); }
        }
        int n = entries.Areas.Length;
        int next = regionIndex < 0 ? 0 : (regionIndex + direction + n) % n;
        ResetShape(CaptureShapeMode.Rectangle);
        layerWarning = null;
        regionIndex = next;
        snapHit = null;
        recalled = entries.Areas[next];
        InvalidateVisual();
    }
    private PixelRect? activeRegion;
    private PixelRect? recalled
    {
        get => activeRegion;
        set
        {
            if (value == null) ResetInk();
            if (snapHit?.Box != value) snapHit = null;
            activeRegion = value;
            if (monitorAreas.Length > 0) InvalidateMeasure();
            UpdateActionBar();
        }
    }
    private PixelSize? lockedRatio;
    private bool custom;
    private bool confirmPortal;
    private bool stagedGrant;
    private Point? grantDrag;
    private bool CanReframeGrant => stagedGrant && !inkMode && ink is not { Marks.Length: > 0 } &&
        !Browsing && regionIndex < 0 && shape == null && mode == CaptureShapeMode.Rectangle &&
        recalled is { X:0, Y:0 } whole && whole.Size == selectionSize;
    private bool combinedDisplay;
    private PixelRect[] monitorAreas = [];

    private static PixelRect BestMonitor(PixelRect[] monitors, PixelRect box)
    {
        var point = new PixelPoint(box.X+box.Width/2, box.Y+box.Height/2);
        foreach (var monitor in monitors)
            // A shared edge belongs to the monitor starting there.
            if (point.X >= monitor.X && point.X < monitor.Right &&
                point.Y >= monitor.Y && point.Y < monitor.Bottom) return monitor;
        // The center can be in an empty corner of an L-shaped monitor setup.
        // 1.0.1 uses Screen.FromPoint(center). In a gap it picks the closest
        // screen to that point, even if more of the selection crosses another.
        return monitors.MinBy(m =>
        {
            long dx = point.X-Math.Clamp(point.X,m.X,m.Right-1);
            long dy = point.Y-Math.Clamp(point.Y,m.Y,m.Bottom-1);
            return dx*dx + dy*dy;
        });
    }

    private Rect MonitorBounds(Rect area, bool byPointer = false)
    {
        if (monitorAreas.Length == 0) return area;
        var box = !byPointer && recalled is PixelRect selected
            ? selected : new PixelRect(SamplePoint(area,selectionSize),new PixelSize(1,1));
        var monitor = BestMonitor(monitorAreas,box);
        double sx = area.Width/selectionSize.Width, sy = area.Height/selectionSize.Height;
        return new Rect(area.X+monitor.X*sx,area.Y+monitor.Y*sy,monitor.Width*sx,monitor.Height*sy);
    }
    private string? mediaPrompt;
    private bool reselectRecording;
    private bool MediaRectangle => !Browsing && depth == 0 && !custom && !confirmPortal &&
        mode == CaptureShapeMode.Rectangle && shape == null;
    private bool CanStartMedia => MediaRectangle &&
        (!combinedDisplay || recalled is PixelRect box && monitorAreas.Any(m => m.Intersect(box) == box));
    private bool CanStartScroll => CanStartMedia || MediaRectangle && combinedDisplay &&
        physicalBounds?.Size == selectionSize && recalled is PixelRect box &&
        ScrollToolbar.CoveredDesktop(box,monitorAreas);
    private (PixelPoint Origin, PixelRect Box, int Horizontal, int Vertical)? moving;

    private void MoveCustom(Point point)
    {
        if (moving is not { } drag) return;
        var p = Pixel(point);
        var box = drag.Box;
        recalled = CapturePlan.Drag(box,selectionSize,p.X-drag.Origin.X,p.Y-drag.Origin.Y,
            drag.Horizontal,drag.Vertical,lockedRatio);
        InvalidateVisual();
    }
    private string? notice;
    private Point? anchor;
    private Point cursor;
    private readonly Action<PixelRect> confirm;
    private readonly IBrush shade = new SolidColorBrush(Color.FromArgb(90, 18, 25, 30));
    private Pen border => new(InkAccent, 2);

    private readonly PixelSize selectionSize;

    internal RegionPicker(Bitmap image, Action<PixelRect> confirm, PixelSize? selectionSize = null)
    {
        this.image = image;
        this.selectionSize = selectionSize ?? image.PixelSize;
        this.confirm = confirm;
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    private Rect ContentRect() => ContentRect(Bounds.Size);

    private Rect ContentRect(Size bounds)
    {
        if (Browsing) return PageContent();
        double scale = Math.Min(bounds.Width / image.PixelSize.Width, bounds.Height / image.PixelSize.Height);
        var size = new Size(image.PixelSize.Width * scale, image.PixelSize.Height * scale);
        return new Rect((bounds.Width - size.Width) / 2, (bounds.Height - size.Height) / 2, size.Width, size.Height);
    }

    internal static PixelRect ToPixels(Rect content, PixelSize size, Point first, Point last)
    {
        if (content.Width <= 0 || content.Height <= 0) return default;
        var map = new FlyPin.Core.PixelTransform(content.X, content.Y, content.Width, content.Height, size.Width, size.Height);
        return map.Drag(first.X, first.Y, last.X, last.Y).Rect();
    }

    public override void Render(DrawingContext context) => DrawPicker(context, false);

    private void DrawPicker(DrawingContext context, bool snapshot)
    {
        DrawScene(context, snapshot);
        DrawCaption(context);
    }

    private void DrawFrozenFrame(DrawingContext context,Rect area)
    {
        // The mixed Mac desktop already stores each 1x pixel as a 2x2
        // block. Pick one sample per output pixel, both under the shade
        // and inside the selection. Do not filter the full frame per move.
        if (OperatingSystem.IsMacOS() && combinedDisplay &&
            image.PixelSize.Width==area.Width*2 && image.PixelSize.Height==area.Height*2)
        {
            using var sampling=context.PushRenderOptions(new RenderOptions {
                BitmapInterpolationMode=BitmapInterpolationMode.None
            });
            context.DrawImage(image,area);
        }
        else context.DrawImage(image,area);
    }

    private void DrawScene(DrawingContext context, bool snapshot)
    {
        if (Browsing) { browser!.Draw(context,this); return; }
        var area = ContentRect();
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        DrawFrozenFrame(context,area);
        context.FillRectangle(shade, area);
        string hint = (toolbarOnRelease ? "松开显示操作栏，按住 Shift 松开直接确认" : "拖动框选，按住 Shift 松开可微调") +
            "   ·   Enter 使用整张   ·   Esc 取消" + switches;
        if (history != null) hint += "   ·   R 历史选区";
        if (picked != null)
        {
            string finish = mode is CaptureShapeMode.Polygon or CaptureShapeMode.Blocks
                ? (toolbarOnRelease ? "退格撤销 · Enter 显示操作栏 · Shift+Enter 直接确认" : "退格撤销 · Enter 完成 · Shift+Enter 微调")
                : (toolbarOnRelease ? "松开显示操作栏 · Shift 松开直接确认" : "拖动框选 · Shift 松开微调");
            hint = Modes[(int)mode] + " · 1 矩形  2 椭圆  3 自由  4 多边形  5 多区域\n" +
                finish + " · Esc 取消" + switches +
                (history == null ? "" : " · R 历史");
            if (regionAction != null && !toolbarOnRelease) hint += " · 微调时显示操作栏";
            DrawDraft(context, area);
        }
        if ((CanSnap || relocation != null) && recalled == null && anchor == null)
        {
            if (relocation == null) hint += "\n单击吸附 · " +
                (passive && DesktopCapture.UsesPortal && !passiveSnap ? "全屏时 F2 不可用" : "F2 切换") +
                " · " + SnapMode;
            else hint = relocation.Hint + switches;
            if (hover is PixelRect target)
            {
                double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
                var box = new Rect(area.X + sx * target.X, area.Y + sy * target.Y,
                    target.Width * sx, target.Height * sy);
                Reveal(context, area, mode == CaptureShapeMode.Ellipse ? new EllipseGeometry(box) : new RectangleGeometry(box));
                DrawBadge(context,target,box);
                hint += $" · {target.Width} × {target.Height} px";
            }
        }
        if (passive && regionAction == null) hint = relocation == null
            ? "全屏中键盘留在原窗口，拖动框选，右键取消。" : relocation.Hint.Replace("Esc","右键");
        if (notice != null) hint = notice;
        if (recalled is PixelRect selected)
        {
            double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
            var box = new Rect(area.X + sx * selected.X, area.Y + sy * selected.Y,
                selected.Width * sx, selected.Height * sy);
            var outline = shape?.Preview(box) ?? new RectangleGeometry(box);
            Reveal(context,area,outline);
            if (!custom && !confirmPortal) DrawSelection(context, selected, box, outline, snapshot);
            if (custom)
                foreach (var corner in new[] { box.TopLeft,box.TopRight,box.BottomLeft,box.BottomRight })
                    context.DrawEllipse(border.Brush,null,corner,4,4);
            hint = (custom ? $"帧内位置 {selected.X}, {selected.Y} · 拖动定位或拉伸边角" + (lockedRatio != null ? " · 比例已锁定" : "") + "\n" : "") +
                (regionIndex >= 0 ? $"R {regionIndex+1}/{history!.Areas.Length}   ·   " : "") +
                $"{selected.Width} × {selected.Height} px   ·   方向键移动   ·   Ctrl 扩展   ·   Shift 收缩   ·   Enter 确认   ·   Esc 取消";
            if (CanReframeGrant) hint = $"{selected.Width} × {selected.Height} px   ·   可直接标注或拖动重新框选   ·   Enter 确认   ·   Esc 取消";
        }
        if (anchor.HasValue && mode != CaptureShapeMode.Freehand)
        {
            var box = new Rect(anchor.Value, cursor).Normalize().Intersect(area);
            var pixels = ToPixels(area, selectionSize, anchor.Value, cursor);
            if (box.Width > 0 && box.Height > 0)
            {
                Reveal(context, area, mode == CaptureShapeMode.Ellipse ? new EllipseGeometry(box) : new RectangleGeometry(box));
                DrawBadge(context,pixels,box);
                hint = $"{pixels.Width} × {pixels.Height} px";
            }
        }
        if (!snapshot && Interactive && !confirmPortal && relocation == null)
        {
            DrawGuides(context, area);
            if (guideWarning) hint += "\n部分截图设置读取失败。请在设置中重新保存。";
            else if (guides.GuideMode == 0 && anchor == null && recalled == null && notice == null)
                hint += " · Alt 辅助线";
        }
        if (confirmPortal && recalled is PixelRect prior)
            hint = $"请核对本次授权的画面和复拍选区   ·   {prior.Width} × {prior.Height} px\nEnter 确认复拍   ·   Esc 取消";
        if (reselectRecording && recalled == null)
            hint = "请在新画面上拖动框选，按 Enter 确认   ·   Esc 取消";
        if (mediaPrompt != null) hint = mediaPrompt + "\n" + hint;
        else if (CanChooseAction && CanStartMedia) hint += "\nL 长截图   ·   G 录屏";
        else if (CanChooseAction && CanStartScroll) hint += "\nL 长截图";
        if (layerWarning != null) hint = layerWarning;
        if (depth > 0) hint = $"第 {depth} 层 · Esc 返回上一层\n" + hint;
        if (!custom && !confirmPortal && mediaPrompt == null && layerWarning == null &&
            notice == null && !guideWarning && regionAction != null)
        {
            DrawKeyGuide(context,area);
            DrawPointerHint(context);
            if (!snapshot) DrawVirtualCursor(context);
            return;
        }
        var label = new FormattedText(hint, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 15, Brushes.White);
        var labelBox = new Rect((Bounds.Width - label.Width) / 2 - 16, 22, label.Width + 32, label.Height + 16);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#E419302E")), null, labelBox, 8, 8);
        context.DrawText(label, new Point(labelBox.X + 16, labelBox.Y + 8));
    }

    private Rect SelectionBounds(PixelRect box)
    {
        var area = ContentRect();
        double sx = area.Width / selectionSize.Width, sy = area.Height / selectionSize.Height;
        return new Rect(area.X + sx * box.X, area.Y + sy * box.Y, box.Width * sx, box.Height * sy);
    }

    private bool InSelection(Rect bounds) =>
        bounds.Contains(cursor) && (shape == null || shape.Preview(bounds).FillContains(cursor));

    private void SelectionClick(SelectionMouseAction action)
    {
        if (action == SelectionMouseAction.None || inkMode || ink?.Active == true || reviewingText || browser?.Busy == true) return;
        if (action == SelectionMouseAction.Cancel) cancelSelection?.Invoke();
        else
        {
            ChooseAction(action switch {
                SelectionMouseAction.Copy => RegionAction.Copy,
                SelectionMouseAction.Pin => RegionAction.Pin,
                SelectionMouseAction.Recognize => RegionAction.Ocr,
                SelectionMouseAction.QuickSave => RegionAction.QuickSave,
                SelectionMouseAction.Save => RegionAction.Save,
                _ => throw new InvalidDataException("选区鼠标动作无效。")
            });
        }
    }

    private bool HandleSelectedPress(PointerPressedEventArgs e)
    {
        if (!CanChooseAction || recalled is not PixelRect box) return false;
        var bounds = SelectionBounds(box);
        if (!Browsing && TryGrip(e, box, bounds)) { draftPointer = e.Pointer; return true; }
        if (!InSelection(bounds)) return false;
        var button = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (button == PointerUpdateKind.MiddleButtonPressed)
        {
            // 1.0.1 resolves the middle-button binding on release, inside the selection.
            e.Handled = true;
            return true;
        }
        if (button != PointerUpdateKind.LeftButtonPressed) return false;
        if (BeginInk(e,box)) return true;
        e.Handled = true;
        if (e.ClickCount == 2 && mouseSettings.DoubleClick != SelectionMouseAction.None)
            SelectionClick(mouseSettings.DoubleClick);
        else if (!inkMode && !Browsing)
        {
            if (CanReframeGrant) grantDrag = cursor;
            moving = (Pixel(cursor), box, 0, 0);
            draftPointer = e.Pointer;
            UpdateActionBar();
            e.Pointer.Capture(this);
        }
        return true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        TrackPointer(e);
        if (confirmPortal || browser?.Busy == true || reviewingText) return;
        bool right = e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed;
        if (OpenMenu is { } menu)
        {
            menu.Hide();
            e.Handled = true;
            return;
        }
        if (frameControls?.Busy == true)
        {
            // Esc returns to the frozen frame. A right click delivered to
            // the selector itself still cancels the capture.
            if (right) { frameControls.Cancel(); cancelSelection?.Invoke(); }
            e.Handled = true;
            return;
        }
        if (Child is { IsVisible: true } bar && bar.Bounds.Contains(e.GetPosition(this)))
        {
            // Ignore the gaps between buttons as well as the buttons themselves.
            e.Handled = true;
            return;
        }
        if (right)
        {
            if (textEntry != null) FinishText(false);
            else if (inkMode && ink!=null && moving==null && recalled is PixelRect box &&
                (draftPointer?.Captured==this || InSelection(SelectionBounds(box))))
            {
                // The old annotation canvas covered only the selected shape.
                // Its right button finished node tools and ignored other tools.
                if (ink.IsPathTool) FinishInkLine();
            }
            else if (!Browsing) cancelSelection?.Invoke();
            e.Handled = true;
            return;
        }
        if (!FinishText(true)) return;
        if (HandleSelectedPress(e) || Browsing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        targets?.CancelControls();
        layerWarning = null;
        if (!ContentRect().Contains(cursor)) return;
        if (relocation != null)
        {
            PreviewRetake();
            draftPointer = e.Pointer;
            e.Pointer.Capture(this);
            return;
        }
        if (custom && recalled is PixelRect current)
        {
            var at = Pixel(cursor);
            int tolerance = Math.Max(1,(int)Math.Round(5*selectionSize.Width/ContentRect().Width));
            int Edge(int n,int low,int high)
            {
                int grip = Math.Min(tolerance,(high-low)/3);
                return Math.Abs(n-low) <= grip ? -1 : Math.Abs(n-high) <= grip ? 1 : 0;
            }
            int h = Edge(at.X,current.X,current.Right), v = Edge(at.Y,current.Y,current.Bottom);
            if ((h == 0 && (at.X < current.X || at.X >= current.Right)) ||
                (v == 0 && (at.Y < current.Y || at.Y >= current.Bottom)))
            {
                h = v = 0;
                current = new PixelRect(at.X-current.Width/2,at.Y-current.Height/2,current.Width,current.Height);
            }
            moving = (at,current,h,v);
            draftPointer = e.Pointer;
            MoveCustom(cursor);
            e.Pointer.Capture(this);
            return;
        }
        if (ink is { Marks.Length: > 0 }) return;
        recalled = null;
        shape = null;
        regionIndex = -1;
        notice = null;
        if (mode == CaptureShapeMode.Polygon)
        {
            Append(cursor);
            InvalidateVisual();
            return;
        }
        if (mode == CaptureShapeMode.Freehand) { vertices.Clear(); Append(cursor); }
        anchor = cursor;
        draftPointer = e.Pointer;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        TrackPointer(e);
        TrackGrip();
        if (anchor == null && (CanSnap || relocation != null) && recalled == null) Hover(cursor);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        TrackPointer(e);
        // Some mouse backends deliver an additional button press as a
        // move while the first button still owns the pointer.
        if (draftPointer==e.Pointer && (anchor!=null || moving!=null) &&
            e.GetCurrentPoint(this).Properties.PointerUpdateKind==PointerUpdateKind.RightButtonPressed)
        {
            e.Handled=true;
            cancelSelection?.Invoke();
            return;
        }
        TrackGrip();
        // A whole-image selection cannot be moved. Let a deliberate drag
        // redraw it while retaining clicks, double-clicks and edge resizing.
        if (moving is { Horizontal:0, Vertical:0 } && grantDrag is Point start && CanReframeGrant &&
            Math.Max(Math.Abs(cursor.X-start.X),Math.Abs(cursor.Y-start.Y)) >= 4)
        {
            stagedGrant = false;
            grantDrag = null;
            moving = null;
            anchor = start;
            recalled = null;
            InvalidateVisual();
            return;
        }
        if (moving != null) { MoveCustom(cursor); return; }
        if (recalled is PixelRect box && ink is { Active: true })
        {
            if (ink.DrawingPath) ink.PreviewNode(InkPoint(box));
            else ink.Move(InkPoint(box),e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            InvalidateVisual();
            return;
        }
        if (anchor == null && (CanSnap || relocation != null) && recalled == null) { Hover(cursor); return; }
        if (anchor == null && (mode != CaptureShapeMode.Polygon || vertices.Count == 0)) return;
        if (mode == CaptureShapeMode.Freehand) Append(cursor);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        targets?.CancelControls();
        hasPointer = false;
        virtualFrom = null;
        hover = null;
        InvalidateVisual();
        base.OnPointerExited(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        moving = null;
        draftPointer = null;
        if (ink is { Active: true, DrawingPath: false }) ink.Cancel();
        UpdateActionBar();
        if (anchor != null && mode == CaptureShapeMode.Freehand) vertices.Clear();
        anchor = null;
        if (hasPointer && recalled != null) TrackGrip();
        InvalidateVisual();
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        TrackPointer(e);
        if (relocation != null)
        {
            if (e.InitialPressMouseButton == MouseButton.Left && draftPointer == e.Pointer) ChooseRetake();
            return;
        }
        if (e.InitialPressMouseButton == MouseButton.Middle)
        {
            if (CanChooseAction && recalled is PixelRect area && InSelection(SelectionBounds(area)) &&
                (Child is not { IsVisible: true } bar || !bar.Bounds.Contains(cursor)))
            {
                e.Handled = true;
                SelectionClick(mouseSettings.MiddleClick);
            }
            return;
        }
        if (ink is { Active: true, DrawingPath: false } && recalled is PixelRect selected &&
            e.InitialPressMouseButton == MouseButton.Left)
        {
            ink.End(InkPoint(selected),e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Pointer.Capture(null);
            RefreshInk();
            e.Handled = true;
            return;
        }
        if (e.InitialPressMouseButton == MouseButton.Left)
            FinishSelectionDrag(KeepSelection(e.KeyModifiers));
    }

    // Nested captures freeze the on-screen drag first, then leave a completed
    // selection on the parent. Only a real release can directly publish it.
    private void FinishSelectionDrag(bool adjust)
    {
        if (moving != null)
        {
            MoveCustom(cursor);
            moving = null;
            UpdateActionBar();
            if (draftPointer?.Captured == this) draftPointer.Capture(null);
            return;
        }
        if (!anchor.HasValue) return;
        var box = ToPixels(ContentRect(), selectionSize, anchor.Value, cursor);
        snapHit = null;
        if ((CanSnap || regionAction != null && mode == CaptureShapeMode.Rectangle) && box.Width < 4 && box.Height < 4)
        {
            box = Hit(cursor,commit:true) ?? default;
            if (mode == CaptureShapeMode.Rectangle && box.Width >= 2 && box.Height >= 2)
                snapHit = (SnapPoint(cursor),box);
        }
        hover = null;
        anchor = null;
        if (draftPointer?.Captured == this) draftPointer.Capture(null);
        InvalidateVisual();
        if (mode == CaptureShapeMode.Freehand)
        {
            Append(cursor);
            if (notice == null) FinishPath(adjust);
            else vertices.Clear();
            return;
        }
        if (box.Width < 2 || box.Height < 2) return;
        if (mode == CaptureShapeMode.Blocks)
        {
            if (vertices.Count >= CaptureShape.MaxPoints) notice = "区域过多，请先完成或撤销";
            else { vertices.Add(box.Position); vertices.Add(new(box.Right, box.Bottom)); }
            return;
        }
        if (mode == CaptureShapeMode.Ellipse) shape = new(mode, box.Size, []);
        if ((adjust || reselectRecording) && Interactive) recalled = box;
        else confirm(box);
    }

    internal static PixelRect Adjust(PixelRect r, PixelSize size, Key key, KeyModifiers modifiers)
    {
        int dx = key == Key.Left ? -1 : key == Key.Right ? 1 : 0;
        int dy = key == Key.Up ? -1 : key == Key.Down ? 1 : 0;
        if (modifiers == KeyModifiers.None)
            return CapturePlan.Drag(r, size, dx, dy, 0, 0, null);
        int sign = modifiers == KeyModifiers.Shift ? -1 : 1;
        return CapturePlan.Drag(r, size, sign * dx, sign * dy, dx, dy, null);
    }

    internal static PixelRect PickerDisplay(PixelRect current, PixelRect? desktop, bool combined, PixelSize frame)
    {
        if (!combined) return current;
        if (OperatingSystem.IsMacOS() && desktop is PixelRect union)
        {
            var displays = MacPointer.ActiveDisplays();
            if (MacPointer.CombinedFrame(displays) == frame && DesktopCapture.Combined(displays) == union)
                return union;
            throw new IOException("屏幕布局或缩放已变化，请切回单屏重新截图。");
        }
        if (desktop is not PixelRect area || area.Size != frame)
            throw new IOException("虚拟桌面与截图尺寸不一致，请重新截图。");
        return area;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);

    internal static Task<PixelRect?> ConfirmPortal(SKBitmap frame,PixelRect display,ReviewAnchor prior,
        CancellationToken token) => Select(frame,display,revoked:token,
            initial:prior.Region(new(frame.Width,frame.Height)),confirmation:prior);

    internal static async Task<PixelRect?> Select(SKBitmap frame, PixelRect display,
        Action<int>? switchScreen = null, bool allowCombined = false, bool combined = false, CancellationToken revoked = default,
        RegionHistory? history = null, Action<CaptureShape?>? picked = null, PixelRect? desktop = null,
        PixelRect? initial = null, bool lockRatio = false, Layers? layers = null, Action? quickSave = null,
        ReviewAnchor? confirmation = null, Action<RegionAction>? action = null, string? mediaPrompt = null,
        Action<PinMark[]>? annotated = null, RegionAction primary = RegionAction.Copy,
        Action<SKBitmap>? refreshed = null, Action<LivePinTarget?>? liveTarget = null, RetakePlacement? relocation = null,
        WindowsSelectionFocus? sourceFocus = null, Func<bool>? bindRegion = null,
        MacPointer.SelectionFocus? macFocus = null, Action? reframeRecording = null, WindowCast.StillGrant? frozenCursor = null,
        GnomeFullscreen.CopyTarget? copyTarget = null, bool scrollMonitor = false, PortalPinOrigin? portalDesktop = null)
    {
        if (mediaPrompt != null && initial == null && reframeRecording == null)
            throw new IOException("缺少待核对的共享选区。");
        bool unavailable = false;
        T Read<T>(Func<string, T> load, T fallback)
        {
            try { return load(Portable.Data); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                unavailable = true;
                return fallback;
            }
        }
        var (settings, mouse, buttons, showToolbar) = await Task.Run(() => (
            Read(CaptureGuideSettings.Read, new CaptureGuideSettings(GuideMode: 2,
                CaptureDetectElements: false, NestedCaptureCursor: false)),
            action == null ? new SelectionMouseSettings() : Read(SelectionMouseSettings.Read,
                new SelectionMouseSettings(SelectionMouseAction.None, SelectionMouseAction.None)),
            action == null ? RegionToolbarSettings.Defaults : Read(RegionToolbarSettings.Read,
                RegionToolbarSettings.Defaults),
            action != null && confirmation == null && mediaPrompt == null &&
                Read(_ => RegionReleasePreference.ShowToolbar(), true)), revoked);
        var targets = desktop is PixelRect source && relocation is not { Window: null }
            ? await Task.Run(() => SnapTargets.Read(source,new(frame.Width,frame.Height),revoked,
                relocation != null || settings.CaptureDetectElements), revoked) : null;
        revoked.ThrowIfCancellationRequested();
        // The current display is only the launch monitor. A combined frame is
        // already in virtual-desktop pixels, including negative screen origins.
        display = PickerDisplay(display, desktop, combined, new PixelSize(frame.Width,frame.Height));
        var origin = display.Position;
        bool keepFocus = confirmation == null && mediaPrompt == null && ForegroundFullscreen.KeepFocus();
        bool manual = keepFocus || combined || OperatingSystem.IsMacOS() || switchScreen != null ||
            initial != null && action != null && !DesktopCapture.UsesPortal;
        using var pixels = frame.Copy(SKColorType.Bgra8888);
        using var image = new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888,
            pixels.AlphaType == SKAlphaType.Opaque ? Avalonia.Platform.AlphaFormat.Opaque :
            Avalonia.Platform.AlphaFormat.Premul, pixels.GetPixels(), new PixelSize(frame.Width, frame.Height),
            new Vector(96,96), pixels.RowBytes);
        var host = new Window {
            Title = "选择截图区域", ShowInTaskbar = false, Topmost = true,
            WindowDecorations = WindowDecorations.None, Position = origin,
            // A native macOS fullscreen Space consumes Escape while entering or
            // leaving fullscreen, keeping the capture task alive behind it.
            WindowState = manual ? WindowState.Normal : WindowState.FullScreen
        };
        string? placement = scrollMonitor && host.Screens.All.Count>1 ? Guid.NewGuid().ToString("N") : null;
        if (PinInput.IsGnomeWayland(host))
            WaylandProperties.SetAppId(host,placement==null ? "org.flypin.selector" : "org.flypin.selector.i"+placement);
        // Some X11 sessions have no window manager to honor the fullscreen hint.
        if (manual || OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
        {
            host.WindowStartupLocation = WindowStartupLocation.Manual;
            var scale = MacPointer.DesktopScale(host.Screens.ScreenFromPoint(origin)?.Scaling ?? 1);
            host.Width = display.Width / scale;
            host.Height = display.Height / scale;
        }
        var done = new TaskCompletionSource<PixelRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
        PixelRect? result = null;
        void Accept(PixelRect rect) { result = rect; host.Close(); }
        var picker = new RegionPicker(image, Accept) { Focusable = true, history = history, picked = picked,
            targets = targets, snapPixels = pixels, regionAction = action, guides = settings,
            guideWarning = unavailable, mouseSettings = mouse, toolbar = buttons, toolbarOnRelease = showToolbar,
            physicalBounds = desktop, origin = desktop?.Position ?? default, primary = primary, layerKeyLabel = layers?.Label, selectionToken = revoked,
            combinedDisplay = combined, mediaPrompt = mediaPrompt, relocation = relocation };
        if (combined && OperatingSystem.IsMacOS() &&
            MacPointer.CombinedFrame(MacPointer.ActiveDisplays(),out var standard)==picker.selectionSize)
            picker.expandedOutputs=standard.Select(m=>MacPointer.DisplayPixels(display,picker.selectionSize,m)).ToArray();
        if (combined)
            picker.monitorAreas = OperatingSystem.IsMacOS()
                ? MacPointer.ActiveDisplays().Select(m => MacPointer.DisplayPixels(display,picker.selectionSize,m)).ToArray()
                : DesktopCapture.Displays(host.Screens,false).Areas.Select(m =>
                    new PixelRect(m.X-origin.X,m.Y-origin.Y,m.Width,m.Height)).ToArray();
        using var gnome = confirmation==null && mediaPrompt==null && relocation==null && action!=null &&
            DesktopCapture.UsesPortal ? await GnomeFullscreen.TryOpen(host,false,passive => {
                host.ShowActivated=!passive;
                picker.PreserveSourceFocus(passive);
            }, targets == null ? null : () => {
                picker.passiveSnap = true;
                if (picker.CanSnap && picker.hasPointer && picker.anchor == null && picker.recalled == null)
                    picker.Hover(picker.cursor);
                picker.InvalidateVisual();
            }) : null;
        if (gnome?.Passive==true)
        {
            host.ShowActivated=false;
            picker.PreserveSourceFocus(true);
        }
        var grantScreens=portalDesktop==null ? null : host.Screens;
        bool layoutLost=false;
        bool LayoutChanged()=>portalDesktop!=null &&
            !portalDesktop.Outputs.SequenceEqual(PortalPinOrigin.Layout(grantScreens!));
        const string layoutMessage="屏幕布局已变化，请重新截图。";
        if (LayoutChanged()) throw new IOException(layoutMessage);
        var span = portalDesktop != null && !manual && placement==null && gnome?.Passive!=true &&
            action!=null && initial==null && PinInput.IsGnomeWayland(host)
            ? await GnomeDesktopPicker.Prepare(host,portalDesktop,revoked) : null;
        if (LayoutChanged()) throw new IOException(layoutMessage);
        using var foreground = keepFocus ? new FullscreenFocus(host,passive => picker.PreserveSourceFocus(passive)) : null;
        using var refresh = new FrameRefresh(host,picker,desktop,refreshed,revoked,frozenCursor);
        HistoryBrowser? pages = null;
        using var browserLifetime = pages = action != null && layers != null && mediaPrompt == null
            ? new HistoryBrowser(host,picker,Display,revoked) : null;
        picker.browser = pages;
        if (DesktopCapture.UsesPortal && showToolbar && initial == null && desktop != null &&
            relocation == null && !combined && ScreenshotPortal.CanStage(frame,host.Screens))
        {
            picker.stagedGrant = true;
            initial = new PixelRect(0,0,frame.Width,frame.Height);
        }
        if (initial is PixelRect seed)
        {
            picker.confirmPortal = confirmation != null;
            // A fixed-size screenshot is already staged. Confirmation-only
            // media requests deliberately keep their simpler positioning mode.
            picker.custom = !picker.confirmPortal && action == null;
            if (confirmation?.Shape is string mask) picker.shape = CaptureShape.Decode(mask);
            picker.recalled = seed;
            if (lockRatio) picker.lockedRatio = seed.Size;
        }
        if (reframeRecording != null)
        {
            picker.custom = true;
            picker.reselectRecording = true;
        }
        Key? heldCapture = null;
        if (layers != null)
        {
            void RequestLayer()
            {
                if (host.IsVisible && host.Content!=null && host.IsEnabled && !refresh.Busy && !picker.reviewingText &&
                    picker.OpenMenu == null && pages?.Busy != true && !revoked.IsCancellationRequested)
                    layers.Push(picker,Accept,Display);
            }
            layers.Register(RequestLayer);
            // Honor the configured capture chord before screen switching or annotation commands.
            // A global registration delivers its own callback. Only use the local fallback if
            // that registration is absent, and ignore auto-repeat even after the picker changes.
            host.AddHandler(InputElement.KeyDownEvent, (_, e) => {
                if (!layers.Matches(e) || picker.textEntry != null || picker.reviewingText ||
                    picker.OpenMenu != null) return;
                e.Handled = true;
                if (heldCapture == e.Key) return;
                heldCapture = e.Key;
                if (!layers.GloballyRegistered) RequestLayer();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            host.AddHandler(InputElement.KeyUpEvent, (_, e) => {
                if (e.Key == heldCapture) heldCapture = null;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        if (switchScreen != null)
        {
            picker.switches = "   ·   Ctrl+Tab 切屏";
            if (allowCombined)
            {
                var key = OperatingSystem.IsMacOS() ? "Cmd+Shift+A" : "Ctrl+Shift+A";
                picker.switches += $"   ·   {key} " + (combined ? "返回单屏" : "全部屏幕");
            }
            host.AddHandler(InputElement.KeyDownEvent, (_, e) => {
                if (layers?.Matches(e) == true || picker.Browsing || pages?.Busy == true ||
                    picker.depth > 0 || picker.anchor != null || picker.textEntry != null ||
                    picker.ink?.Active == true || refresh.Busy) return;
                bool cycle = e.Key == Key.Tab && (picker.picked == null || e.KeyModifiers.HasFlag(KeyModifiers.Control));
                bool all = allowCombined && e.Key == Key.A && (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
                    OperatingSystem.IsMacOS() && e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift));
                if (!cycle && !all) return;
                e.Handled = true;
                switchScreen(e.Key == Key.A ? 0 : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                host.Close();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        // Tab normally moves focus before Window.KeyDown sees the event.
        // While a shape is still being drawn it belongs to the picker.
        host.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key != Key.Tab || layers?.Matches(e) == true || picker.textEntry != null || picker.reviewingText || picker.confirmPortal ||
                picker.Browsing || pages?.Busy == true || refresh.Busy || picker.OpenMenu != null ||
                picker.moving != null || picker.ink?.Active == true) return;
            if (picker.ShapeKey(e)) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void CancelSelection()
        {
            if (picker.draftPointer?.Captured==picker) picker.draftPointer.Capture(null);
            if (pages?.Busy == true) { pages.CancelLoad(); return; }
            if (picker.Browsing) { pages!.Leave(); return; }
            if (picker.depth == 0) host.Close();
            else { picker.ReleasePreview(); layers!.Pop(Display); }
        }
        picker.cancelSelection = CancelSelection;
        var waitForRelease = action != null && relocation == null && DesktopCapture.UsesPortal &&
            host.PlatformImpl?.GetType().Assembly.GetName().Name == "Avalonia.Wayland"
            ? WaylandExitKeys(host, () => picker, CancelSelection, revoked) : null;
        void Display(RegionPicker value)
        {
            picker.targets?.CancelControls();
            value.cancelSelection = CancelSelection;
            value.mouseSettings = mouse;
            value.toolbarOnRelease = showToolbar;
            value.SyncToolbar(picker.toolbar);
            value.cursor = picker.cursor;
            value.hasPointer = picker.hasPointer;
            value.showAltGuides = picker.showAltGuides;
            value.guides = settings;
            value.guideWarning = unavailable;
            value.primary = primary;
            value.selectionToken = revoked;
            if (!value.Browsing && value.depth > 0) value.monitorAreas = pages?.Root.monitorAreas ?? picker.monitorAreas;
            value.layerKeyLabel = layers?.Label;
            value.physicalBounds = desktop;
            value.origin = desktop?.Position ?? default;
            value.PreserveSourceFocus(foreground?.Passive == true || gnome?.Passive==true);
            picker = value;
            value.regionAction = action;
            host.Content = action == null ? value : value.Surface();
            host.Title = "选择截图区域" + (value.depth > 0 ? $" · 第 {value.depth} 层" : "");
            if (!value.passive) value.Focus();
        }
        // Wayland may initially fullscreen on the pointer output. Do not
        // display shared pixels until Mutter confirms the intended monitor.
        if (placement==null && span==null) host.Content = action == null ? picker : picker.Surface();
        host.Closing += (_, e) => {
            // Alt+F4 / a window close cancels only the current child, like Escape. Accept,
            // access revocation and shutdown still terminate the entire capture session.
            if (layoutLost || picker.depth == 0 || result != null || revoked.IsCancellationRequested ||
                e.CloseReason is not (WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)) return;
            e.Cancel = true;
            CancelSelection();
        };
        host.Closed += (_, _) => {
            picker.targets?.CancelControls();
            done.TrySetResult(result);
        };
        bool portalF5Held = false;
        host.Deactivated += (_, _) =>
        {
            picker.LoseSelectionFocus();
            heldCapture = null;
            portalF5Held = false;
            if (refresh.Busy && !refresh.AwaitingGrant) refresh.Cancel();
        };
        host.KeyUp += (_, e) => {
            if (e.Key == Key.F5) { portalF5Held = false; refresh.Finish(); }
            if (e.Key is Key.LeftAlt or Key.RightAlt) picker.SetGuideModifier(false);
        };
        host.KeyDown += async (_, e) => {
            if (host.Content==null)
            {
                e.Handled=true;
                if (e.Key==Key.Escape) host.Close();
                return;
            }
            if (picker.textEntry != null || picker.reviewingText) return;
            if (relocation != null)
            {
                e.Handled = true;
                if (e.Key == Key.Escape) CancelSelection();
                return;
            }
            if (picker.OpenMenu is { } openMenu)
            {
                if (e.Key == Key.Escape) { e.Handled = true; openMenu.Hide(); }
                return;
            }
            if (pages?.Busy == true)
            {
                if (e.Key == Key.Escape) pages.CancelLoad();
                e.Handled = true;
                return;
            }
            if (picker.frameControls is { Busy: true } activeRefresh)
            {
                if (e.Key == Key.Escape) activeRefresh.Cancel();
                e.Handled = true;
                return;
            }
            if (action != null && !picker.Browsing && e.KeyModifiers == KeyModifiers.None &&
                e.Key is Key.W or Key.A or Key.S or Key.D)
            {
                picker.NudgeCursor(e.Key);
                e.Handled = true;
                return;
            }
            if (pages != null && picker.depth == 0 && e.KeyModifiers == KeyModifiers.None &&
                e.Key is Key.OemComma or Key.OemPeriod)
            {
                pages.Browse(e.Key == Key.OemComma ? 1 : -1);
                e.Handled = true;
                return;
            }
            if (picker.Browsing && e.Key == Key.R && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
                pages!.Leave();
            if (e.Key == Key.OemTilde && picker.frameControls?.CanToggleCursor == true && e.KeyModifiers == KeyModifiers.None)
            {
                refresh.ToggleCursor();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None && picker.depth == 0 && picker.anchor == null && picker.moving == null &&
                picker.ink?.Active != true && picker.frameControls != null)
            {
                // A held F5 can auto-repeat after Escape cancelled its preview.
                if (!portalF5Held) picker.frameControls.Begin(passPointer:true);
                portalF5Held = DesktopCapture.UsesPortal;
                e.Handled = true;
                return;
            }
            if (action != null && picker.recalled == null && picker.anchor == null && e.Key == Key.C &&
                e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
                picker.CursorColor(e.KeyModifiers == KeyModifiers.Shift) is string color)
            {
                e.Handled = true;
                picker.CopyCursorColor(color);
                return;
            }
            if (!picker.confirmPortal && e.Key == Key.M && e.KeyModifiers == KeyModifiers.None)
            {
                picker.magnify = !picker.magnify;
                picker.InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (picker.HandleInkKey(e)) { e.Handled = true; return; }
            // CaptureLayers in 1.0.1 keeps Ctrl+A available in the tray's
            // immediate copy mode. It has a layer stack but no action bar.
            bool directCopy = action == null && layers != null && picked != null && !picker.custom;
            if ((action != null || directCopy) && picker.recalled == null && e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                picker.moving == null)
            {
                picker.ResetShape(CaptureShapeMode.Rectangle);
                picker.snapHit = null;
                var whole = new PixelRect(picker.selectionSize);
                if (directCopy) { e.Handled = true; Accept(whole); return; }
                picker.recalled = whole;
                picker.InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (e.Key is Key.LeftAlt or Key.RightAlt)
            {
                picker.SetGuideModifier(true);
                e.Handled = true;
                return;
            }
            if (waitForRelease?.Invoke(e) == true) { e.Handled = true; return; }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelSelection();
            }
            else if (picker.confirmPortal)
            {
                e.Handled = true;
                if (e.Key==Key.Enter && e.KeyModifiers==KeyModifiers.None && picker.recalled is PixelRect region)
                    Accept(region);
            }
            // 1.0.1 ScreenCapture.KeyDown only switched the snap mode while
            // choosing a new region. A staged box keeps its original mode.
            else if (e.Key == Key.F2 && picker.depth == 0 && !picker.Browsing && picker.recalled == null &&
                picker.targets is { } scene && picker.anchor == null)
            {
                scene.Elements = !scene.Elements;
                if (!scene.Elements) scene.CancelControls();
                if (picker.CanSnap && picker.hasPointer) picker.Hover(picker.cursor);
                picker.InvalidateVisual();
                e.Handled = true;
            }
            else if (picker.moving != null) return;
            else if (reframeRecording != null && e.Key == Key.R && e.KeyModifiers == KeyModifiers.None &&
                picker.anchor == null)
            {
                e.Handled = true;
                reframeRecording();
                picker.recalled = null;
                picker.mediaPrompt = "已放弃原范围，请重新选择录屏区域。";
                picker.InvalidateVisual();
            }
            else if (picker.HandleActionKey(e) || picker.ShapeKey(e)) e.Handled = true;
            else if (e.Key == Key.R && picker.depth == 0 && history != null && picker.anchor == null &&
                e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                e.Handled = true;
                await picker.RecallArea(host, history, e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            }
            else if (!picker.Browsing && picker.recalled is PixelRect active && e.Key is Key.Left or Key.Right or Key.Up or Key.Down &&
                (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift or KeyModifiers.Control ||
                 OperatingSystem.IsMacOS() && e.KeyModifiers == KeyModifiers.Meta))
            {
                e.Handled = true;
                var next = Adjust(active, picker.selectionSize, e.Key, e.KeyModifiers);
                picker.recalled = picker.lockedRatio is PixelSize ratio && e.KeyModifiers != KeyModifiers.None
                    ? CapturePlan.Resize(active,next,picker.selectionSize,e.Key,ratio) : next;
                picker.InvalidateVisual();
            }
            else if (action == null && quickSave != null && SaveWindow.IsQuickSave(e) && picker.anchor == null && picker.notice == null)
            {
                e.Handled = true;
                quickSave();
                Accept(picker.recalled ?? new PixelRect(0, 0, frame.Width, frame.Height));
            }
            else if (action == null && e.Key == Key.Enter && picker.anchor == null && picker.notice == null)
            {
                if (mediaPrompt == null)
                    Accept(picker.recalled ?? new PixelRect(0, 0, frame.Width, frame.Height));
                else if (e.KeyModifiers == KeyModifiers.None && picker.recalled is PixelRect checkedRegion)
                    Accept(checkedRegion);
            }
        };
        void Fit()
        {
            if (!host.IsVisible || OperatingSystem.IsMacOS() || !manual) return;
            host.Position = origin;
            host.Width = display.Width / host.RenderScaling;
            host.Height = display.Height / host.RenderScaling;
            // Win32 can constrain the first Show to a single monitor work area.
            // Apply the exact physical rectangle again after the DPI transition.
            if (combined && OperatingSystem.IsWindows() && host.TryGetPlatformHandle() is { Handle: var hwnd } && hwnd != 0)
                SetWindowPos(hwnd,0,origin.X,origin.Y,display.Width,display.Height,0x0014);
        }
        host.ScalingChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Fit);
        var macSource = OperatingSystem.IsMacOS() && foreground?.Passive == true
            ? MacPointer.FullscreenTarget() : null;
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(host, picker: true);
        else if (foreground?.Passive==true) X11Fullscreen.PreparePicker(host);
        // The source can leave fullscreen while this picker is open. The
        // user may then activate the picker and cancel it. Remember the same
        // return target as a normal capture. BeforeShow never activates it,
        // and Restore only acts if the picker owned focus when it closed.
        sourceFocus?.BeforeShow(host);
        if (!keepFocus) macFocus?.BeforeShow(host);
        if (portalDesktop!=null)
        {
            // A monitor change invalidates the entire grant, including child selections.
            var screens=host.Screens;
            void Changed(object? sender,EventArgs e)
            {
                if (layoutLost || !LayoutChanged()) return;
                layoutLost=true;
                result=null;
                host.Close();
            }
            screens.Changed+=Changed;
            host.Closed+=(_,_)=>screens.Changed-=Changed;
        }
        host.Show();
        if (span!=null)
        {
            try
            {
                bool positioned=await span.Place(host,revoked);
                if (layoutLost || LayoutChanged()) throw new IOException(layoutMessage);
                revoked.ThrowIfCancellationRequested();
                if (positioned)
                {
                    picker.combinedDisplay=true;
                    picker.monitorAreas=span.Areas;
                }
                else if (host.IsVisible) span.RestorePreview(host);
                if (!host.IsVisible)
                {
                    layers?.Register(null);
                    picker.ReleasePreview();
                    return null;
                }
                host.Content=picker.Surface();
            }
            catch
            {
                if (host.IsVisible) host.Close();
                layers?.Register(null);
                picker.ReleasePreview();
                throw;
            }
        }
        if (placement!=null)
        {
            try
            {
                await ScrollMask.PlaceSelector(host,placement,display,revoked);
                if (!host.IsVisible) { picker.ReleasePreview(); return null; }
                host.Content=picker;
            }
            catch
            {
                if (host.IsVisible) host.Close();
                picker.ReleasePreview();
                throw;
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            MacPointer.PrepareOverlay(host, picker: true);
            MacPointer.CoverDisplay(host, display);
            foreground?.ShowMacPicker(display, macSource);
        }
        using var peers = OperatingSystem.IsMacOS() && combined && MacPointer.IndependentSpaces
            ? MacPickerScreens.Open(host,display) : null;
        bool AcceptsCommands() => picker.passive && !picker.reviewingText &&
            picker.textEntry == null && !revoked.IsCancellationRequested;
        using var fullscreenKeys = foreground?.Passive == true && action != null && relocation == null
            ? OperatingSystem.IsWindows()
                ? WindowsPickerCommands.Listen(host,sourceFocus,AcceptsCommands)
                : OperatingSystem.IsMacOS()
                    ? WindowsPickerCommands.ListenMac(host,macSource,
                        () => foreground.HasMacPicker && AcceptsCommands())
                    : X11Fullscreen.PickerCommands(host,AcceptsCommands)
            : null;
        if (!OperatingSystem.IsMacOS() && manual) { Fit(); Avalonia.Threading.Dispatcher.UIThread.Post(Fit); }
        if (!picker.passive && (span==null || host.IsActive))
        {
            if (span==null) host.Activate();
            picker.Focus();
        }
        using var macSwitch = OperatingSystem.IsMacOS() && switchScreen != null && !picker.passive
            ? MacPointer.ScreenSwitch.Listen(host) : null;
        using var registration = revoked.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (host.IsVisible) host.Close();
        }));
        var choice = await done.Task;
        picker.ReleasePreview();
        layers?.Register(null);
        if (layoutLost || choice!=null && LayoutChanged()) throw new IOException(layoutMessage);
        if (choice != null)
        {
            bool first = !picker.Browsing && picker.depth == 0 && picker.shape == null;
            // 1.0.1 binds a hand-drawn workbench or recording crop only when
            // the window at the centre contains the whole selection.
            if (first && !DesktopCapture.UsesPortal && bindRegion?.Invoke() == true)
                liveTarget?.Invoke(choice.Value == new PixelRect(picker.selectionSize)
                    ? null : picker.targets?.RecordingTarget(choice.Value));
            else
                liveTarget?.Invoke(first && picker.snapHit is { } hit && hit.Box == choice.Value
                    ? picker.targets?.LiveTarget(hit.Point,choice.Value) : null);
            if (picker.Browsing) pages!.Accept(layers!);
            else if (picker.depth > 0) layers!.AcceptLayer();
            else refresh.Publish();
            if (primary==RegionAction.Copy) gnome?.TransferTo(copyTarget);
            picked?.Invoke(picker.shape);
            annotated?.Invoke(picker.ink?.InRegion(choice.Value) ?? []);
        }
        return choice;
    }
}
