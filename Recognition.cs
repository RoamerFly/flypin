using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using System.Linq;
using System.Web.Script.Serialization;

internal static class Recognition
{
    public static string Read(Bitmap source, bool table = false)
    {
        if (!table)
        {
            TableLayout unused;
            return Run(source, false, out unused);
        }
        return string.Join("\n", ReadTable(source).Rows.Select(row =>
            string.Join("\t", row.Select(value => value.Replace("\n", " ")))));
    }
    internal static TableResult ReadTable(Bitmap source)
    {
        TableLayout layout;
        var json = Run(source, true, out layout);
        var rows = new JavaScriptSerializer().Deserialize<string[][]>(json);
        if (rows == null || rows.Length != layout.Cells.Length ||
            rows.Where((row, index) => row == null || row.Length != layout.Cells[index].Length).Any())
            throw new InvalidDataException("文字识别返回的表格尺寸与选区不一致。");
        return new TableResult(rows, layout.Merges);
    }
    static string Run(Bitmap source, bool table, out TableLayout tableLayout)
    {
        tableLayout = null;
        string path = Path.Combine(Portable.Temp, "flypin-ocr-" + Guid.NewGuid().ToString("N") + ".png");
        string layout = path + ".json";
        string original = path + ".original.png";
        try
        {
            double factor = Math.Min(2.0, Math.Min(4000.0 / source.Width, 4000.0 / source.Height));
            using (var bmp = new Bitmap(Math.Max(1, (int)(source.Width * factor)),
                                        Math.Max(1, (int)(source.Height * factor))))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source, new Rectangle(Point.Empty, bmp.Size));
                }
                bmp.Save(path, ImageFormat.Png);
                if (table)
                {
                    tableLayout = TableGrid.Locate(bmp);
                    File.WriteAllText(layout, tableLayout.OcrBounds(), new UTF8Encoding(false));
                }
            }
            // Large glyphs can lose detail in the OCR engine after the small-text enlargement.
            bool compareOriginal = !table && factor > 1;
            if (compareOriginal)
            {
                using (var native = new Bitmap(source.Width, source.Height))
                using (var graphics = Graphics.FromImage(native))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawImageUnscaled(source, 0, 0);
                    native.Save(original, ImageFormat.Png);
                }
            }
            string worker = Path.Combine(Portable.Root, "ocr", "ocr.cjs");
            var info = new ProcessStartInfo(Portable.Tool("node"), "\"" + worker + "\" \"" + path + "\"" +
                                                                       (table ? " \"" + layout + "\"" :
                                                                        compareOriginal ? " \"\" \"" + original + "\"" : "")) {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            Portable.ConfigureProcess(info);
            info.EnvironmentVariables.Remove("NODE_OPTIONS");
            info.EnvironmentVariables.Remove("NODE_PATH");
            using (var proc = Process.Start(info))
            {
                Task<string> output = proc.StandardOutput.ReadToEndAsync(), error = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(45000))
                {
                    proc.Kill();
                    proc.WaitForExit();
                    throw new TimeoutException("文字识别超时，请缩小选区重试。");
                }
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException("便携 OCR 识别失败。" + error.Result.Trim());
                return output.Result.Trim();
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            if (File.Exists(original))
                File.Delete(original);
            if (File.Exists(layout))
                File.Delete(layout);
        }
    }
    public static void SaveWord(string path, string text)
    {
        using (var memory = new MemoryStream())
        {
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            {
                ZText(zip, "[Content_Types].xml",
                      "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default " +
                      "Extension=\"rels\" " +
                      "ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override " +
                      "PartName=\"/word/document.xml\" " +
                      "ContentType=\"application/" +
                      "vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                ZText(
                    zip, "_rels/.rels",
                    "<Relationships " +
                    "xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" " +
                    "Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" " +
                    "Target=\"word/document.xml\"/></Relationships>");
                var body = new StringBuilder(
                    "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
                foreach (var line in text.Replace("\r", "").Split('\n'))
                    body.Append("<w:p><w:r><w:t xml:space=\"preserve\">")
                        .Append(SecurityElement.Escape(line))
                        .Append("</w:t></w:r></w:p>");
                ZText(zip, "word/document.xml", body.Append("<w:sectPr/></w:body></w:document>").ToString());
            }
            File.WriteAllBytes(path, memory.ToArray());
        }
    }
    static void ZText(ZipArchive z, string name, string text)
    {
        using (var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false))) w.Write(text);
    }
}
