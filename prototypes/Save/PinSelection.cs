using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The selection owns its SKBitmap only until the picker returns. Copy the
    // unmarked pixels and keep all marks in source coordinates, independently
    // of the previous workbench document and its archive ticket.
    private void PinSelection(SKBitmap original, PixelRect screenBounds, PinMark[] marks,
        ArchiveTicket? archive, bool edit = false, PortalPinOrigin? pinOrigin = null)
    {
        var image = CopyInkBase(original);
        PinWindow pin;
        try { pin = new PinWindow(image, Report) { Archive = archive, SelectionOrigin = pinOrigin }; }
        catch { image.Dispose(); throw; }
        try { pin.PrepareSelection(screenBounds, marks); }
        catch { pin.ExitSession(false); throw; }
        AddPin(pin);
        if (edit) pin.BeginAnnotation();
    }
}

internal sealed partial class PinWindow
{
    private PixelRect? initialSelection;
    private double rasterScale=1;
    internal PortalPinOrigin? SelectionOrigin { private get; init; }
    private (double Zoom, double Opacity)? originalView;
    private sealed record ResizeGrip(IPointer Pointer, PixelPoint Down, PixelPoint Origin,
        double Width, double Height, int X, int Y, double PhysicalZoom,
        PixelSize InitialPixels, double InitialScale, int InitialInset);

    // The Win32 reference anchors the image, not its translucent surround.
    // A DPI change during the drag changes both DIP units and the glow width.
    internal static int MixedDpiOffset(int before,int after,int oldInset,int newInset,int direction)
    {
        int difference = (before-2*oldInset) - (after-2*newInset);
        return oldInset-newInset + difference*(1-direction)/2;
    }
    private ResizeGrip? resizing;
    private StandardCursorType? lastGrip;

    private static double MacGripZoom(double physicalZoom, double initialScale, double delta, double currentScale)
    {
        // AppKit reports the entire drag in desktop points. Rebase the
        // pressed width to points before enforcing the current pixel limits.
        double points = physicalZoom / initialScale + delta;
        return Math.Clamp(points * currentScale, .1, 8) / currentScale;
    }

