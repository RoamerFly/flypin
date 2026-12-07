using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Serialization;

public partial class Mark
{
    public string Kind, Text;
    public Point A, B;
    public Point[] Stroke;
    public int BlockSize = 12;
    public bool CustomFill;
    public int ColorArgb = Color.FromArgb(216, 74, 47).ToArgb(), Width;
    public float TextSize = 16.603f;
}
public class ReviewInfo
{
    public Anchor Anchor;
    public string Note = "";
    public DateTime Captured, Repeated;
    public List<Mark> Marks = new List<Mark>();
}
public partial class Review : IDisposable
{
    internal bool PendingArchive;
    public Bitmap Before, After;
    public ReviewInfo Info = new ReviewInfo();
    public List<Rectangle> Changes = new List<Rectangle>();

    public void Dispose()
    {
        if (Before != null)
            Before.Dispose();
        if (After != null)
            After.Dispose();
    }
    public void Compare()
    {
        Changes.Clear();
        if (After == null)
            return;
        if (After.Size != Before.Size)
            throw new InvalidDataException("复拍图尺寸不一致。");
        const int tile = 20;
        var rect = new Rectangle(Point.Empty, Before.Size);
        int columns = (rect.Width + tile - 1) / tile;
        var hits = new int[(rect.Height + tile - 1) / tile, columns];
        var da = Before.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var db = After.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var a = new byte[rect.Width * 4];
                var b = new byte[a.Length];
                var ignore = new List<Rectangle>();
                foreach (var m in Info.Marks)
                    if (m.Kind == "ignore")
                        ignore.Add(Desktop.Between(m.A, m.B));
                for (int y = 0; y < rect.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(da.Scan0, y * da.Stride), a, 0, a.Length);
                    Marshal.Copy(IntPtr.Add(db.Scan0, y * db.Stride), b, 0, b.Length);
                    for (int x = 0, i = 0; x < rect.Width; x++, i += 4)
                    {
                        if (Math.Max(Math.Abs(a[i] - b[i]),
                                     Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2]))) < 20)
                            continue;
                        bool skip = false;
                        foreach (var mask in ignore)
                            if (mask.Contains(x, y))
                            {
                                skip = true;
                                break;
                            }
                        if (!skip)
                            hits[y / tile, x / tile]++;
                    }
                }
            }
            finally
            {
                After.UnlockBits(db);
            }
        }
        finally
        {
            Before.UnlockBits(da);
        }
        for (int row = 0; row < hits.GetLength(0); row++)
        {
            int x = 0;
            while (x < columns)
            {
                if (hits[row, x] < 3)
                {
                    x++;
                    continue;
                }
                int first = x++;
                while (x < columns && hits[row, x] >= 3)
                    x++;
                Changes.Add(
                    Rectangle.Intersect(rect, new Rectangle(first * tile, row * tile, (x - first) * tile, tile)));
            }
        }
    }
    public void DrawMarks(Graphics g, Bitmap source = null, Mark replaced = null, Mark preview = null, Rectangle? sampleBounds = null)
    {
        DrawMarkPreview(g,source,replaced,preview,sampleBounds,false);
    }
    internal void DrawSource(Graphics g, Bitmap source, Rectangle target, Mark selected = null,
                             Mark preview = null, bool copyPreview = false)
    {
        if ((preview == null || preview.Kind != "spotlight") && !Info.Marks.Exists(mark => mark.Kind == "spotlight"))
        {
            DrawImage(g,source,target);
            return;
        }
        var image = new Rectangle(Point.Empty, source.Size);
        using (var holes = new Region())
        {
            holes.MakeEmpty();
            bool dim = false;
            foreach (var mark in Info.Marks)
                dim |= AddSpotlight(holes, !copyPreview && mark == selected && preview != null ? preview : mark);
            if (copyPreview && preview != null) dim |= AddSpotlight(holes, preview);
            if (!dim)
            {
                DrawImage(g,source,target);
                return;
            }
            using (var transform = new Matrix(image, new[] { target.Location,
                new Point(target.Right, target.Top), new Point(target.Left, target.Bottom) }))
                holes.Transform(transform);
            var state = g.Save();
            try
            {
                g.IntersectClip(holes);
                DrawImage(g,source,target);
            }
            finally { g.Restore(state); }
            state = g.Save();
            try
            {
                g.ExcludeClip(holes);
                using (var dark = new ImageAttributes())
                {
                    dark.SetColorMatrix(new ColorMatrix { Matrix00 = .42f, Matrix11 = .42f, Matrix22 = .42f });
                    dark.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(source, target, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, dark);
                }
            }
            finally { g.Restore(state); }
        }
    }
    static void DrawImage(Graphics g, Bitmap source, Rectangle target)
    {
        if (target.Size == source.Size) g.DrawImageUnscaled(source, target.Location);
        else g.DrawImage(source, target);
    }
    static bool AddSpotlight(Region holes, Mark mark)
    {
        if (mark.Kind != "spotlight") return false;
        var rect = Desktop.Between(mark.A, mark.B);
        if (rect.Width < 1 || rect.Height < 1) return false;
        holes.Union(rect);
        return true;
    }
    internal void DrawMarkPreview(Graphics g, Bitmap source, Mark replaced, Mark preview, Rectangle? sampleBounds,
                                  bool copyPreview)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int count = Info.Marks.Count;
        bool extra = copyPreview && preview != null;
        for (int i=0; i<count+(extra ? 1 : 0); i++)
        {
            var m = i==count ? preview : Info.Marks[i];
            if (!extra && m==replaced && preview!=null) m=preview;
            if (m.Kind == "spotlight") continue;
            var r = Desktop.Between(m.A, m.B);
            var ink = Color.FromArgb(m.ColorArgb);
            using (var pen = new Pen(m.Kind == "ignore" ? Color.SteelBlue : ink,
                                     m.Width > 0 ? m.Width : (m.Kind == "arrow" ? 8 : 5)))
            {
                if (m.Kind == "ellipse")
                    g.DrawEllipse(pen, r);
                else if (m.Kind == "pen" && m.Stroke != null && m.Stroke.Length == 1)
                {
                    using (var dot = new SolidBrush(ink))
                        g.FillEllipse(dot,m.A.X-pen.Width/2,m.A.Y-pen.Width/2,pen.Width,pen.Width);
                }
                else if ((m.Kind == "pen" || m.Kind == "polyline") && m.Stroke != null && m.Stroke.Length > 1)
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, m.Stroke);
                }
                else if (m.Kind == "highlight" || m.Kind == "cover")
                {
                    using (var brush =
                               new SolidBrush(m.Kind == "cover" ? (m.CustomFill ? Color.FromArgb(255,ink) : Color.Black)
                                   : Color.FromArgb(94,m.CustomFill ? ink : Color.FromArgb(85,255,127))))
                        g.FillRectangle(brush, r);
                }
                else if (m.Kind == "mosaic")
                {
                    var src = source ?? Before;
                    var bounds = sampleBounds ?? new Rectangle(Point.Empty,src.Size);
                    var visible = Rectangle.Intersect(bounds,r);
                    if (visible.IsEmpty || visible.Width == 0 || visible.Height == 0) continue;
                    int block = Math.Max(2, Math.Min(128, m.BlockSize));
                    int firstY = r.Top + (visible.Top-r.Top)/block*block;
                    int firstX = r.Left + (visible.Left-r.Left)/block*block;
                    for (int y = firstY; y < visible.Bottom; y += block)
                        for (int x = firstX; x < visible.Right; x += block)
                        {
                            var b = Rectangle.Intersect(r, new Rectangle(x, y, block, block));
                            using (var brush =
                                       new SolidBrush(src.GetPixel(Math.Max(bounds.Left,Math.Min(bounds.Right-1, b.X + b.Width / 2)),
                                                                   Math.Max(bounds.Top,Math.Min(bounds.Bottom-1, b.Y + b.Height / 2)))))
                                g.FillRectangle(brush, b);
                        }
                }
                else if (m.Kind == "number")
                {
                    var disk = new Rectangle(m.A.X - 14, m.A.Y - 14, 28, 28);
                    using (var brush = new SolidBrush(ink)) g.FillEllipse(brush, disk);
                    using (var font = new Font("Segoe UI", 14, FontStyle.Bold, GraphicsUnit.Pixel)) using (
                        var align = new StringFormat { Alignment = StringAlignment.Center,
                                                       LineAlignment = StringAlignment.Center })
                        g.DrawString(m.Text, font, Brushes.White, disk, align);
                }
                else if (m.Kind == "arrow")
                {
                    pen.EndCap = LineCap.ArrowAnchor;
                    g.DrawLine(pen, m.A, m.B);
                }
                else if (m.Kind == "text")
                {
                    using (var f = new Font("Microsoft YaHei UI", m.TextSize, GraphicsUnit.Pixel)) using (
                        var brush = new SolidBrush(ink)) g.DrawString(m.Text, f, brush, m.A);
                }
                else
                {
                    if (m.Kind == "ignore")
                        pen.DashStyle = DashStyle.Dash;
                    g.DrawRectangle(pen, r);
                }
            }
        }
    }
    public void DrawChanges(Graphics g)
    {
        using (var fill = new SolidBrush(Color.FromArgb(55, 255, 174, 0))) using (var pen =
                                                                                      new Pen(Color.DarkOrange, 1))
        {
            foreach (var r in Changes)
            {
                g.FillRectangle(fill, r);
                g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
        }
    }
    public Bitmap Image(bool latest)
    {
        var source = latest && After != null ? After : Before;
        bool spotlight = Info.Marks.Exists(mark => mark.Kind == "spotlight");
        var img = spotlight ? new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb) : new Bitmap(source);
        using (var g = Graphics.FromImage(img))
        {
            if (spotlight) DrawSource(g,source,new Rectangle(Point.Empty,source.Size));
            if (latest && After != null)
                DrawChanges(g);
            DrawMarks(g, source);
        }
        return img;
    }
    public string Description()
    {
        return string.Format("{0}  ·  {1} × {2} px\r\n基准 {3:g}{4}\r\n{5}", After == null ? "截图反馈" : "前后对照",
                             Before.Width, Before.Height, Info.Captured,
                             After == null ? ""
                                           : "  /  复拍 " + Info.Repeated.ToString("g") + "  /  " +
                                                 (Changes.Count == 0 ? "未检出显著差异" : "橙色区域发生变化"),
                             Info.Note);
    }
    public Bitmap Sheet()
    {
        if (After == null)
            return Image(false);
        // Scale only large exports. The original captures stay at native resolution.
        float scale = Math.Min(1f, Math.Min(1900f / Before.Width, 2000f / Before.Height));
        int w = Math.Max(1, (int)(scale * Before.Width)), h = Math.Max(1, (int)(scale * Before.Height));
        int width = Math.Max(420, w * 2 + 36);
        using (var f = new Font("Microsoft YaHei UI", 11))
        {
            var caption = Description();
            int textH = TextRenderer
                            .MeasureText(caption, f, new Size(width - 24, 0),
                                         TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix)
                            .Height;
            var result = new Bitmap(width, h + 62 + textH);
            using (var g = Graphics.FromImage(result)) using (var a = Image(false)) using (var b = Image(true))
            {
                g.Clear(Color.White);
                g.DrawString("基准", f, Brushes.Black, 12, 5);
                g.DrawString("复拍", f, Brushes.Black, w + 24, 5);
                g.DrawImage(a, new Rectangle(12, 32, w, h));
                g.DrawImage(b, new Rectangle(w + 24, 32, w, h));
                TextRenderer.DrawText(g, caption, f, new Rectangle(12, h + 42, width - 24, textH + 8), Color.Black,
                                      TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            return result;
        }
    }
    public DataObject Feedback(int format = 0)
    {
        var data = new DataObject();
        if (format != 1)
            data.SetText(Description());
        if (format != 2)
            data.SetImage(Sheet());
        return data;
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = File.Create(tmp)) using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var s = zip.CreateEntry("review.xml").Open()) new XmlSerializer(typeof(ReviewInfo))
                    .Serialize(s, Info);
                WritePng(zip, "baseline.png", Before);
                if (After != null)
                    WritePng(zip, "retake.png", After);
            }
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
    static void WritePng(ZipArchive z, string name, Bitmap img)
    {
        // GDI+ seeks while encoding. A ZIP entry is forward-only and may pump STA paint
        // messages from its COM stream adapter while the displayed image is still locked.
        using (var png = new MemoryStream())
        {
            using (var snapshot = (Bitmap)img.Clone()) snapshot.Save(png, ImageFormat.Png);
            png.Position = 0;
            using (var entry = z.CreateEntry(name, CompressionLevel.NoCompression).Open()) png.CopyTo(entry);
        }
    }
    static Bitmap ReadPng(ZipArchive z, string name)
    {
        using (var s = z.GetEntry(name).Open()) using (var img = new Bitmap(s)) return new Bitmap(img);
    }
    public static Review Load(string path)
    {
        var r = new Review();
        try
        {
            using (var fs = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) using (var z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                using (var s = z.GetEntry("review.xml").Open()) r.Info =
                    (ReviewInfo) new XmlSerializer(typeof(ReviewInfo)).Deserialize(s);
                r.Before = ReadPng(z, "baseline.png");
                if (z.GetEntry("retake.png") != null)
                    r.After = ReadPng(z, "retake.png");
            }
            r.Compare();
            return r;
        }
        catch
        {
            r.Dispose();
            throw;
        }
    }
}
