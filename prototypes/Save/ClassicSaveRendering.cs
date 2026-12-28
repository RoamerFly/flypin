using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static void CheckSaveSize(int width,int height,string extension)
    {
        int longest = Math.Max(width,height);
        if (width < 1 || height < 1 || longest > SaveEdgeLimit || (long)width*height > 100_000_000)
            throw new ArgumentException("输出尺寸过大，请缩小到一亿像素以内，单边不超过 100000 像素。");
        if (extension == ".jpg" && longest > 65500)
            throw new ArgumentException("JPEG 单边最多 65500 像素，请缩小图片或改用 PNG。");
        if (extension == ".gif" && longest > ushort.MaxValue)
            throw new ArgumentException("GIF 单边最多 65535 像素，请缩小图片或改用 PNG。");
    }

    // The classic preview follows the edited source. Output dimensions and
    // quality change the encoded data without stretching the crop canvas.
    private static Bitmap SavePreview(SKBitmap source, PreviewSpec spec)
    {
        int width = spec.Rotation % 2 == 0 ? source.Width : source.Height;
        int height = spec.Rotation % 2 == 0 ? source.Height : source.Width;
        double scale = Math.Min(1,4096d/Math.Max(width,height));
        var view = spec with {
            Width = Math.Max(1,(int)Math.Round(width*scale)), Height = Math.Max(1,(int)Math.Round(height*scale)),
            Extension = "", Unscaled = scale == 1
        };
        return BeforeCompression(source,view);
    }

    private static byte[] SingleImagePdf(SKBitmap image)
    {
        using var stream = new MemoryStream();
        using var document = SKDocument.CreatePdf(stream) ?? throw new IOException("无法创建 PDF。");
        using (var page = document.BeginPage(image.Width,image.Height))
        {
            page.Clear(SKColors.White);
            page.DrawBitmap(image,0,0);
            document.EndPage();
        }
        document.Close();
        return stream.ToArray();
    }
}
