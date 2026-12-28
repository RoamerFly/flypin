using FlyPin.Core;

namespace FlyPin.Desktop;

// Physical paper and hard margins in points in the selected orientation.
// 1.0.1 intersects the half-inch margins with the printable device clip.
internal readonly record struct PrintSheet(double Width, double Height, double Left = 0, double Top = 0,
    double Right = 0, double Bottom = 0)
{
    internal const double PointsPerMillimeter = 72 / 25.4;

    internal PrintPage Fit(int width, int height)
    {
        double x = Math.Max(PrintLayout.Margin, Left), y = Math.Max(PrintLayout.Margin, Top);
        double availableWidth = Width - x - Math.Max(PrintLayout.Margin, Right);
        double availableHeight = Height - y - Math.Max(PrintLayout.Margin, Bottom);
        if (width <= 0 || height <= 0 || !double.IsFinite(Width) || !double.IsFinite(Height) ||
            !double.IsFinite(availableWidth) || !double.IsFinite(availableHeight) ||
            availableWidth <= 0 || availableHeight <= 0)
            throw new IOException("可打印区域为空，请更换纸张或打印机。");
        double scale = Math.Min(availableWidth / width, availableHeight / height);
        double w = width * scale, h = height * scale;
        return new PrintPage(new PixelBox(0, 0, width, height), x + (availableWidth - w) / 2,
            y + (availableHeight - h) / 2, w, h);
    }
}
