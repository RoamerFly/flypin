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
    static byte[] DecodeRecording(string path, string options)
    {
        var info = new ProcessStartInfo(Portable.Tool("ffmpeg"),
                                        "-v error -i \"" + path + "\" " + options + " pipe:1") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        Portable.ConfigureProcess(info);
        using (var proc = Process.Start(info)) using (var bytes = new MemoryStream())
        {
            var err = proc.StandardError.ReadToEndAsync();
            proc.StandardOutput.BaseStream.CopyTo(bytes);
            proc.WaitForExit();
            Check(proc.ExitCode == 0, err.Result);
            return bytes.ToArray();
        }
    }

    static double Magnitude(byte[] samples, int start, int frequency)
    {
        double x = 0, y = 0;
        for (int i = 0; i < 800; i++)
        {
            double angle = 2 * Math.PI * frequency * i / 8000.0;
            short sample = BitConverter.ToInt16(samples, start + 2 * i);
            x += sample * Math.Cos(angle);
            y += sample * Math.Sin(angle);
        }
        return Math.Sqrt(x * x + y * y) / 800;
    }

    public static void Recording(string output)
    {
        using (var window = new Form { StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(360, 180),
                                       TopMost = true, BackColor = Color.MidnightBlue, Text = "FlyPin 音视频验证" })
        {
            window.Show();
            DrawFor(250);
            Rectangle area = window.RectangleToScreen(window.ClientRectangle);
            using (var recorder = new ScreenRecorder(
                       area, Path.Combine(output, "system.mp4"),
                       new RecordingOptions { SystemAudio = true })) using (var player = new NAudio.Wave.WasapiOut())
            {
                var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) {
                    Frequency = 997, Gain = 0.08, Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin
                };
                player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(tone));
                DrawFor(600);
                player.Play();
                window.BackColor = Color.DarkGreen;
                DrawFor(900);
                player.Stop();
                DrawFor(600);
                recorder.Finish();
            }
        }
        var pcm = DecodeRecording(Path.Combine(output, "system.mp4"), "-map 0:a -ar 8000 -ac 1 -f s16le");
        int toneWindows = 0;
        for (int i = 0; i + 1600 <= pcm.Length; i += 1600)
        {
            double signal = Magnitude(pcm, i, 997), nearby = Math.Max(Magnitude(pcm, i, 900), Magnitude(pcm, i, 1100));
            if (signal > 1 && signal > 8 * nearby)
                toneWindows++;
        }
        Check(toneWindows >= 5, "解码后的系统音轨缺少测试音。");
        for (int corner = 0; corner < 4; corner++)
        {
            string dest = Path.Combine(output, "pip-" + corner + ".mp4");
            string graph = ScreenRecorder.VideoOutput(new Rectangle(0, 0, 320, 180), ".mp4", true, corner);
            var info = new ProcessStartInfo(Portable.Tool("ffmpeg"),
                                            "-hide_banner -loglevel error -y -f lavfi -i " +
                                            "color=blue:size=320x180:rate=12 -f lavfi -i color=red:size=80x44:rate=12" +
                                                graph + " -t 0.5 \"" + dest + "\"") { UseShellExecute = false,
                                                                                      CreateNoWindow = true,
                                                                                      RedirectStandardError = true };
            Portable.ConfigureProcess(info);
            using (var proc = Process.Start(info))
            {
                var message = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                Check(proc.ExitCode == 0, message);
            }
            var pixels = DecodeRecording(dest, "-frames:v 1 -pix_fmt rgb24 -f rawvideo");
            Check(pixels.Length == 320 * 180 * 3, "画中画帧尺寸有误");
            for (int j = 0; j < 4; j++)
            {
                int x = j == 0 || j == 2 ? 308 : 12, y = j < 2 ? 165 : 15;
                int offset = 3 * (320 * y + x);
                int redMinusBlue = pixels[offset] - pixels[offset + 2];
                Check(j == corner ? redMinusBlue > 150 : redMinusBlue < -150, "画中画像素位置错误");
            }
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
                            ImagePdf.Save(Path.Combine(output, "long.pdf"), composite);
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
