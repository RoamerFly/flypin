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
        CheckTimeline(output);
        CheckQuick(output);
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
            var info = new ProcessStartInfo(
                Portable.Tool("ffmpeg"),
                "-hide_banner -loglevel error -y -f lavfi -i " +
                    "color=blue:size=320x180:rate=12 -f lavfi -i color=red:size=80x44:rate=12" + graph + " -t 0.5 \"" +
                    dest + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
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
    static bool IsMint(Color c)
    {
        return c.G > c.R + 45 && c.B > c.R + 25 && c.G > c.B + 20 && c.B > 100;
    }
    static void CheckQuick(string output)
    {
        using (var target = new Form {
            ClientSize = new Size(320, 180), StartPosition = FormStartPosition.CenterScreen, TopMost = true,
            BackColor = Color.Maroon
        }) using (var drive = new System.Windows.Forms.Timer { Interval = 80 })
        {
            target.Show();
            DrawFor(200);
            var elapsed = new Stopwatch();
            string encoder = "";
            string dest = Path.Combine(output, "quick.mp4");
            drive.Tick += (s, e) =>
            {
                Form bar = null;
                foreach (Form f in Application.OpenForms)
                    if (f.Text == "FlyPin · 快速 MP4")
                        bar = f;
                if (bar == null)
                    return;
                if (!elapsed.IsRunning)
                    elapsed.Start();
                foreach (Control c in bar.Controls)
                    if (c is Label && c.Text.Contains("   "))
                        encoder = c.Text.Split(' ')[0];
                if (elapsed.ElapsedMilliseconds > 950 && target.BackColor != Color.DodgerBlue)
                {
                    target.BackColor = Color.DodgerBlue;
                    target.Refresh();
                }
                if (elapsed.ElapsedMilliseconds > 1900)
                {
                    drive.Stop();
                    ((Button)bar.Controls["save"]).PerformClick();
                }
            };
            drive.Start();
            Check(Workbench.QuickRecord(target.RectangleToScreen(target.ClientRectangle), dest,
                                        new RecordingOptions { Quick = true }),
                  "快速录制没有完成");
            var colors = DecodeRecording(dest, "-vf scale=1:1 -fps_mode passthrough -pix_fmt rgb24 -f rawvideo");
            Check(colors.Length >= 30 && colors[0] > colors[2] + 64 &&
                      colors[colors.Length - 1] > colors[colors.Length - 3] + 64,
                  "快速 MP4 画面错误");
            Check(encoder.StartsWith("h264_") || encoder == "libx264", "没有报告实际编码器");
            File.WriteAllText(Path.Combine(output, "quick.txt"),
                              "PASS: " + encoder + ", " + colors.Length / 3 + " decoded frames.");
        }
    }
    static void CheckTimeline(string output)
    {
        string movie = Path.Combine(output, "edited.mp4");
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        var target = new Size(240, 136);
        // Keep the synthetic recording away from the active pointer and from dialogs in the middle of the screen.
        var corner = new Point(Cursor.Position.X < work.Left + work.Width / 2 ? work.Right - target.Width - 24 : work.Left + 24,
                               Cursor.Position.Y < work.Top + work.Height / 2 ? work.Bottom - target.Height - 24 : work.Top + 24);
        using (var win = new Form { StartPosition = FormStartPosition.Manual, Location = corner, ClientSize = target,
                                    FormBorderStyle = FormBorderStyle.None, AutoScaleMode = AutoScaleMode.None,
                                    TopMost = true, Text = "FlyPin 剪辑测试" }) using (var player =
                                                                                           new NAudio.Wave.WasapiOut())
        {
            var tone = new NAudio.Wave.SampleProviders.SignalGenerator(
                48000, 2) { Frequency = 997, Gain = 0.08, Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin };
            player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(tone));
            win.BackColor = Color.Yellow;
            win.Show();
            DrawFor(180);
            using (var session = new RecordingSession(win.RectangleToScreen(win.ClientRectangle),
                                                      new RecordingOptions { SystemAudio = true }))
            {
                session.Resume();
                DrawFor(820);
                win.BackColor = Color.Maroon;
                win.Refresh();
                session.Restart();
                player.Play();
                int cut = 0, step = 0;
                var pauseTime = new Stopwatch();
                using (var drive = new System.Windows.Forms.Timer { Interval = 90 })
                {
                    drive.Tick += (s, e) =>
                    {
                        Form bar = null;
                        foreach (Form f in Application.OpenForms)
                            if (f.Text == "FlyPin · 录屏")
                                bar = f;
                        if (bar == null)
                            return;
                        var pause = (Button)bar.Controls["pause"];
                        var stop = (Button)bar.Controls["stop"];
                        if (!pause.Enabled)
                            return;
                        if (step == 0 && session.CurrentFrame >= 14)
                        {
                            step++;
                            pause.PerformClick();
                        }
                        else if (step == 1 && !session.Active)
                        {
                            step++;
                            cut = session.Frames;
                            win.BackColor = Color.Blue;
                            win.Refresh();
                            pauseTime.Start();
                        }
                        else if (step == 2 && pauseTime.ElapsedMilliseconds >= 700)
                        {
                            step++;
                            win.BackColor = Color.Green;
                            win.Refresh();
                            pause.PerformClick();
                        }
                        else if (step == 3 && session.CurrentFrame >= cut + 14)
                        {
                            step++;
                            pause.PerformClick();
                        }
                        else if (step == 4 && !session.Active)
                        {
                            step++;
                            stop.PerformClick();
                        }
                    };
                    drive.Start();
                    Check(Workbench.RecordSegments(win.RectangleToScreen(win.ClientRectangle), session),
                          "没有停止录屏");
                    Check(step == 5 && cut >= 8, "控制器暂停/续录失败");
                }
                player.Stop();
                int total = session.Frames;
                Check(total - cut >= 8, "续录没有有效画面");
                using (var left = session.Preview(2, System.Threading.CancellationToken.None)) using (
                    var right = session.Preview(total - 2, System.Threading.CancellationToken.None))
                {
                    Check(left.GetPixel(20, 20).R > 100 && right.GetPixel(20, 20).G > 100, "分段预览错误");
                }
                win.Hide();
                // Use the editor's actual controls to trim three frames from each end and export at double speed.
                using (var editor = new RecordingEdit(session, owner => movie))
                {
                    using (var driveEditor = new System.Windows.Forms.Timer { Interval = 80 })
                    {
                        var head = (RecordingRange)editor.Controls.Find("playhead", true)[0];
                        var view = (PictureBox)editor.Controls.Find("framePreview", true)[0];
                        int state = 0;
                        Image before = null;
                        driveEditor.Tick += (s, e) =>
                        {
                            if (state == 0 && view.Image != null)
                            {
                                state++;
                                before = view.Image;
                                head.Value = 3;
                                ((Button)editor.Controls.Find("setStart", true)[0]).PerformClick();
                                head.Value = total - 4;
                                ((Button)editor.Controls.Find("setEnd", true)[0]).PerformClick();
                                ((JadeSelect)editor.Controls.Find("speed", true)[0]).SelectedIndex = 4;
                            }
                            else if (state == 1 && before != view.Image)
                            {
                                driveEditor.Stop();
                                using (var shot = new Bitmap(editor.ClientSize.Width, editor.ClientSize.Height)) using (
                                    var g = Graphics.FromImage(shot))
                                {
                                    g.CopyFromScreen(editor.PointToScreen(Point.Empty), Point.Empty, shot.Size);
                                    shot.Save(Path.Combine(output, "editor.png"));
                                }
                                ((Button)editor.Controls.Find("export", true)[0]).PerformClick();
                            }
                        };
                        driveEditor.Start();
                        Check(editor.ShowDialog() == DialogResult.OK, "剪辑窗口导出失败");
                    }
                }
                byte[] colors =
                    DecodeRecording(movie, "-map 0:v -vf scale=1:1 -fps_mode passthrough -pix_fmt rgb24 -f rawvideo");
                Check(colors.Length == 3 * (total - 6), "裁剪帧数错误：" + colors.Length / 3 + " / " + (total - 6));
                for (int frame = 0; frame < colors.Length / 3; frame++)
                {
                    int pos = frame * 3;
                    bool red = colors[pos] > colors[pos + 1] + 65 && colors[pos] > colors[pos + 2] + 65;
                    bool green = colors[pos + 1] > colors[pos] + 65 && colors[pos + 1] > colors[pos + 2] + 65;
                    Check(frame < cut - 3 ? red : green, "导出色块与录制阶段不符，帧 " + frame + " RGB " + colors[pos] + "," + colors[pos+1] + "," + colors[pos+2]);
                }
                var samples = DecodeRecording(movie, "-map 0:a -ar 8000 -ac 1 -f s16le");
                Check(Math.Abs(samples.Length / 16000.0 - (total - 6) / 24.0) < 0.12, "变速后的音视频长度不符");
                bool found = false;
                for (int offset = 0; offset + 1600 <= samples.Length; offset += 1600)
                    if (Magnitude(samples, offset, 997) > Math.Max(1, 8 * Magnitude(samples, offset, 1100)))
                        found = true;
                Check(found, "加速丢失音轨或改变音高");
                session.Export(Path.Combine(output, "edited.gif"), cut - 3, cut + 3, 0.5,
                               System.Threading.CancellationToken.None);
                session.Export(Path.Combine(output, "edited.webp"), cut - 3, cut + 3, 0.5,
                               System.Threading.CancellationToken.None);
                session.Export(Path.Combine(output, "single.mp4"), cut, cut + 1, 4,
                               System.Threading.CancellationToken.None);
                Check(DecodeRecording(Path.Combine(output, "single.mp4"),
                                      "-map 0:v -vf scale=1:1 -fps_mode passthrough -pix_fmt rgb24 -f rawvideo")
                              .Length == 3,
                      "末端短片导出错误");
                var decorations = RecordingOverlay.Clock | RecordingOverlay.Progress;
                string decorated = Path.Combine(output, "decorated.mp4");
                using (var mid =
                           session.Preview(cut, System.Threading.CancellationToken.None, decorations, 0, total, 1))
                {
                    mid.Save(Path.Combine(output, "edit-preview.png"), ImageFormat.Png);
                    Check(IsMint(mid.GetPixel(2, mid.Height - 1)) &&
                              !IsMint(mid.GetPixel(mid.Width - 3, mid.Height - 1)),
                          "预览进度位置不符");
                }
                session.Export(decorated, 0, total, 1, System.Threading.CancellationToken.None, decorations);
                var strip = DecodeRecording(
                    decorated, "-map 0:v -vf crop=240:2:0:134 -fps_mode passthrough -pix_fmt rgb24 -f rawvideo");
                int stride = 240 * 2 * 3;
                Func<int, bool> minted = p => IsMint(Color.FromArgb(strip[p], strip[p + 1], strip[p + 2]));
                Check(strip.Length == total * stride && minted(0) && !minted(239 * 3) &&
                          minted((total - 1) * stride + 233 * 3),
                      "进度条首尾位置不符");
                var clockPixels =
                    DecodeRecording(decorated, "-map 0:v -vf crop=95:18:4:4 -frames:v 1 -pix_fmt rgb24 -f rawvideo");
                bool textFound = false;
                for (int i = 0; i < clockPixels.Length; i += 3)
                    if (clockPixels[i] > 185 && clockPixels[i + 1] > 185 && clockPixels[i + 2] > 185)
                        textFound = true;
                Check(textFound, "成品中缺少计时文字");
                var later = DecodeRecording(decorated,
                                            "-ss 1 -map 0:v -vf crop=95:18:4:4 -frames:v 1 -pix_fmt rgb24 -f rawvideo");
                int changedGlyphs = 0;
                for (int i = 0; i < clockPixels.Length; i += 3)
                {
                    bool a = clockPixels[i] > 185 && clockPixels[i + 1] > 185 && clockPixels[i + 2] > 185;
                    bool b = later[i] > 185 && later[i + 1] > 185 && later[i + 2] > 185;
                    if (a != b)
                        changedGlyphs++;
                }
                Check(changedGlyphs >= 3, "录制时间未推进");
                long previousLength = new FileInfo(decorated).Length;
                try
                {
                    session.Export(decorated, 0, total, 1, new System.Threading.CancellationToken(true));
                    throw new Exception("导出未取消");
                }
                catch (OperationCanceledException)
                {
                    Check(new FileInfo(decorated).Length == previousLength, "取消时覆盖了文件");
                }
                File.WriteAllText(Path.Combine(output, "timeline.txt"),
                                  "PASS: first segment " + cut + " frames, second " + (total - cut) + ", edited " +
                                      (total - 6) + " frames at 24 fps; decoded audio " + samples.Length / 16000.0 +
                                      " s.");
            }
        }
    }
    public static void Components(string output)
    {
        Directory.CreateDirectory(output);
        var audio = typeof(NAudio.Wave.WaveFormat).Assembly;
        var barcode = typeof(ZXing.BarcodeWriter).Assembly;
        var wasapi = typeof(NAudio.Wave.WasapiOut).Assembly;
        Check(audio.GetName().Name == "NAudio.Core" && audio.Location.Length == 0 &&
              wasapi.GetName().Name == "NAudio.Wasapi" && wasapi.Location.Length == 0, "未使用内置音频组件");
        Check(barcode.GetName().Name == "zxing" && barcode.Location.Length == 0, "未使用内置二维码组件");
        // Exercise the real codec without opening a microphone or an output device.
        var samples = new byte[3200];
        new Random(6172).NextBytes(samples);
        var path = Path.Combine(output, "sample.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(16000, 16, 1)))
            writer.Write(samples, 0, samples.Length);
        using (var reader = new NAudio.Wave.WaveFileReader(path))
        {
            var decoded = new byte[samples.Length];
            Check(reader.WaveFormat.SampleRate == 16000 && reader.WaveFormat.BitsPerSample == 16 &&
                reader.WaveFormat.Channels == 1 && reader.Length == samples.Length &&
                reader.Read(decoded, 0, decoded.Length) == samples.Length, "音频格式错误");
            for (int i = 0; i < samples.Length; i++) Check(samples[i] == decoded[i], "音频样本不一致");
        }
        // 42 pt at 100% and 125% DPI. Keep both fixtures stable across machines.
        foreach (int pixels in new[] { 56, 70 })
        using (var sample = new Bitmap(480, 120))
        using (var graphics = Graphics.FromImage(sample))
        using (var font = new Font("Microsoft YaHei", pixels, GraphicsUnit.Pixel))
        {
            graphics.Clear(Color.White);
            graphics.DrawString("截图验证", font, Brushes.Black, 25, 20);
            string name = pixels == 56 ? "ocr" : "ocr-large";
            sample.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
            var text = Recognition.Read(sample, false);
            File.WriteAllText(Path.Combine(output, name + ".txt"), text);
            Check(text.Replace(" ", "").Contains("截图验证"), "离线中文识别失败");
        }
        using (var qr = new ZXing
                            .BarcodeWriter { Format = ZXing.BarcodeFormat.QR_CODE,
                                             Options = new ZXing.Common.EncodingOptions { Width = 240, Height = 240 } }
                            .Write("FlyPin offline 6172"))
            Check(Workbench.DecodeCode(qr) == "FlyPin offline 6172", "二维码读回失败");
        using (var table = new Bitmap(485, 128)) using (var g = Graphics.FromImage(table)) using (
            var font = new Font("Arial", 32, GraphicsUnit.Pixel))
        {
            g.Clear(Color.White);
            for (int x = 2; x <= 482; x += 160)
                g.DrawLine(Pens.Black, x, 2, x, 122);
            for (int y = 2; y <= 122; y += 60)
                g.DrawLine(Pens.Black, 2, y, 482, y);
            var values = new[] { "120", "350", "814", "720", "560", "948" };
            for (int i = 0; i < values.Length; i++)
                g.DrawString(values[i], font, Brushes.Black, 15 + 160 * (i % 3), 10 + 60 * (i / 3));
            table.Save(Path.Combine(output, "table.png"), ImageFormat.Png);
            string cells = Recognition.Read(table, true);
            File.WriteAllText(Path.Combine(output, "table.tsv"), cells);
            Check(cells.Replace("\r", "").Replace(" ", "") == "120\t350\t814\n720\t560\t948",
                  "表格单元格读回：" + cells);
            TableGrid.Save(Path.Combine(output, "table.xlsx"), cells);
        }
    }

    public static void Run(string output)
    {
        Components(output);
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
                        viewport.AutoScrollPosition = new Point(0, 80);
                        DrawFor(140);
                        pin.ContextMenuStrip.Show(pin, Point.Empty);
                        foreach (ToolStripItem entry in pin.ContextMenuStrip.Items)
                            if (entry.Text == "转为图片贴图") entry.PerformClick();
                        pin.ContextMenuStrip.Close();
                        Check(!pin.IsLive, "实时贴图未转为静态图片");
                        using (var frozen = pin.Snapshot())
                        {
                            int cleared = 0;
                            for (int y = 4; y < area.Height - 4; y += 8)
                                for (int x = 4; x < area.Width - 4; x += 8)
                                {
                                    var expected = page.GetPixel(x, y + 80);
                                    var actual = frozen.GetPixel(x, y);
                                    Check(Math.Abs(expected.R - actual.R) <= 2 && Math.Abs(expected.G - actual.G) <= 2 &&
                                          Math.Abs(expected.B - actual.B) <= 2, "冻结画面的像素与滚动后的源窗口不符");
                                    if (expected.ToArgb() != first.GetPixel(x,y).ToArgb()) cleared++;
                                }
                            Check(cleared > 10, "冻结测试未改变源画面");
                            frozen.Save(Path.Combine(output,"frozen.png"));
                        }
                        viewport.AutoScrollPosition = Point.Empty;
                        DrawFor(120);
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
                                    {
                                        composite.Save(Path.Combine(output,"long-actual.png"),ImageFormat.Png);
                                        expected.Save(Path.Combine(output,"long-expected.png"),ImageFormat.Png);
                                        throw new Exception("长图与屏幕原始像素不符："+x+", "+y);
                                    }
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
