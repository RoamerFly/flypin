using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace FlyPin.Desktop;

// AuroraWindow.Sky from 1.0.1 uses a cover crop anchored on the northern lights.
public sealed class AuroraSky : Control
{
    private static readonly Lazy<Bitmap?> Picture = new(() =>
    {
        using var resource = typeof(AuroraSky).Assembly.GetManifestResourceStream("FlyPin.Night.jpg");
        return resource == null ? null : new Bitmap(resource);
    });
    private static readonly LinearGradientBrush Day = new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#F5F3F8F6"), 0), new GradientStop(Color.Parse("#D2EAF4EF"), 1)]
    };

    public AuroraSky()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width <= 0 || box.Height <= 0 || Picture.Value is not { } image) return;
        var size = image.Size;
        double scale = Math.Max(box.Width / size.Width, box.Height / size.Height);
        double width = box.Width / scale, height = box.Height / scale;
        double top = Math.Clamp(size.Height * 0.29 - height / 2, 0, Math.Max(0, size.Height - height));
        context.DrawImage(image, new Rect((size.Width - width) / 2, top, width, height), box);
        if (ActualThemeVariant != ThemeVariant.Dark) context.FillRectangle(Day, box);
    }
}
