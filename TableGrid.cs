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
    // Locate full, dark rules. Partial lines and plain aligned prose should not silently create cells.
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
        if (cols.Count < 2 || rows.Count < 2)
            throw new InvalidDataException("请贴近完整表格边缘框选，需要清晰的横线与竖线。");
        if ((long)(cols.Count - 1) * (rows.Count - 1) > 180)
            throw new InvalidDataException("请将表格分为每次不超过 180 个单元格的选区。");
        var grid = new List<string>();
        for (int y = 1; y < rows.Count; y++)
        {
            var cells = new List<string>();
            for (int x = 1; x < cols.Count; x++)
            {
                int w = cols[x] - cols[x - 1] - 7, h = rows[y] - rows[y - 1] - 7;
                if (w < 4 || h < 4)
                    throw new InvalidDataException("单元格过小，请放大原图。");
                cells.Add(string.Format("[{0},{1},{2},{3}]", cols[x - 1] + 4, rows[y - 1] + 4, w, h));
            }
            grid.Add("[" + string.Join(",", cells) + "]");
        }
        return "[" + string.Join(",", grid) + "]";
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
        var rows = tsv.Replace("\r", "").Split('\n');
        bool csv = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);
        if (csv)
        {
            var data = rows.Select(
                row => string.Join(",", row.Split('\t').Select(s => "\"" + s.Replace("\"", "\"\"") + "\"")));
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
                    foreach (var s in rows[y].Split('\t'))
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
