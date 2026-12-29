using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private sealed record Drag(IPointer Pointer, Point Start, PinCrop Initial, bool Pan);
    private Drag? cropping;
    private Border? selection;
    private MenuItem? cropMenu;
    private Point? hover;
    private bool suppressContext;

    private PinCrop CurrentArea()
    {
        var size = effects.Oriented(bitmap!.PixelSize);
        return effects.Crop ?? new PinCrop(0,0,size.Width,size.Height);
    }

    private Rect PictureBounds()
    {
        var bounds = textCard is { IsVisible:true } card ? card.Bounds : picture!.Bounds;
        var size = SnapshotSize;
        double scale = Math.Min(bounds.Width/size.Width,bounds.Height/size.Height);
        double w = size.Width*scale, h = size.Height*scale;
        return new Rect(bounds.X+(bounds.Width-w)/2,bounds.Y+(bounds.Height-h)/2,w,h);
    }

    private void UpdateCropMenu()
    {
        if (cropMenu != null) cropMenu.IsChecked = effects.Crop != null;
    }

    private void ToggleCrop()
    {
        if (IsLive || !EnsureCardPixels()) return;
        if (effects.Crop != null) { ChangeCrop(null,true); return; }
        var full = CurrentArea();
        var center = new PixelPoint(full.Width/2,full.Height/2);
        var area = PictureBounds();
        if (hover is { } p && area.Contains(p))
            center = RegionPicker.ToPixels(area,SnapshotSize,p,p).Position;
        double physicalZoom = zoom * RenderScaling;
        int w = Math.Clamp((int)(160/physicalZoom),1,full.Width);
        int h = Math.Clamp((int)(100/physicalZoom),1,full.Height);
        ChangeCrop(new PinCrop(Math.Clamp(center.X-w/2,0,full.Width-w),
            Math.Clamp(center.Y-h/2,0,full.Height-h),w,h),true);
    }

    private void ChangeCrop(PinCrop? region, bool anchor)
    {
        if (effects.Crop == region) return;
        try
        {
            var before = CurrentArea();
            var origin = Position;
            var scale = zoom*MacPointer.DesktopScale(RenderScaling);
            SetEffects(effects with { Crop = region });
            if (anchor)
            {
                var after = CurrentArea();
                ResizeTo(zoom);
                if (!locked && !DesktopCapture.UsesPortal)
                {
                    Position = new PixelPoint(origin.X+(int)Math.Round((after.X-before.X)*scale),
                        origin.Y+(int)Math.Round((after.Y-before.Y)*scale));
                    CheckWorkArea(0);
                }
            }
            ScheduleSave();
        }
        catch (Exception error) { report("裁剪失败。" + error.Message); }
    }

    private void CancelCrop()
    {
        if (cropping is not { } drag) return;
        cropping = null;
        selection!.IsVisible = false;
        if (drag.Pan) ChangeCrop(drag.Initial,false);
        else suppressContext = true;
        drag.Pointer.Capture(null);
    }

    private void Pan(Drag drag,Point point)
    {
        var area = PictureBounds();
        if (area.Width<=0 || area.Height<=0) return;
        var full = effects.Oriented(bitmap!.PixelSize);
        var c = drag.Initial;
        // As in 1.0.1 only moving a complete source pixel pans the crop.
        // Snap only floating-point noise at integral boundaries after a DPI
        // conversion (e.g. 19.999999999999996); leave subpixel motion intact.
        int dx = (int)Math.Round((point.X-drag.Start.X)*c.Width/area.Width,8);
        int dy = (int)Math.Round((point.Y-drag.Start.Y)*c.Height/area.Height,8);
        ChangeCrop(c with { X = Math.Clamp(c.X-dx,0,full.Width-c.Width),
                            Y = Math.Clamp(c.Y-dy,0,full.Height-c.Height) },false);
    }

    private Control WithCrop(Image image,List<MenuItem> menu)
    {
        cropMenu = new MenuItem { Header="缩略图模式", ToggleType=MenuItemToggleType.CheckBox,
            InputGesture = new KeyGesture(Key.R) };
        UpdateCropMenu();
        cropMenu.Click += (_,_) => ToggleCrop();
        selection = new Border { BorderThickness = new Thickness(2), BorderBrush = Brush.Parse("#58FFCE"),
            Background = Brush.Parse("#44258F81"), IsVisible = false, IsHitTestVisible = false };
        var layer = new Canvas { IsHitTestVisible = false, Children = { selection } };
        var host = new Grid { Background = Brushes.Transparent, Children = { image, layer } };
        if (original == null) AddInk(host,menu);
        host.PointerExited += (_,_) => hover = null;
        host.PointerPressed += (_,e) => {
            if (Editing || IsLive || cropping != null) return;
            suppressContext = false;
            var point = e.GetCurrentPoint(host);
            hover = point.Position;
            bool shift = point.Properties.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (shift && e.ClickCount==2) { ToggleCrop(); e.Handled = true; return; }
            bool pan = shift && effects.Crop != null && !locked;
            if (!pan && !point.Properties.IsRightButtonPressed || !EnsureCardPixels()) return;
            cropping = new Drag(e.Pointer,point.Position,CurrentArea(),pan);
            e.Pointer.Capture(host);
            e.Handled = true;
        };
        host.PointerMoved += (_,e) => {
            var point = e.GetPosition(host);
            hover = point;
            if (cropping is not { } drag || drag.Pointer!=e.Pointer) return;
            if (drag.Pan) { Pan(drag,point); return; }
            var rect = new Rect(drag.Start,point).Normalize().Intersect(PictureBounds());
            selection.IsVisible = rect.Width>=4 && rect.Height>=4;
            if (!selection.IsVisible) return;
            Canvas.SetLeft(selection,rect.X);
            Canvas.SetTop(selection,rect.Y);
            selection.Width = rect.Width;
            selection.Height = rect.Height;
        };
        host.PointerCaptureLost += (_,e) => { if (e.Pointer.Captured != host) CancelCrop(); };
        // Commit a drag before ContextMenu handles the right-button release.
        host.AddHandler(PointerReleasedEvent, (_,e) => {
            if (cropping is not { } drag || drag.Pointer!=e.Pointer) return;
            cropping = null;
            selection.IsVisible = false;
            var point = e.GetPosition(host);
            var area = PictureBounds();
            var rect = new Rect(drag.Start,point).Normalize().Intersect(area);
            e.Pointer.Capture(null);
            if (drag.Pan) Pan(drag,point);
            else
            {
                if (rect.Width<4 || rect.Height<4) return;
                suppressContext = true;
                var r = RegionPicker.ToPixels(area,SnapshotSize,drag.Start,point);
                if (r.Width>0 && r.Height>0)
                    ChangeCrop(new PinCrop(drag.Initial.X+r.X,drag.Initial.Y+r.Y,r.Width,r.Height),true);
            }
            SaveLayout();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo:true);
        host.ContextRequested += (sender,e) => {
            if (suppressContext && e.TryGetPosition(this,out _)) e.Handled = true;
        };
        return host;
    }
}