    internal void PrepareSelection(PixelRect bounds, PinMark[] annotations)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidDataException("贴图选区无效。");
        if (SelectionOrigin!=null && PinInput.IsGnomeWayland(this) &&
            SelectionOrigin.ScaledSelection(PortalPinOrigin.Layout(Screens),bounds) is { } mapped &&
            CanPlaceSelection(SelectionOrigin.Outputs,mapped.Rect))
        {
            bounds=mapped.Rect;
            rasterScale=mapped.Scale;
        }
        initialSelection = bounds;
        PrepareLayers(annotations);
    }

    internal void PrepareLayers(PinMark[] annotations)
    {
        if (!ValidEditorMarks(annotations)) throw new InvalidDataException("贴图标注坐标无效。");
        if (annotations.Length == 0) return;
        CheckInkSize(annotations);
        var layers = annotations.ToArray();
        PinMark.Renumber(layers);
        PaintInk(layers, false);
        tool = PinTool.Select;
    }

    private void PositionSelection(PixelRect bounds, double scale)
    {
        // Width/Height are DIPs, Position is a desktop coordinate. The border
        // and glow must sit outside the selection, even on a second monitor.
        scale = rasterScale!=1 ? 1 : MacPointer.DesktopScale(scale);
        int inset = InsetPixels(scale);
        zoom = bounds.Width / (SnapshotSize.Width * scale);
        Width = (bounds.Width + inset * 2) / scale;
        Height = (bounds.Height + inset * 2) / scale;
        if (!DesktopCapture.UsesPortal)
            Position = new PixelPoint(bounds.X - inset, bounds.Y - inset);
    }

    // The portal raster scale describes the original screenshot. Once
    // mapped, use the current output for every 1:1 view and wheel step.
    private double PinZoomScale => RenderScaling;

    private void ToggleOriginalView()
    {
        if (locked || paths != null || Editing || cropping != null || resizing != null) return;
        var previous = originalView;
        originalView = previous == null ? (zoom, normalOpacity) : null;
        ResizeTo(previous?.Zoom ?? 1 / PinZoomScale);
        ChangeOpacity(previous?.Opacity ?? 1);
    }

    // A Wayland wheel event can reuse the last local mouse position after
    // Mutter has moved the frame. Keep the image fraction until motion.
    private (Point Local, Point Fraction, Size Size)? wheelAnchor;

    private void Wheel(PointerWheelEventArgs e)
    {
        if (editingForSave) return;
        e.Handled = true;
        if (pen != null || cropping != null || resizing != null || e.Delta.Y == 0) return;
        if (effects.Crop is { } crop && e.KeyModifiers == KeyModifiers.Shift)
        {
            int step = (int)Math.Round(e.Delta.Y * Math.Max(8, crop.Height / 5));
            ChangeCrop(crop with { Y = Math.Clamp(crop.Y - step, 0,
                effects.Oriented(bitmap!.PixelSize).Height - crop.Height) }, false);
            return;
        }
        originalView = null;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            ChangeOpacity(normalOpacity + .05 * e.Delta.Y);
            return;
        }
        var point = e.GetPosition(this);
        double inset = InsetPixels(RenderScaling) / RenderScaling;
        double w = Width, h = Height;
        var start = InputOrigin();
        double stepSize = e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? .01 : .1;
        double scale = PinZoomScale;
        ResizeTo(Math.Clamp(zoom * scale + stepSize * e.Delta.Y, .1, 8) / scale);
        if (locked) return;
        if (DesktopCapture.UsesPortal)
        {
            if (PinInput.IsGnomeWayland(this))
            {
                // Mutter frame coordinates and Avalonia window sizes are logical.
                cancelPlacement = true;
                double Fraction(double at, double length) =>
                    Math.Clamp((at - inset) / Math.Max(1, length - inset * 2), 0, 1);
                var anchor = wheelAnchor is { } last && last.Local == point && last.Size == new Size(w,h)
                    ? last.Fraction : new Point(Fraction(point.X,w), Fraction(point.Y,h));
                wheelAnchor = (point,anchor,new Size(Width,Height));
                _ = AnchorGnomeWheel((int)Math.Round((w-Width)*anchor.X), (int)Math.Round((h-Height)*anchor.Y));
            }
            return;
        }
        int Shift(double at, double before, double after) => (int)Math.Round(
            (after - before) * MacPointer.DesktopScale(RenderScaling) * Math.Clamp((at - inset) / Math.Max(1, before - inset * 2), 0, 1));
        PositionAfterGesture(new PixelPoint(start.X - Shift(point.X, w, Width), start.Y - Shift(point.Y+clippedTop, h, Height)));
    }

    private (int X, int Y) Edge(Point at, KeyModifiers keys)
    {
        if (locked || Editing || !IsHitTestVisible || paths != null || cropping != null || keys.HasFlag(KeyModifiers.Shift))
            return default;
        int Direction(double p, double length)
        {
            var border = InsetPixels(RenderScaling) / RenderScaling;
            int pixels = (int)Math.Round((length - 2 * border) * RenderScaling);
            double edge = Math.Min(6, pixels / 4) / RenderScaling;
            return p < border + edge ? -1 : p >= length - border - edge ? 1 : 0;
        }
        return (Direction(at.X, Width), Direction(at.Y+clippedTop, Height));
    }

    private void WireView(Border view)
    {
        if (DesktopCapture.UsesPortal)
            AddHandler(PointerPressedEvent,(_,_)=>cancelPlacement=true,Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
        // Converting the full fractional point via PointToScreen truncates
        // coordinates like 331.999999 at 125% scale, making a grip skip a
        // pixel. Round the distance from the window origin instead.
        PixelPoint GripPosition(Point at)
        {
            var origin = this.PointToScreen(default);
            var scale = MacPointer.DesktopScale(RenderScaling);
            return new PixelPoint(origin.X + (int)Math.Round(at.X*scale),
                origin.Y + (int)Math.Round(at.Y*scale));
        }
        DesktopCapture.X11GripPointer? pointer = null;
        void EndGrip()
        {
            resizing = null;
            pointer?.Dispose();
            pointer = null;
        }
        Closed += (_,_) => EndGrip();
        IPointer? compositorMove = null;
        bool middleDown = false;
        if (DesktopCapture.UsesPortal)
        {
            view.PointerExited += (_,_) => { wheelAnchor = null; middleDown = false; };
            view.PointerMoved += (_,e) => {
                if (wheelAnchor?.Local != e.GetPosition(this)) wheelAnchor = null;
                // Mutter owns the release after BeginMoveDrag. Avalonia may
                // then deliver the next button changes as pointer moves.
                if (e.Pointer != compositorMove || Editing || locked || resizing != null) return;
                var buttons = e.GetCurrentPoint(view).Properties;
                if (buttons.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
                    middleDown = true;
                if (middleDown && buttons.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
                {
                    middleDown = false;
                    ToggleOriginalView();
                    e.Handled = true;
                }
            };
            view.PointerPressed += (_,_) => wheelAnchor = null;
            Deactivated += (_,_) => wheelAnchor = null;
            ScalingChanged += (_,_) => wheelAnchor = null;
        }
        view.PointerWheelChanged += (_, e) => Wheel(e);
        view.PointerPressed += (_, e) =>
        {
            if (locked || Editing || e.Handled || !e.GetCurrentPoint(view).Properties.IsLeftButtonPressed) return;
            var at = e.GetPosition(this);
            var edge = Edge(at, e.KeyModifiers);
            if ((e.ClickCount == 2 || edge == default) && TryWindowMove(e))
            {
                if (e.ClickCount != 2 && PinInput.IsGnomeWayland(this)) compositorMove = e.Pointer;
                return;
            }
            // 1.0.1 starts each resize at the actual client width. The last
            // requested zoom can differ by a fraction of a pixel after layout.
            var initial = new PixelSize((int)Math.Round(ClientSize.Width * RenderScaling),
                (int)Math.Round(ClientSize.Height * RenderScaling));
            int inset = InsetPixels(RenderScaling);
            int pixels = Math.Max(1,initial.Width - 2 * inset);
            EndGrip();
            if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal && e.Pointer.Type == PointerType.Mouse)
                pointer = new DesktopCapture.X11GripPointer();
            var origin = OperatingSystem.IsMacOS() ? this.PointToScreen(default) : InputOrigin();
            resizing = new(e.Pointer, GripPosition(at), origin, Width, Height, edge.X, edge.Y,
                pixels / (double)SnapshotSize.Width, initial, RenderScaling, inset);
            e.Pointer.Capture(view);
            e.Handled = true;
        };
        view.PointerMoved += (_, e) =>
        {
            if (Editing) return;
            var at = e.GetPosition(this);
            if (resizing is not { } grip)
            {
                var (x, y) = Edge(at, e.KeyModifiers);
                var kind = x == 0 ? (y == 0 ? StandardCursorType.Arrow : StandardCursorType.SizeNorthSouth) :
                    y == 0 ? StandardCursorType.SizeWestEast : x == y ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner;
                if (lastGrip != kind || view.Cursor == null)
                {
                    lastGrip = kind;
                    view.Cursor = kind == StandardCursorType.Arrow ? Cursor.Default : new Cursor(kind);
                }
                return;
            }
            if (grip.Pointer != e.Pointer || locked) return;
            var p = pointer?.Read() ?? GripPosition(at);
            // 1.0.1 Pin.OnMouseMove keeps the grabbed pixel under the cursor.
            // The centre of a still image moves without entering Win32's
            // modal move loop, snapping to a screen edge or changing its zoom.
            if (grip.X == 0 && grip.Y == 0)
            {
                PositionAfterGesture(new PixelPoint(grip.Origin.X + p.X - grip.Down.X, grip.Origin.Y + p.Y - grip.Down.Y));
                e.Handled = true;
                return;
            }
            double w = grip.X == 0 ? 0 : SnapshotSize.Width, h = grip.Y == 0 ? 0 : SnapshotSize.Height;
            double delta = ((p.X-grip.Down.X)*grip.X*w + (p.Y-grip.Down.Y)*grip.Y*h) / (w*w+h*h);
            ResizeTo(OperatingSystem.IsMacOS()
                ? MacGripZoom(grip.PhysicalZoom, grip.InitialScale, delta, RenderScaling)
                : Math.Clamp(grip.PhysicalZoom + delta, .1, 8) / RenderScaling);
            // X11 can deliver ConfigureNotify for the move before a deferred
            // layout sends the resize, restoring the previous client size.
            // AppKit also needs the size applied on the original screen
            // before a cross-screen move changes the backing scale. Keep
            // both operations in Avalonia rather than also writing NSWindow.
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
                UpdateLayout();
            // 1.0.1 anchors the opposite edge and uses integer division to
            // centre the other axis. An odd pixel stays on the trailing side.
            int Offset(double diff, int sign) => (int)Math.Round(diff * MacPointer.DesktopScale(RenderScaling)) * (1 - sign) / 2;
            if (OperatingSystem.IsWindows() && grip.InitialScale!=RenderScaling)
            {
                int inset=InsetPixels(RenderScaling);
                Position = new PixelPoint(
                    grip.Origin.X + MixedDpiOffset(grip.InitialPixels.Width,(int)Math.Round(Width*RenderScaling),
                        grip.InitialInset,inset,grip.X),
                    grip.Origin.Y + MixedDpiOffset(grip.InitialPixels.Height,(int)Math.Round(Height*RenderScaling),
                        grip.InitialInset,inset,grip.Y));
            }
            else if (!DesktopCapture.UsesPortal)
            {
                var target = new PixelPoint(grip.Origin.X + Offset(grip.Width - Width, grip.X),
                    grip.Origin.Y + Offset(grip.Height - Height, grip.Y));
                if (OperatingSystem.IsMacOS() && grip.X<0 && Position!=target &&
                    Screens.All.Count>1 && MacPointer.IndependentSpaces)
                {
                    var frame = new PixelRect(target,PixelSize.FromSize(ClientSize,1));
                    var dest = Screens.All.FirstOrDefault(s=>s.Bounds.Contains(frame.Center));
                    if (dest!=null && dest.Scaling<grip.InitialScale && dest.Bounds.Contains(target) &&
                        frame.Bottom<=dest.Bounds.Bottom && frame.Right>dest.Bounds.Right)
                    {
                        // In separate Spaces, AppKit can restore the last frame
                        // local to the lower-density screen after a seam move.
                        // Establish its exact origin and height on that screen
                        // before extending the trailing edge across the seam.
                        MacPointer.CoverDisplay(this,dest.Bounds.Intersect(frame));
                        MacPointer.CoverDisplay(this,frame);
                    }
                }
                if (!OperatingSystem.IsMacOS() || Position!=target) PositionAfterGesture(target);
            }
            e.Handled = true;
        };
        view.PointerReleased += (_, e) =>
        {
            if (compositorMove == e.Pointer) { compositorMove = null; middleDown = false; }
            if (resizing?.Pointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Left)
            {
                // Wayland gives us surface-local pointer coordinates. Moving
                // the surface mid-drag would feed the offset back into zoom.
                int dx=0,dy=0;
                if (resizing is { } finished && !locked && PinInput.IsGnomeWayland(this))
                {
                    int Shift(double diff,int direction)=>(int)Math.Round(diff)*(1-direction)/2;
                    // Window sizes and Mutter frame positions are both logical.
                    dx=Shift(finished.Width-Width,finished.X);
                    dy=Shift(finished.Height-Height,finished.Y);
                }
                EndGrip();
                e.Pointer.Capture(null);
                e.Handled = true;
                if (dx!=0 || dy!=0) _ = AnchorGnomeResize(dx,dy);
            }
            else if (e.InitialPressMouseButton == MouseButton.Middle && !Editing)
            {
                ToggleOriginalView();
                e.Handled = true;
            }
        };
        view.PointerCaptureLost += (_, e) => { if (resizing?.Pointer == e.Pointer) EndGrip(); };
    }
}
