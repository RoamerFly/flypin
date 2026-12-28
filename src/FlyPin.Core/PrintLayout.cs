namespace FlyPin.Core;

public enum PrintPaper { A4, Letter, A3 }

// Source coordinates are half-open image pixel intervals. Output coordinates
// are PDF points (1/72 inch), shared by preview, PDF and printer rasterization.
public readonly record struct PrintPage(PixelBox Source, double X, double Y, double Width, double Height);

public sealed class PrintLayout
{
    public const int Margin = 36;
    public PrintPaper Paper { get; }
    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<PrintPage> Pages { get; }

    public PrintLayout(int width, int height, PrintPaper paper, bool landscape, bool paginate)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("图片尺寸无效。");
        Paper = paper;
        var (w, h) = paper switch {
            PrintPaper.A4 => (595, 842),
            PrintPaper.Letter => (612, 792),
            PrintPaper.A3 => (842, 1191),
            _ => throw new ArgumentOutOfRangeException(nameof(paper))
        };
        Width = landscape ? h : w;
        Height = landscape ? w : h;
        int areaW = Width - Margin * 2, areaH = Height - Margin * 2;
        bool horizontal = (long)width * areaH > (long)height * areaW;
        int length = horizontal ? width : height;
        double sx = (double)areaW / width, sy = (double)areaH / height;
        double scale = paginate ? Math.Max(sx, sy) : Math.Min(sx, sy);
        long span = !paginate ? length : horizontal
            ? (long)areaW * height / areaH
            : (long)areaH * width / areaW;
        if (span < 1 || (length - 1) / span >= 500)
            throw new ArgumentException("图片过长，请选择单页适应或先裁剪图片。");
        int step = (int)Math.Min(length, span);
        var pages = new PrintPage[(length - 1) / step + 1];
        for (int page = 0; page < pages.Length; page++)
        {
            int start = page * step, size = Math.Min(step, length - start);
            var source = horizontal ? new PixelBox(start, 0, size, height) : new PixelBox(0, start, width, size);
            double pw = source.Width * scale, ph = source.Height * scale;
            double x = pages.Length > 1 && horizontal ? Margin : (Width - pw) / 2;
            double y = pages.Length > 1 && !horizontal ? Margin : (Height - ph) / 2;
            pages[page] = new PrintPage(source, x, y, pw, ph);
        }
        Pages = Array.AsReadOnly(pages);
    }
}
