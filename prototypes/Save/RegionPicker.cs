using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

// Keep the source fixed while the user selects. Account for letterboxing on a
// monitor whose aspect ratio differs from the desktop image supplied by a portal.
internal sealed class RegionPicker : Control
{
    private readonly Bitmap image;
    private string switches = "";
    private Point? anchor;
    private Point cursor;
    private readonly Action<PixelRect> confirm;
    private readonly IBrush shade = new SolidColorBrush(Color.FromArgb(110, 0, 12, 22));
    private readonly Pen border = new(new SolidColorBrush(Color.Parse("#50F5CD")), 2);

    private RegionPicker(Bitmap image, Action<PixelRect> confirm)
    {
        this.image = image;
        this.confirm = confirm;
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    private Rect ContentRect()
    {
        double scale = Math.Min(Bounds.Width / image.PixelSize.Width, Bounds.Height / image.PixelSize.Height);
        var size = new Size(image.PixelSize.Width * scale, image.PixelSize.Height * scale);
        return new Rect((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2, size.Width, size.Height);
    }

    internal static PixelRect ToPixels(Rect content, PixelSize size, Point first, Point last)
    {
        if (content.Width <= 0 || content.Height <= 0) return default;
        int X(double x) => Math.Clamp((int)Math.Round((x - content.X) * size.Width / content.Width), 0, size.Width);
        int Y(double y) => Math.Clamp((int)Math.Round((y - content.Y) * size.Height / content.Height), 0, size.Height);
        int a = X(first.X), b = X(last.X), c = Y(first.Y), d = Y(last.Y);
        return new PixelRect(Math.Min(a,b), Math.Min(c,d), Math.Abs(a-b), Math.Abs(c-d));
    }

    public override void Render(DrawingContext context)
    {
        var area = ContentRect();
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        context.DrawImage(image, area);
        context.FillRectangle(shade, area);
        string hint = "拖动选择区域   ·   Enter 使用整张   ·   Esc 取消" + switches;
        if (anchor.HasValue)
        {
            var box = new Rect(anchor.Value, cursor).Normalize().Intersect(area);
            var pixels = ToPixels(area, image.PixelSize, anchor.Value, cursor);
            if (box.Width > 0 && box.Height > 0)
            {
                using (context.PushClip(box)) context.DrawImage(image, area);
                context.DrawRectangle(null, border, box);
                hint = $"{pixels.Width} × {pixels.Height} px";
            }
        }
        var label = new FormattedText(hint, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 15, Brushes.White);
        var labelBox = new Rect((Bounds.Width - label.Width) / 2 - 16, 22, label.Width + 32, label.Height + 16);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#E419302E")), null, labelBox, 8, 8);
        context.DrawText(label, new Point(labelBox.X + 16, labelBox.Y + 8));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        cursor = e.GetPosition(this);
        if (!ContentRect().Contains(cursor)) return;
        anchor = cursor;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (anchor == null) return;
        cursor = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!anchor.HasValue || e.InitialPressMouseButton != MouseButton.Left) return;
        var box = ToPixels(ContentRect(), image.PixelSize, anchor.Value, e.GetPosition(this));
        anchor = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
        if (box.Width >= 2 && box.Height >= 2) confirm(box);
    }

    internal static async Task<PixelRect?> Select(SKBitmap frame, PixelRect display,
        Action<int>? switchScreen = null, bool allowCombined = false, bool combined = false, CancellationToken revoked = default)
    {
        var origin = display.Position;
        bool manual = OperatingSystem.IsMacOS() || switchScreen != null;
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
        // Some X11 sessions have no window manager to honor the fullscreen hint.
        if (manual || OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
        {
            host.WindowStartupLocation = WindowStartupLocation.Manual;
            var scale = host.Screens.ScreenFromPoint(origin)?.Scaling ?? 1;
            host.Width = display.Width / scale;
            host.Height = display.Height / scale;
        }
        var done = new TaskCompletionSource<PixelRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
        PixelRect? result = null;
        void Accept(PixelRect rect) { result = rect; host.Close(); }
        var picker = new RegionPicker(image, Accept) { Focusable = true };
        if (switchScreen != null)
        {
            picker.switches = "   ·   Tab 切屏";
            if (allowCombined) picker.switches += combined ? "   ·   A 返回单屏" : "   ·   A 全部屏幕";
            host.AddHandler(InputElement.KeyDownEvent, (_, e) => {
                if (picker.anchor != null || (e.Key != Key.Tab && !(allowCombined && e.Key == Key.A))) return;
                e.Handled = true;
                switchScreen(e.Key == Key.A ? 0 : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                host.Close();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        host.Content = picker;
        host.Closed += (_, _) => done.TrySetResult(result);
        host.KeyDown += (_, e) => {
            if (e.Key == Key.Escape) host.Close();
            else if (e.Key == Key.Enter) Accept(new PixelRect(0, 0, frame.Width, frame.Height));
        };
        void Fit()
        {
            if (!host.IsVisible || OperatingSystem.IsMacOS() || !manual) return;
            host.Position = origin;
            host.Width = display.Width / host.RenderScaling;
            host.Height = display.Height / host.RenderScaling;
        }
        host.ScalingChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Fit);
        host.Show();
        if (OperatingSystem.IsMacOS()) MacPointer.CoverDisplay(host, display);
        else if (manual) Avalonia.Threading.Dispatcher.UIThread.Post(Fit);
        host.Activate();
        picker.Focus();
        using var registration = revoked.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (host.IsVisible) host.Close();
        }));
        return await done.Task;
    }
}
