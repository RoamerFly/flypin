using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

internal static class TableGrid
{
    // Prefer ruled cells; an unruled grid needs both separate text rows and page-wide column gutters.
    public static string Locate(Bitmap b)
    {
        var xs = new int[b.Width];
        var ys = new int[b.Height];
        var rect = new Rectangle(Point.Empty, b.Size);
        var bits = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[b.Width * 4];
            for (int y = 0; y < b.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                for (int x = 0; x < b.Width; x++)
                {
                    int i = 4 * x;
                    if (row[i] + row[i + 1] + row[i + 2] < 480)
                    {
                        xs[x]++;
                        ys[y]++;
                    }
                }
            }
        }
        finally
        {
            b.UnlockBits(bits);
        }
        var cols = Lines(xs, b.Height);
        var rows = Lines(ys, b.Width);
        int inset = 4, trim = 7;
        if (cols.Count == 0 && rows.Count == 0)
        {
            var bands = InkBands(ys, 5);
            if (bands.Count < 2) throw UnclearTable();
            var heights = bands.Select(band => band.End - band.Start).OrderBy(h => h).ToArray();
            int typical = heights[heights.Length / 2];
            var columns = InkBands(xs, Math.Max(12, (int)Math.Ceiling(typical * 1.15)));
            if (columns.Count < 2 || bands.Any(band => band.End - band.Start < typical / 3)) throw UnclearTable();
            rows = Divisions(bands, b.Height);
            cols = Divisions(columns, b.Width);
            inset = trim = 0;
        }
        if (cols.Count < 2 || rows.Count < 2) throw UnclearTable();
        if ((long)(cols.Count - 1) * (rows.Count - 1) > 180)
            throw new InvalidDataException("请将表格分为每次不超过 180 个单元格的选区。");
        var grid = new List<string>();
        bits = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var scan = new byte[b.Width * 4];
            for (int y = 1; y < rows.Count; y++)
            {
                var cells = new List<string>();
                for (int x = 1; x < cols.Count; x++)
                {
                    var cell = new Rectangle(cols[x-1]+inset,rows[y-1]+inset,cols[x]-cols[x-1]-trim,rows[y]-rows[y-1]-trim);
                    if (cell.Width < 4 || cell.Height < 4) throw new InvalidDataException("单元格过小，请放大原图。");
                    cells.Add(CellHasInk(bits,cell,scan) ?
                        string.Format("[{0},{1},{2},{3}]",cell.X,cell.Y,cell.Width,cell.Height) : "null");
                }
                grid.Add("[" + string.Join(",", cells) + "]");
            }
        }
        finally { b.UnlockBits(bits); }
        return "[" + string.Join(",", grid) + "]";
    }
    static bool CellHasInk(BitmapData bits, Rectangle cell, byte[] scan)
    {
        for (int y = cell.Top; y < cell.Bottom; y++)
        {
            Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride+cell.Left*4),scan,0,cell.Width*4);
            for(int i=0; i<cell.Width*4; i+=4)
                if(scan[i]+scan[i+1]+scan[i+2]<480) return true;
        }
        return false;
    }
    struct Band { internal int Start, End; }
    static List<Band> InkBands(int[] counts, int minimumGap)
    {
        var bands = new List<Band>();
        int first = -1, last = -1;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0) continue;
            if (first >= 0 && i - last - 1 >= minimumGap)
            {
                bands.Add(new Band { Start = first, End = last + 1 });
                first = -1;
            }
            if (first < 0) first = i;
            last = i;
        }
        if (first >= 0) bands.Add(new Band { Start = first, End = last + 1 });
        return bands;
    }
    static List<int> Divisions(List<Band> bands, int length)
    {
        var result = new List<int> { Math.Max(0, bands[0].Start - 5) };
        for (int i = 1; i < bands.Count; i++) result.Add((bands[i-1].End + bands[i].Start) / 2);
        result.Add(Math.Min(length, bands[bands.Count-1].End + 5));
        return result;
    }
    static InvalidDataException UnclearTable()
    {
        return new InvalidDataException("请框住完整表格。无格线表格需要至少两行两列，行列间有清晰留白。");
    }
    static List<int> Lines(int[] counts, int span)
    {
        var lines = new List<int>();
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] < span * .68)
                continue;
            int start = i;
            while (i + 1 < counts.Length && counts[i + 1] >= span * .68)
                i++;
            lines.Add((start + i) / 2);
        }
        return lines;
    }
    public static void Save(string path, string tsv)
    {
        SaveCells(path,tsv.Replace("\r", "").Split('\n').Select(row => row.Split('\t')).ToArray());
    }
    internal static void SaveCells(string path, string[][] rows)
    {
        bool csv = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);
        if (csv)
        {
            var data = rows.Select(
                row => string.Join(",", row.Select(s => "\"" + s.Replace("\"", "\"\"") + "\"")));
            File.WriteAllLines(path, data, new UTF8Encoding(true));
            return;
        }
        using (var buffer = new MemoryStream())
        {
            using (var z = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
                             rels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
                             pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
                Entry(z, "[Content_Types].xml",
                      "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default " +
                      "Extension=\"rels\" " +
                      "ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override " +
                      "PartName=\"/xl/workbook.xml\" " +
                      "ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/" +
                      "><Override PartName=\"/xl/worksheets/sheet1.xml\" " +
                      "ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></" +
                      "Types>");
                Entry(z, "_rels/.rels",
                      "<Relationships xmlns=\"" + pkg + "\"><Relationship Id=\"r1\" Type=\"" + rels +
                          "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                Entry(z, "xl/workbook.xml",
                      "<workbook xmlns=\"" + ns + "\" xmlns:r=\"" + rels +
                          "\"><sheets><sheet name=\"识别结果\" sheetId=\"1\" r:id=\"r1\"/></sheets></workbook>");
                Entry(z, "xl/_rels/workbook.xml.rels",
                      "<Relationships xmlns=\"" + pkg + "\"><Relationship Id=\"r1\" Type=\"" + rels +
                          "/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
                var sheet = new StringBuilder("<worksheet xmlns=\"" + ns + "\"><sheetData>");
                for (int y = 0; y < rows.Length; y++)
                {
                    sheet.Append("<row r=\"").Append(y + 1).Append("\">");
                    int x = 0;
                    foreach (var s in rows[y])
                    {
                        string col = "";
                        for (int n = ++x; n > 0; n = (n - 1) / 26)
                            col = (char)('A' + (n - 1) % 26) + col;
                        sheet.Append("<c r=\"")
                            .Append(col)
                            .Append(y + 1)
                            .Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                            .Append(SecurityElement.Escape(s))
                            .Append("</t></is></c>");
                    }
                    sheet.Append("</row>");
                }
                Entry(z, "xl/worksheets/sheet1.xml", sheet.Append("</sheetData></worksheet>").ToString());
            }
            File.WriteAllBytes(path, buffer.ToArray());
        }
    }
    static void Entry(ZipArchive z, string key, string content)
    {
        using (var w = new StreamWriter(z.CreateEntry(key).Open(), new UTF8Encoding(false))) w.Write(content);
    }
}
