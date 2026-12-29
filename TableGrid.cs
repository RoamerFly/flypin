using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

internal sealed class TableResult
{
    internal readonly string[][] Rows;
    internal readonly Rectangle[] Merges;
    internal TableResult(string[][] rows, Rectangle[] merges)
    {
        Rows = rows;
        Merges = merges;
    }
}

internal sealed class TableLayout
{
    internal readonly Rectangle?[][] Cells;
    internal readonly Rectangle[] Merges;
    internal TableLayout(Rectangle?[][] cells, Rectangle[] merges)
    {
        Cells = cells;
        Merges = merges;
    }
    internal string OcrBounds()
    {
        return "[" + string.Join(",", Cells.Select(row => "[" + string.Join(",", row.Select(cell =>
            cell.HasValue ? string.Format("[{0},{1},{2},{3}]", cell.Value.X, cell.Value.Y,
                                          cell.Value.Width, cell.Value.Height) : "null")) + "]")) + "]";
    }
}

internal static partial class TableGrid
{
    struct Band
    {
        internal int Start, End;
        internal int Center { get { return (Start + End - 1) / 2; } }
    }

    internal static TableLayout Locate(int width, int height, IntPtr pixels, int stride)
    {
        var columnsInk = new int[width];
        var rowsInk = new int[height];
        var ink = new bool[height, width];
        var row = new byte[width * 4];
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(IntPtr.Add(pixels, y * stride), row, 0, row.Length);
            for (int x = 0; x < width; x++)
            {
                int i = 4 * x;
                if (row[i] + row[i + 1] + row[i + 2] >= 480) continue;
                ink[y, x] = true;
                columnsInk[x]++;
                rowsInk[y]++;
            }
        }

        var rows = Rules(ink, true);
        var columns = Rules(ink, false);
        if (columns.Count >= 2 && rows.Count >= 2)
        {
            // A local divider qualifies only if it contains a segment between two perpendicular rules.
            var horizontal = rows.Where(line => HasSegment(ink, true, line, columns)).ToList();
            var vertical = columns.Where(line => HasSegment(ink, false, line, rows)).ToList();
            if (horizontal.Count >= 2 && vertical.Count >= 2 &&
                Present(ink, true, horizontal[0], vertical[0], vertical.Last()) &&
                Present(ink, true, horizontal.Last(), vertical[0], vertical.Last()) &&
                Present(ink, false, vertical[0], horizontal[0], horizontal.Last()) &&
                Present(ink, false, vertical.Last(), horizontal[0], horizontal.Last()))
                return Ruled(ink, horizontal, vertical);

            // Preserve simple grids whose older full-length projection was sufficient.
            var fullRows = InkBands(rowsInk.Select(n => n >= width * .68 ? 1 : 0).ToArray(), 1);
            var fullCols = InkBands(columnsInk.Select(n => n >= height * .68 ? 1 : 0).ToArray(), 1);
            if (fullRows.Count >= 2 && fullCols.Count >= 2)
                return Ruled(ink, fullRows, fullCols, false);
        }

