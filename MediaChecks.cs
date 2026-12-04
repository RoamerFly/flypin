using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Windows.Forms;

internal static class MediaChecks
{
    static void Check(bool ok, string msg)
    {
        if (!ok)
            throw new Exception(msg);
    }
    static void DrawFor(int ms)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ms)
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }
    public static void Run(string output)
    {
        Directory.CreateDirectory(output);
        using (var qr = new ZXing
                            .BarcodeWriter { Format = ZXing.BarcodeFormat.QR_CODE,
                                             Options = new ZXing.Common.EncodingOptions { Width = 240, Height = 240 } }
                            .Write("FlyPin offline 6172"))
            Check(Workbench.DecodeCode(qr) == "FlyPin offline 6172", "二维码读回失败");
        using (var table = new Bitmap(485, 128)) using (var g = Graphics.FromImage(table)) using (
            var font = new Font("Arial", 24))
        {
            g.Clear(Color.White);
            for (int x = 2; x <= 482; x += 160)
                g.DrawLine(Pens.Black, x, 2, x, 122);
            for (int y = 2; y <= 122; y += 60)
                g.DrawLine(Pens.Black, 2, y, 482, y);
            var values = new[] { "120", "350", "814", "720", "560", "948" };
            for (int i = 0; i < values.Length; i++)
                g.DrawString(values[i], font, Brushes.Black, 15 + 160 * (i % 3), 10 + 60 * (i / 3));
            string cells = Recognition.Read(table, true);
            File.WriteAllText(Path.Combine(output, "table.tsv"), cells);
            Check(cells.Replace("\r", "").Replace(" ", "") == "120\t350\t814\n720\t560\t948",
                  "表格单元格读回：" + cells);
            TableGrid.Save(Path.Combine(output, "table.xlsx"), cells);
        }
        using (var page = new Bitmap(360, 800)) using (var g = Graphics.FromImage(page)) using (
            var font = new Font("Microsoft YaHei UI", 24, FontStyle.Bold))
        {
            g.Clear(Color.White);
            var random = new Random(130);
            for (int y = 0; y < page.Height; y++)
            {
                using (var pen = new Pen(Color.FromArgb(random.Next(200), random.Next(180), random.Next(200))))
                    g.DrawLine(pen, 0, y, 20, y);
            }
            for (int y = 3; y < page.Height; y += 54)
                g.DrawString("截图验证  " + y, font, Brushes.Black, 26, y);
            using (var form =
                       new Form {
                           ClientSize = new Size(400, 230), TopMost = true,
                           StartPosition = FormStartPosition.CenterScreen, Text = "FlyPin 测试窗口",
                           AutoScaleMode = AutoScaleMode.None
                       }) using (var viewport = new Panel { Dock = DockStyle.Fill,
                                                            AutoScroll = true }) using (var content = new PictureBox {
                Image = page, Size = page.Size, Location = Point.Empty, SizeMode = PictureBoxSizeMode.Normal
            })
            {
                viewport.Controls.Add(content);
                form.Controls.Add(viewport);
                form.Show();
                DrawFor(220);
                var area = viewport.RectangleToScreen(new Rectangle(0, 0, 360, 180));
                using (var first = Desktop.Grab(area))
                {
                    using (var pin = new Pin(new Bitmap(first)))
                    {
                        pin.Show();
                        pin.Follow(Anchor.Create(area, form.Handle));
                        DrawFor(100);
                        Check(pin.Visible, "实时贴图窗口未打开");
                        pin.Close();
                    }
                    string text = Recognition.Read(first);
                    File.WriteAllText(Path.Combine(output, "ocr.txt"), text);
                    Check(text.Replace(" ", "").Contains("截图验证"), "未从窗口识别出中文：" + text);
                    string doc = Path.Combine(output, "ocr.docx");
                    Recognition.SaveWord(doc, text);
                    using (var stream = File.OpenRead(doc)) using (var zip = new ZipArchive(stream)) using (
                        var read = new StreamReader(zip.GetEntry("word/document.xml").Open()))
                        Check(read.ReadToEnd().Replace(" ", "").Contains("截图验证"), "Word 文本损坏");
                    using (var stitch = new LongCapture(first)) using (
                        var expected = new Bitmap(area.Width, 420)) using (var known = Graphics.FromImage(expected))
                    {
                        known.DrawImageUnscaled(first, 0, 0);
                        Check(stitch.Append(first) == 0, "重复帧被拼接");
                        for (int y = 80; y <= 240; y += 80)
                        {
                            viewport.AutoScrollPosition = new Point(0, y);
                            viewport.Refresh();
                            DrawFor(120);
                            using (var frame = Desktop.Grab(area))
                            {
                                Check(stitch.Append(frame) == 80, "滚动对齐错误 " + y);
                                using (var bottom =
                                           frame.Clone(new Rectangle(0, 100, 360, 80), PixelFormat.Format32bppArgb))
                                    known.DrawImageUnscaled(bottom, 0, y + 100);
                            }
                        }
                        using (var composite = stitch.Finish())
                        {
                            Check(composite.Height == 420, "长图高度错误");
                            for (int y = 0; y < 420; y++)
                                for (int x = 0; x < 360; x++)
                                    if (composite.GetPixel(x, y).ToArgb() != expected.GetPixel(x, y).ToArgb())
                                        throw new Exception("长图与屏幕原始像素不符。");
                            composite.Save(Path.Combine(output, "long.png"), ImageFormat.Png);
                        }
                    }
                }
                content.Hide();
                viewport.BackColor = Color.Maroon;
                foreach (var ext in new[] { "mp4", "gif", "webp" })
                {
                    viewport.BackColor = Color.Maroon;
                    viewport.Refresh();
                    DrawFor(160);
                    using (var recorder = new ScreenRecorder(area, Path.Combine(output, "screen." + ext)))
                    {
                        DrawFor(1150);
                        viewport.BackColor = Color.DodgerBlue;
                        viewport.Refresh();
                        DrawFor(1150);
                        recorder.Finish();
                    }
                }
            }
        }
    }
}
