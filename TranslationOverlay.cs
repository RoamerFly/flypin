using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;

internal sealed class TranslationResult
{
    internal readonly Size RequestSize;
    internal readonly TranslationRegion[] Regions;
    internal readonly bool Upright;
    internal string Text { get { return string.Join(Environment.NewLine + Environment.NewLine, Regions.Select(r => r.Text)); } }
    internal TranslationResult(Size requestSize, TranslationRegion[] regions, bool upright)
    {
        RequestSize = requestSize; Regions = regions; Upright = upright;
    }
}

internal sealed class TranslationRegion
{
    internal readonly string Text;
    internal readonly Rectangle Bounds;
    internal TranslationRegion(string text, string coordinates)
    {
        Text = text;
        var units = (coordinates ?? "").Split(',');
        var numbers = new int[4];
        if (units.Length != 4) return;
        for (int i = 0; i < numbers.Length; i++)
            if (!int.TryParse(units[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i])) return;
        if (numbers[2] > 0 && numbers[3] > 0)
            Bounds = new Rectangle(numbers[0], numbers[1], numbers[2], numbers[3]);
    }
}

internal static class TranslationOverlay
{
    internal static Bitmap Render(Bitmap original, TranslationResult response, out int regions)
    {
        regions = 0;
        if (!response.Upright) return null;
        var image = (original.PixelFormat & PixelFormat.Indexed) != 0 ? new Bitmap(original) : (Bitmap)original.Clone();
        try
        {
            using (var graphics = Graphics.FromImage(image))
            using (var textFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.LineLimit, LineAlignment = StringAlignment.Center })
            {
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                foreach (var region in response.Regions)
                {
                    var mapped = Scale(region.Bounds, response.RequestSize, original.Size);
                    if (mapped.Width < 8 || mapped.Height < 8) continue;
                    Color background = EdgeColor(original, mapped);
                    bool dark = background.GetBrightness() < .48f;
                    using (var fill = new SolidBrush(background))
                    {
                        graphics.FillRectangle(fill, mapped);
                        mapped.Inflate(-2,-1);
                        PaintText(graphics, region.Text, mapped, dark ? Brushes.White : Brushes.Black, textFormat);
                    }
                    regions++;
                }
            }
            if (regions > 0) return image;
        }
        catch { image.Dispose(); throw; }
        image.Dispose();
        return null;
    }

    static Rectangle Scale(Rectangle rect, Size from, Size to)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || from.Width == 0 || from.Height == 0) return Rectangle.Empty;
        int left = Math.Max(0, Math.Min(from.Width, rect.X)), top = Math.Max(0, Math.Min(from.Height, rect.Y));
        int right = (int)Math.Max(left, Math.Min(from.Width, (long)rect.X + rect.Width));
        int bottom = (int)Math.Max(top, Math.Min(from.Height, (long)rect.Y + rect.Height));
        return Rectangle.FromLTRB((int)((long)left*to.Width/from.Width), (int)((long)top*to.Height/from.Height),
            (int)Math.Ceiling((double)right*to.Width/from.Width), (int)Math.Ceiling((double)bottom*to.Height/from.Height));
    }
    static Color EdgeColor(Bitmap image, Rectangle box)
    {
        var samples = new List<Color>(4);
        if (box.Left > 0) samples.Add(image.GetPixel(box.Left - 1, box.Top + box.Height/2));
        if (box.Right < image.Width) samples.Add(image.GetPixel(box.Right, box.Top + box.Height/2));
        if (box.Top > 0) samples.Add(image.GetPixel(box.Left + box.Width/2, box.Top - 1));
        if (box.Bottom < image.Height) samples.Add(image.GetPixel(box.Left + box.Width/2, box.Bottom));
        var usable = samples.Where(c => c.A == 255).ToArray();
        return usable.Length == 0 ? Color.White : Color.FromArgb((int)usable.Average(c=>c.R),
            (int)usable.Average(c=>c.G), (int)usable.Average(c=>c.B));
    }
    static void PaintText(Graphics g, string value, Rectangle bounds, Brush ink, StringFormat format)
    {
        for (int size = Math.Min(54,bounds.Height); size >= 5; size--)
            using (var font = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                int fitted, lines;
                g.MeasureString(value, font, bounds.Size, format, out fitted, out lines);
                if (fitted < value.Length && size > 5) continue;
                g.DrawString(value, font, ink, bounds, format);
                break;
            }
    }
}
