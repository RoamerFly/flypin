using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

// PDF uses the same Flate predictor as 24-bit RGB PNG. Reuse its compressed scanlines.
internal static class ImagePdf
{
    static void Text(Stream file, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        file.Write(bytes, 0, bytes.Length);
    }

    public static void Save(string path, Bitmap image)
    {
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target), ".flypin-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            using (var png = new MemoryStream()) using (var pixels = new MemoryStream())
            {
                using (var rgb = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(rgb))
                    {
                        g.Clear(Color.White);
                        g.DrawImageUnscaled(image, 0, 0);
                    }
                    rgb.Save(png, ImageFormat.Png);
                }
                byte[] source = png.GetBuffer();
                if (source[24] != 8 || source[25] != 2)
                    throw new InvalidDataException("图片编码格式异常。");
                for (int p = 8; p + 12 <= png.Length;)
                {
                    int length = (source[p] << 24) | (source[p + 1] << 16) | (source[p + 2] << 8) | source[p + 3];
                    if (length < 0 || (long)p + length + 12 > png.Length)
                        throw new InvalidDataException("图片数据损坏。");
                    if (Encoding.ASCII.GetString(source, p + 4, 4) == "IDAT")
                        pixels.Write(source, p + 8, length);
                    p += length + 12;
                }
                using (var pdf = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    var offsets = new List<long>();
                    Action<int> obj = n =>
                    {
                        offsets.Add(pdf.Position);
                        Text(pdf, n + " 0 obj\n");
                    };
                    // Keep the page within the PDF page-size limit, retaining all original pixels.
                    double scale = Math.Min(0.75, 14400.0 / Math.Max(image.Width, image.Height));
                    string dimensions = (image.Width * scale).ToString("0.#####", CultureInfo.InvariantCulture) + " " +
                                        (image.Height * scale).ToString("0.#####", CultureInfo.InvariantCulture);
                    Text(pdf, "%PDF-1.4\n");
                    obj(1);
                    Text(pdf, "<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                    obj(2);
                    Text(pdf, "<< /Type /Pages /Count 1 /Kids [3 0 R] >>\nendobj\n");
                    obj(3);
                    Text(pdf, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + dimensions +
                                  "] /Resources << /XObject << /Image 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
                    obj(4);
                    Text(pdf, "<< /Type /XObject /Subtype /Image /Width " + image.Width + " /Height " + image.Height +
                                  (" /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /DecodeParms << " +
                                   "/Predictor 15 /Colors 3 /BitsPerComponent 8 /Columns ") +
                                  image.Width + " >> /Length " + pixels.Length + " >>\nstream\n");
                    pixels.Position = 0;
                    pixels.CopyTo(pdf);
                    Text(pdf, "\nendstream\nendobj\n");
                    var axes = dimensions.Split(' ');
                    string content = "q " + axes[0] + " 0 0 " + axes[1] + " 0 0 cm /Image Do Q\n";
                    obj(5);
                    Text(pdf, "<< /Length " + content.Length + " >>\nstream\n" + content + "endstream\nendobj\n");
                    long xref = pdf.Position;
                    Text(pdf, "xref\n0 6\n0000000000 65535 f \n");
                    foreach (long offset in offsets)
                        Text(pdf, offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
                    Text(pdf, "trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                }
            }
            if (File.Exists(target))
                File.Replace(temp, target, null);
            else
                File.Move(temp, target);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