        var bands = InkBands(rowsInk, 5);
        if (bands.Count < 2) throw UnclearTable();
        var heights = bands.Select(b => b.End - b.Start).OrderBy(h => h).ToArray();
        int typical = heights[heights.Length / 2];
        var gutters = InkBands(columnsInk, Math.Max(12, (int)Math.Ceiling(typical * 1.15)));
        if (gutters.Count < 2 || bands.Any(b => b.End - b.Start < typical / 3)) throw UnclearTable();
        var ys = Divisions(bands, height);
        var xs = Divisions(gutters, width);
        var cells = NewCells(ys.Count - 1, xs.Count - 1);
        for (int y = 0; y < cells.Length; y++)
            for (int x = 0; x < cells[y].Length; x++)
                cells[y][x] = Content(ink, Rectangle.FromLTRB(xs[x], ys[y], xs[x + 1], ys[y + 1]));
        return new TableLayout(cells, new Rectangle[0]);
    }

    static TableLayout Ruled(bool[,] ink, List<Band> rows, List<Band> cols, bool inferMerges = true)
    {
        int height = rows.Count - 1, width = cols.Count - 1;
        var cells = NewCells(height, width);
        var vertical = new bool[height, Math.Max(0, width - 1)];
        var horizontal = new bool[Math.Max(0, height - 1), width];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (x + 1 < width)
                    vertical[y, x] = !inferMerges || !Missing(ink, false, cols[x+1], rows[y], rows[y+1]);
                if (y + 1 < height)
                    horizontal[y, x] = !inferMerges || !Missing(ink, true, rows[y+1], cols[x], cols[x+1]);
            }

        if (inferMerges)
        {
            // Letter strokes can support one another in HasSegment before the
            // perpendicular candidates are filtered. A divider missing in every
            // final interval would add a phantom row/column of merged cells.
            var keptRows = rows.Where((line, i) => i == 0 || i == height ||
                Enumerable.Range(0, width).Any(x => horizontal[i-1, x])).ToList();
            var keptCols = cols.Where((line, i) => i == 0 || i == width ||
                Enumerable.Range(0, height).Any(y => vertical[y, i-1])).ToList();
            // Re-evaluate crossing segments over the enlarged intervals. Each
            // pass removes at least one internal line and keeps both borders.
            if (keptRows.Count != rows.Count || keptCols.Count != cols.Count)
                return Ruled(ink, keptRows, keptCols);
        }

        var seen = new bool[height, width];
        var merges = new List<Rectangle>();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (seen[y, x]) continue;
                var positions = new List<Point>();
                Collect(new Point(x, y), seen, vertical, horizontal, positions);
                var span = Rectangle.FromLTRB(x, y, positions.Max(p => p.X) + 1, positions.Max(p => p.Y) + 1);
                if (positions.Count != span.Width * span.Height || positions.Min(p => p.X) != x ||
                    positions.Any(p => (p.X + 1 < span.Right && vertical[p.Y, p.X]) ||
                                       (p.Y + 1 < span.Bottom && horizontal[p.Y, p.X])))
                    throw new InvalidDataException("部分分隔线无法组成矩形单元格。请重新框选清晰、完整的表格。");
                if (positions.Count > 1) merges.Add(span);
                cells[y][x] = Content(ink, Rectangle.FromLTRB(cols[x].End + 2, rows[y].End + 2,
                    cols[span.Right].Start - 2, rows[span.Bottom].Start - 2));
            }
        return new TableLayout(cells, merges.ToArray());
    }

    static void Collect(Point point, bool[,] seen, bool[,] wallsX, bool[,] wallsY, List<Point> positions)
    {
        if (seen[point.Y, point.X]) return;
        seen[point.Y, point.X] = true;
        positions.Add(point);
        int x = point.X, y = point.Y;
        if (x > 0 && !wallsX[y, x-1]) Collect(new Point(x-1, y), seen, wallsX, wallsY, positions);
        if (y > 0 && !wallsY[y-1, x]) Collect(new Point(x, y-1), seen, wallsX, wallsY, positions);
        if (x + 1 < seen.GetLength(1) && !wallsX[y, x]) Collect(new Point(x+1, y), seen, wallsX, wallsY, positions);
        if (y + 1 < seen.GetLength(0) && !wallsY[y, x]) Collect(new Point(x, y+1), seen, wallsX, wallsY, positions);
    }

    static Rectangle?[][] NewCells(int height, int width)
    {
        if ((long)height * width > 180)
            throw new InvalidDataException("请将表格分为每次不超过 180 个单元格的选区。");
        return Enumerable.Range(0, height).Select(_ => new Rectangle?[width]).ToArray();
    }

    static Rectangle? Content(bool[,] ink, Rectangle cell)
    {
        if (cell.Width < 4 || cell.Height < 4)
            throw new InvalidDataException("单元格过小，请放大原图。");
        for (int y = cell.Top; y < cell.Bottom; y++)
            for (int x = cell.Left; x < cell.Right; x++)
                if (ink[y, x]) return cell;
        return null;
    }

    static bool Pixel(bool[,] ink, bool horizontal, int line, int offset)
    {
        return horizontal ? ink[line, offset] : ink[offset, line];
    }

    static List<Band> Rules(bool[,] ink, bool horizontal)
    {
        int across = ink.GetLength(horizontal ? 0 : 1), along = ink.GetLength(horizontal ? 1 : 0);
        int minimum = Math.Max(16, Math.Min(48, along / 12));
        var candidates = new int[across];
        for (int line = 0; line < across; line++)
        {
            int start = 0, lastInk = -2;
            for (int offset = 0; offset < along; offset++)
            {
                if (!Pixel(ink, horizontal, line, offset)) continue;
                if (offset - lastInk > 2) start = offset;
                lastInk = offset;
                if (offset - start + 1 >= minimum) { candidates[line] = 1; break; }
            }
        }
        return InkBands(candidates, 1);
    }

    static bool HasSegment(bool[,] ink, bool horizontal, Band line, List<Band> perpendicular)
    {
        for (int i = 1; i < perpendicular.Count; i++)
            if (Present(ink, horizontal, line, perpendicular[i-1], perpendicular[i])) return true;
        return false;
    }

    static bool Present(bool[,] ink, bool horizontal, Band line, Band from, Band to)
    {
        return Coverage(ink, horizontal, line, from.Center, to.Center) >= .80;
    }

    static bool Missing(bool[,] ink, bool horizontal, Band line, Band from, Band to)
    {
        // Ignore the crossing rules at each end; they remain visible even across a merged cell.
        return Coverage(ink, horizontal, line, from.End + 2, to.Start - 2) < .38;
    }

    static double Coverage(bool[,] ink, bool horizontal, Band line, int from, int to)
    {
        if (to <= from) return 0;
        int longest = 0, hits = 0;
        for (int index = line.Start; index < line.End; index++)
        {
            int current = 0;
            for (int offset = from; offset < to; offset++)
                if (Pixel(ink, horizontal, index, offset)) current++;
            longest = Math.Max(longest, current);
        }
        hits = longest;
        return hits / (double)(to - from);
    }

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

    public static void Save(string path, string tsv)
    {
        SaveCells(path, tsv.Replace("\r", "").Split('\n').Select(row => row.Split('\t')).ToArray(), new Rectangle[0]);
    }

    internal static void SaveCells(string path, string[][] rows, Rectangle[] merges)
    {
        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllLines(path, rows.Select(row => string.Join(",", row.Select(value =>
                "\"" + value.Replace("\"", "\"\"") + "\""))), new UTF8Encoding(true));
            return;
        }
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string part = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            {
                Entry(zip, "[Content_Types].xml",
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"" + part + "sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"" + part + "worksheet+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"" + part + "styles+xml\"/></Types>");
                Entry(zip, "_rels/.rels", "<Relationships xmlns=\"" + pkg + "\"><Relationship Id=\"r1\" Type=\"" +
                    rels + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                Entry(zip, "xl/workbook.xml", "<workbook xmlns=\"" + ns + "\" xmlns:r=\"" + rels +
                    "\"><sheets><sheet name=\"识别结果\" sheetId=\"1\" r:id=\"r1\"/></sheets></workbook>");
                Entry(zip, "xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"" + pkg +
                    "\"><Relationship Id=\"r1\" Type=\"" + rels + "/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "<Relationship Id=\"r2\" Type=\"" + rels + "/styles\" Target=\"styles.xml\"/></Relationships>");
                Entry(zip, "xl/styles.xml", "<styleSheet xmlns=\"" + ns + "\">" +
                    "<fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill>" +
                    "<fill><patternFill patternType=\"gray125\"/></fill></fills>" +
                    "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                    "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyAlignment=\"1\">" +
                    "<alignment vertical=\"center\" wrapText=\"1\"/></xf></cellXfs>" +
                    "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
                Entry(zip, "xl/worksheets/sheet1.xml", Worksheet(ns, rows, merges));
            }
            File.WriteAllBytes(path, buffer.ToArray());
        }
    }

    static string Worksheet(string ns, string[][] rows, Rectangle[] merges)
    {
        var sheet = new StringBuilder("<worksheet xmlns=\"" + ns + "\"><cols>");
        var widths = Enumerable.Repeat(13, rows.Max(row => row.Length)).ToArray();
        var heights = Enumerable.Repeat(15, rows.Length).ToArray();
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
            {
                var cell = merges.FirstOrDefault(span => span.Left == x && span.Top == y);
                var lines = rows[y][x].Split('\n');
                int columns = Math.Max(1, cell.Width), spanRows = Math.Max(1, cell.Height);
                int desiredWidth = Math.Min(42, (int)Math.Ceiling((lines.Max(line => line.Sum(ch => ch > 255 ? 2 : 1)) + 2.0) / columns));
                int desiredHeight = Math.Min(409, (int)Math.Ceiling(15.0 * lines.Length / spanRows));
                for (int col = x; col < x + columns; col++) widths[col] = Math.Max(widths[col], desiredWidth);
                for (int row = y; row < y + spanRows; row++) heights[row] = Math.Max(heights[row], desiredHeight);
            }
        for (int x = 0; x < widths.Length; x++)
            sheet.AppendFormat("<col min=\"{0}\" max=\"{0}\" width=\"{1}\" customWidth=\"1\"/>", x+1, widths[x]);
        sheet.Append("</cols><sheetData>");
        for (int y = 0; y < rows.Length; y++)
        {
            sheet.Append("<row r=\"").Append(y+1).Append("\"");
            if (heights[y] > 15) sheet.Append(" ht=\"").Append(heights[y]).Append("\" customHeight=\"1\"");
            sheet.Append('>');
            for (int x = 0; x < rows[y].Length; x++)
            {
                if (merges.Any(span => span.Contains(x, y) && (span.Left != x || span.Top != y))) continue;
                sheet.Append("<c r=\"").Append(Address(x, y))
                    .Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                    .Append(SecurityElement.Escape(rows[y][x])).Append("</t></is></c>");
            }
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData>");
        if (merges.Length > 0)
        {
            sheet.Append("<mergeCells count=\"").Append(merges.Length).Append("\">");
            foreach (var span in merges)
                sheet.Append("<mergeCell ref=\"").Append(Address(span.Left, span.Top)).Append(':')
                    .Append(Address(span.Right - 1, span.Bottom - 1)).Append("\"/>");
            sheet.Append("</mergeCells>");
        }
        return sheet.Append("</worksheet>").ToString();
    }

    static string Address(int column, int row)
    {
        string value = "";
        for (int n = column + 1; n > 0; n = (n - 1) / 26)
            value = (char)('A' + (n - 1) % 26) + value;
        return value + (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    static void Entry(ZipArchive zip, string key, string content)
    {
        using (var writer = new StreamWriter(zip.CreateEntry(key).Open(), new UTF8Encoding(false))) writer.Write(content);
    }
}
