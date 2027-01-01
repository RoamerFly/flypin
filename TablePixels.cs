using System.Drawing;
using System.Drawing.Imaging;

internal static partial class TableGrid
{
    internal static TableLayout Locate(Bitmap bitmap)
    {
        var area = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var bits = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { return Locate(area.Width, area.Height, bits.Scan0, bits.Stride); }
        finally { bitmap.UnlockBits(bits); }
    }
}
