using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    Action restoreLongCapture, configureLongCapture, cancelLongCapture;

    bool RevealLongCapture()
    {
        if (restoreLongCapture == null) return false;
        restoreLongCapture();
        return true;
    }

    async void CaptureLongSelection(Review fresh, Rectangle selection, bool saveHistory, bool saveRegion)
    {
        bool handedOff = false;
        int limit = prefs.HistoryLimit;
        try
        {
            if (saveRegion)
                try { RegionHistory.Remember(selection, prefs.RegionHistoryLimit); }
                catch (IOException ex) { status.Text = "选区位置保存失败：" + ex.Message; }
                catch (UnauthorizedAccessException ex) { status.Text = "选区位置保存失败：" + ex.Message; }
            await StartLongCapture(fresh.Info.Anchor ?? global::Anchor.Create(selection, IntPtr.Zero),
                prefs.LongHorizontal, selection, () =>
            {
                Task.Run(() =>
                {
                    using (fresh)
                    {
                        try
                        {
                            if (saveHistory) CaptureLibrary.Add(fresh, limit, CaptureLibrary.Folder);
                        }
                        catch (Exception ex)
                        {
                            if (IsHandleCreated && !IsDisposed)
                                try { BeginInvoke((Action)(() => status.Text = "长截图历史保存失败：" + ex.Message)); }
                                catch (InvalidOperationException) { }
                        }
                    }
                });
                handedOff = true;
            });
        }
        catch (Exception ex) { JadeDialog.Show(ex.Message, "长截图"); }
        finally
        {
            if (!handedOff) fresh.Dispose();
        }
    }

    static IntPtr LongScrollTarget(Point p, Anchor anchor)
    {
        var window = Desktop.At(p);
        int pid;
        Desktop.GetWindowThreadProcessId(window, out pid);
        using (var current = Process.GetCurrentProcess())
            if (window == IntPtr.Zero || pid == current.Id || (anchor.Handle != 0 && window.ToInt64() != anchor.Handle))
                return IntPtr.Zero;
        var windowClass = Desktop.ClassName(window);
        if (windowClass == "Progman" || windowClass == "WorkerW" || windowClass == "Shell_TrayWnd")
            return IntPtr.Zero;
        return Desktop.WindowFromPoint(p);
    }

    static bool ScrollOnce(IntPtr target, Point p, bool horizontal, bool upward)
    {
        IntPtr result;
        return target != IntPtr.Zero && SendMessageTimeout(target, horizontal ? 0x20eu : 0x20au,
                                  new IntPtr((horizontal || upward ? 120 : -120) << 16), new IntPtr((p.X & 65535) | (p.Y << 16)),
                                  0x23, 150, out result) != IntPtr.Zero;
    }

    async Task StartLongCapture(Anchor anchor, bool horizontal, Rectangle? liveSelection = null, Action shown = null)
    {
        Bitmap result = null;
        if (RevealLongCapture()) return;
        Hide();
        Rectangle area;
        try { area = anchor.Resolve(); }
        catch (InvalidOperationException)
        {
            if (!liveSelection.HasValue || !Desktop.VisibleArea(liveSelection.Value))
                throw;
            area = liveSelection.Value;
            anchor = global::Anchor.Create(area, IntPtr.Zero);
        }
        if ((horizontal ? area.Height : area.Width) < 32 || (horizontal ? area.Width : area.Height) < 40)
            throw new InvalidOperationException("选区太小，请按 F1 重新框选至少 40 × 40 像素的区域。");
        result = await ScrollWindow(anchor, area, horizontal, shown);
        if (result != null)
            OpenImage(result, "长截图");
    }

    sealed class LongFrame
    {
        internal Bitmap Preview;
        internal int Change;
        internal bool Shortened;
    }

    // Some desktop pointer highlighters are independent layered windows. A window render
    // omits those layers. Check it against the desktop before trusting GPU/window output.
    static bool MatchesDesktop(Bitmap desktop, Bitmap window, Point cursor)
    {
        int matches = 0, checkedPixels = 0;
        Rectangle differences = Rectangle.Empty;
        for (int row = 0; row < 17; row++)
            for (int column = 0; column < 23; column++)
            {
                int x = (2 * column + 1) * desktop.Width / 46;
                int y = (2 * row + 1) * desktop.Height / 34;
                // Exclude a bounded halo around the pointer from render validation.
                if (Math.Abs(x - cursor.X) < Math.Min(76, desktop.Width / 4) &&
                    Math.Abs(y - cursor.Y) < Math.Min(76, desktop.Height / 3)) continue;
                checkedPixels++;
                var a = desktop.GetPixel(x, y);
                var b = window.GetPixel(x, y);
                if (Math.Abs(a.R-b.R) + Math.Abs(a.G-b.G) + Math.Abs(a.B-b.B) <= 15) matches++;
                else
                {
                    var pixel = new Rectangle(x, y, 1, 1);
                    differences = differences.IsEmpty ? pixel : Rectangle.Union(differences, pixel);
                }
            }
        if (checkedPixels < 200) return false;
        if (matches * 100 >= checkedPixels * 84) return true;
        // A separate highlight can lag behind the cursor. Only tolerate a
        // compact patch, never a stale or blank render across the window.
        return matches * 100 >= checkedPixels * 65 && differences.Width <= 200 &&
               differences.Height <= 160 && differences.Width < desktop.Width * .75;
    }

    static async void DiscardScreenRead(Task<Bitmap> read)
    {
        try { using (await read.ConfigureAwait(false)) { } }
        catch (Exception) { }
    }

    async Task<Bitmap> ScrollWindow(Anchor anchor, Rectangle area, bool horizontal, Action shown)
    {
        using (var shade = new LongCaptureShade())
        using (var bar = new LongCapturePanel("FlyPin · 长截图"))
        using (var previewWindow = new LongCapturePanel("长图预览", true) { Name = "longPreviewWindow" })
        using (var tips = new ToolTip())
        using (var tick = new Timer { Interval = 350 })
        {
            var work = Screen.FromRectangle(area).WorkingArea;
            bool upward = false;
            var direction = new JadeSelect("垂直", "水平")
            {
                Name = "direction", Size = new Size(96, 34), Margin = new Padding(2),
                SelectedIndex = horizontal ? 1 : 0, AccessibleName = "拼接方向"
            };
            var auto = new JadeCheck { Name = "auto", Text = "自动", AccessibleName = "自动滚动", Size = new Size(67, 34), Margin = new Padding(2), Enabled = false };
            var preview = new LongPreviewImage { Name = "preview", Dock = DockStyle.Fill,
                                           BackColor = Aurora.Night,
                                           AccessibleName = "长图拼接预览" };
            previewWindow.Padding = new Padding(2);
            previewWindow.Owner = bar;
            previewWindow.Controls.Add(preview);
            var drag = new Label { Text = "⠿", Size = new Size(17, 34), Margin = Padding.Empty,
                Cursor = Cursors.SizeAll, TextAlign = ContentAlignment.MiddleCenter, AccessibleName = "拖动工具栏" };
            drag.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) bar.StartDrag(); };
            var dimensions = new Label { Name = "dimensions", Size = new Size(98, 34), Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter, Text = area.Width + " × " + area.Height };
            var status = new Label { Name = "progress", Visible = false };
            status.TextChanged += (s,e) => {
                tips.SetToolTip(dimensions, status.Text);
                dimensions.AccessibleDescription = status.Text;
                if (!status.Text.StartsWith("已拼接") && bar.Visible &&
                    (status.Text.Contains("超时") || status.Text.Contains("遮挡") || status.Text.Contains("不足") || status.Text.Contains("未响应")))
                    tips.Show(status.Text, dimensions, 0, -28, 2500);
            };
            Func<string, string, string, SoftButton> icon = (name, label, glyph) =>
            {
                var button = new SoftButton { Name = name, Text = label, AccessibleName = label,
                    CenterGlyph = glyph, Size = new Size(36, 34), Margin = new Padding(2) };
                tips.SetToolTip(button, label);
                return button;
            };
            var restart = icon("restart", "重新开始（L）", "\uE72C");
            var togglePreview = icon("toggleLongPreview", "拼接预览", "\uE8A7");
            var pdf = icon("splitPdf", "分片 PDF", "\uEA90");
            var quick = icon("quickLong", "快速保存（Ctrl+Shift+S）", "\uE74E");
            var ocr = icon("ocrLong", "识字（Shift+C）", "\uE8C1");
            ocr.TextScanGlyph = true;
            var pin = icon("pinLong", "贴图（Ctrl+T）", "\uE718");
            var save = icon("saveLong", "保存（Ctrl+S）", "\uE896");
            var done = icon("done", "送到工作台（E）", "\uE70F");
            var copy = icon("copyLong", "复制（Ctrl+C）", "\uE8C8");
            copy.Primary = true;
            var close = icon("closeLong", "结束（Esc）", "\uE711");
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true, BackColor = Aurora.Panel,
                Padding = new Padding(4, 3, 4, 1) };
            commands.Controls.AddRange(new Control[] { drag, dimensions, direction, auto, restart, togglePreview, pdf, quick, ocr, pin, save, done, copy, close });
            int stripWidth = commands.Padding.Horizontal + commands.Controls.Cast<Control>().Sum(c => c.Width + c.Margin.Horizontal);
            bar.ClientSize = new Size(Math.Min(stripWidth, work.Width), 44 + (work.Width < stripWidth ? SystemInformation.HorizontalScrollBarHeight : 0));
            bar.Controls.Add(commands);
            bar.Controls.Add(status);
            status.Text = "正在读取选区…";

            Rectangle layoutArea = Rectangle.Empty;
            bool layoutHorizontal = !horizontal;
            bool? previewPreference = null;
            Action<bool> positionPanels = moveToolbar =>
            {
                work = Screen.FromRectangle(area).WorkingArea;
                if (moveToolbar)
                    bar.Location = LongCaptureLayout.Toolbar(area, bar.Size, work);
                previewWindow.ClientSize = preview.Image != null && horizontal == layoutHorizontal
                    ? new Size(preview.Image.Width + 4, preview.Image.Height + 4) : horizontal
                    ? new Size(Math.Min(340, work.Width), Math.Min(176, work.Height))
                    : new Size(Math.Min(188, work.Width), Math.Min(work.Height, Math.Max(120, Math.Min(470, area.Height))));
                var dock = LongCaptureLayout.Preview(area, previewWindow.Size, work, bar.Bounds);
                bool visible = previewPreference ?? dock.HasValue;
                if (visible)
                {
                    previewWindow.Location = dock ?? LongCaptureLayout.PreviewFallback(previewWindow.Size, work, bar.Bounds);
                    if (bar.Visible && !previewWindow.Visible) previewWindow.Show();
                }
                else
                    previewWindow.Hide();
                togglePreview.Selected = visible;
                togglePreview.Invalidate();
                layoutArea = area;
                layoutHorizontal = horizontal;
            };
            close.Click += (s, e) => bar.Close();

            LongCapture stitch = null;
            Bitmap finished = null;
            Task frameTask = Task.FromResult(0);
            Task<Bitmap> screenRead = null;
            bool windowReadTimedOut = false;
            int steady = 0, missedFrames = 0;
            bool sent = false, hasScroll = false, recovering = false, actionBusy = false, allowClose = false, moving = false;
            bool trim = prefs.LongTrimReverse, archive = WantsArchive(ArchiveEvent.Long);
            Action<Bitmap> replacePreview = image =>
            {
                var old = preview.Image;
                preview.Image = image;
                positionPanels(false);
                if (old != null) old.Dispose();
            };
            togglePreview.Click += async (s, e) =>
            {
                await frameTask;
                if (bar.IsDisposed || !bar.Visible) return;
                previewPreference = !previewWindow.Visible;
                positionPanels(false);
            };

            Action enable = () =>
            {
                auto.Enabled = !actionBusy && stitch != null;
                direction.Enabled = !actionBusy && !hasScroll;
                restart.Enabled = !actionBusy;
                done.Enabled = copy.Enabled = save.Enabled = pin.Enabled = pdf.Enabled =
                    ocr.Enabled = quick.Enabled = !actionBusy && stitch != null;
            };
            enable();
            auto.CheckedChanged += (s, e) =>
            {
                sent = false;
                steady = 0;
                tips.SetToolTip(auto, auto.Checked ? "停止自动滚动" : "开始自动滚动");
            };
            bar.ResizeBegin += (s, e) => moving = true;
            bar.ResizeEnd += (s, e) =>
            {
                moving = false;
                positionPanels(false);
            };

            Func<bool, Task> capture = async reset =>
            {
                if (screenRead != null && !screenRead.IsCompleted)
                    return;
                var barLocation = bar.Location;
                var previewLocation = previewWindow.Location;
                bool moved = false, movedPreview = false;
                try
                {
                    area = anchor.Resolve();
                    bool changedGeometry = area != layoutArea;
                    if (changedGeometry || horizontal != layoutHorizontal)
                        positionPanels(changedGeometry);
                    shade.Follow(area);
                    barLocation = bar.Location;
                    previewLocation = previewWindow.Location;
                    // In a full-window selection there may be no free corner for the controller.
                    // Move it clear for this frame so GDI and hit testing see the same desktop.
                    if (area.IntersectsWith(bar.Bounds))
                    {
                        bar.Location = new Point(SystemInformation.VirtualScreen.Right + 16, bar.Top);
                        moved = true;
                    }
                    if (previewWindow.Visible && area.IntersectsWith(previewWindow.Bounds))
                    {
                        previewWindow.Location = new Point(SystemInformation.VirtualScreen.Right + 16, previewWindow.Top);
                        movedPreview = true;
                    }
                    var bounds = area;
                    var axis = horizontal;
                    var size = axis ? new Size(Math.Min(336, work.Width - 4), Math.Min(172, work.Height - 4))
                                    : new Size(Math.Min(196, work.Width - 4), Math.Min(work.Height - 4, Math.Max(120, area.Bottom - work.Top - 10)));
                    var center = Desktop.Center(bounds);
                    var seekTarget = auto.Checked;
                    var target = IntPtr.Zero;
                    bool waitForPaint = moved || movedPreview || changedGeometry;
                    screenRead = Task.Run(async () =>
                    {
                        if (waitForPaint)
                        {
                            DwmFlush();
                            DwmFlush();
                        }
                        if (!Desktop.RegionVisible(bounds, anchor.Handle))
                            return null;
                        if (seekTarget) target = LongScrollTarget(center, anchor);
                        var desktop = Desktop.Grab(bounds);
                        var source = anchor.Handle == 0 ? Desktop.At(center) : new IntPtr(anchor.Handle);
                        if (windowReadTimedOut || source == IntPtr.Zero || !Desktop.Bounds(source).Contains(bounds) ||
                            !Desktop.RegionVisible(bounds, source.ToInt64())) return desktop;
                        var read = Task.Run(() => LivePin.CaptureWindow(source, bounds));
                        if (await Task.WhenAny(read, Task.Delay(220)).ConfigureAwait(false) != read)
                        {
                            windowReadTimedOut = true;
                            DiscardScreenRead(read);
                            return desktop;
                        }
                        try
                        {
                            using (var clean = await read.ConfigureAwait(false))
                            {
                                var cursorPosition = CursorStamp.Current().Position;
                                cursorPosition.Offset(-bounds.X, -bounds.Y);
                                if (!MatchesDesktop(desktop, clean, cursorPosition)) return desktop;
                                using (var g = Graphics.FromImage(desktop)) g.DrawImageUnscaled(clean, 0, 0);
                            }
                        }
                        catch (Exception) { /* A window may close or reject PrintWindow. Keep its visible frame. */ }
                        return desktop;
                    });
                    if (await Task.WhenAny(screenRead, Task.Delay(1500)) != screenRead)
                    {
                        DiscardScreenRead(screenRead);
                        auto.Checked = false;
                        status.Text = "读取屏幕超时，可关闭长截图后重试。";
                        return;
                    }
                    using (var image = await screenRead)
                    {
                        if (moved)
                        {
                            bar.Location = barLocation;
                            moved = false;
                        }
                        if (movedPreview)
                        {
                            previewWindow.Location = previewLocation;
                            movedPreview = false;
                        }
                        if (image == null)
                        {
                            if (!recovering && stitch != null)
                                replacePreview(await Task.Run(() => stitch.Preview(size, axis, false)));
                            recovering = true;
                            auto.Checked = false;
                            status.Text = "目标被遮挡，请移开其他窗口后继续。";
                            return;
                        }
                        var pointer = CursorStamp.Current();
                        var frame = await Task.Run(() =>
                        {
                            if (axis)
                                image.RotateFlip(RotateFlipType.Rotate90FlipNone);

                            int change = 0;
                            bool shortened = false;
                            if (reset || stitch == null)
                            {
                                var next = new LongCapture(image);
                                if (stitch != null) stitch.Dispose();
                                stitch = next;
                                reset = true;
                            }
                            else
                                change = stitch.Append(image, trim, out shortened);
                            if (change >= 0 && prefs.LongIncludeCursor && bounds.Contains(pointer.Position) && pointer.Handle != IntPtr.Zero)
                                stitch.RememberPointer(pointer, bounds, axis);
                            bool redraw = reset || change > 0 || recovering != (change < 0);
                            return new LongFrame { Change = change, Shortened = shortened,
                                Preview = redraw ? stitch.Preview(size, axis, change >= 0) : null };
                        });
                        if (frame.Preview != null)
                            replacePreview(frame.Preview);
                        if (frame.Change < 0)
                        {
                            recovering = true;
                            if (++missedFrames < 3)
                            {
                                status.Text = "正在重新读取当前画面…";
                                return;
                            }
                            auto.Checked = false;
                            status.Text = "画面重叠不足，请慢慢回滚到上一处，再继续。";
                            return;
                        }
                        missedFrames = 0;
                        if (frame.Preview != null)
                        {
                            dimensions.Text = (horizontal ? stitch.TotalHeight : area.Width) + " × " + (horizontal ? area.Height : stitch.TotalHeight);
                            hasScroll = stitch.TotalHeight > (horizontal ? area.Width : area.Height);
                            steady = 0;
                            if (!auto.Checked && frame.Change > 0) upward = !horizontal && stitch.MovingBack;
                            if (frame.Shortened) auto.Checked = false;
                            enable();
                        }
                        if (frame.Preview != null || recovering)
                            status.Text = horizontal ? "已拼接  " + stitch.TotalHeight + " × " + area.Height + " px"
                                                     : "已拼接  " + area.Width + " × " + stitch.TotalHeight + " px";
                        recovering = false;
                        if (actionBusy || !auto.Checked || !seekTarget)
                            return;
                        if (frame.Change == 0 && sent && ++steady >= 3)
                        {
                            auto.Checked = false;
                            status.Text = "画面连续未变，已停止自动滚动。";
                            return;
                        }
                    }
                    sent = await Task.Run(() => ScrollOnce(target, center, axis, upward));
                    if (!sent && auto.Checked)
                    {
                        auto.Checked = false;
                        status.Text = "目标未响应自动滚动，请在页面上手动滚动。";
                    }
                }
                catch (Exception ex)
                {
                    auto.Checked = false;
                    if (!recovering || status.Text != ex.Message)
                        status.Text = ex.Message;
                    recovering = true;
                }
                finally
                {
                    if (moved)
                        bar.Location = barLocation;
                    if (movedPreview)
                        previewWindow.Location = previewLocation;
                }
            };
            tick.Tick += (s, e) =>
            {
                if (frameTask.IsCompleted && !actionBusy && !moving)
                    frameTask = capture(false);
            };

            Action begin = () =>
            {
                actionBusy = true;
                bar.EnableEscape(false);
                tick.Stop();
                enable();
            };
            Action resume = () =>
            {
                actionBusy = false;
                enable();
                if (!allowClose) { bar.EnableEscape(true); tick.Start(); }
            };

            bool restoringDirection = false;
            direction.SelectedIndexChanged += async (s, e) =>
            {
                int next = direction.SelectedIndex;
                int previousDirection = horizontal ? 1 : 0;
                if (restoringDirection || next == previousDirection || actionBusy)
                    return;
                begin();
                await frameTask;
                try
                {
                    if (hasScroll)
                    {
                        restoringDirection = true;
                        direction.SelectedIndex = previousDirection;
                        return;
                    }
                    auto.Checked = false;
                    var previous = stitch;
                    horizontal = next == 1;
                    upward = false;
                    await capture(true);
                    if (stitch == previous)
                    {
                        horizontal = previousDirection == 1;
                        upward = false;
                        restoringDirection = true;
                        direction.SelectedIndex = previousDirection;
                    }
                }
                finally
                {
                    restoringDirection = false;
                    resume();
                }
            };

            restart.Click += async (s, e) =>
            {
                if (actionBusy) return;
                begin();
                await frameTask;
                try
                {
                    if (hasScroll && JadeDialog.Show(bar, "清空当前拼接结果，从此刻画面重新开始？", "重新开始长截图",
                                                     MessageBoxButtons.YesNo) != DialogResult.Yes)
                        return;
                    auto.Checked = false;
                    upward = false;
                    await capture(true);
                }
                finally { resume(); }
            };

            Func<bool, Task> finish = async accept =>
            {
                if (actionBusy || (accept && stitch == null)) return;
                begin();
                await frameTask;
                try
                {
                    if (stitch != null)
                        finished = await Task.Run(() => FinishLongResult(stitch, horizontal, hasScroll, accept));
                    allowClose = true;
                    bar.Close();
                }
                catch (Exception error) { JadeDialog.Show(bar, error.Message, "长截图"); }
                finally { resume(); }
            };
            bar.FormClosing += async (s, e) =>
            {
                if (allowClose) return;
                e.Cancel = true;
                if (!actionBusy)
                {
                    await Task.Yield();
                    await finish(false);
                }
            };

            Func<CaptureAction, bool, Task> deliver = async (action, pagedPdf) =>
            {
                if (actionBusy || stitch == null) return;
                begin();
                await frameTask;
                try
                {
                    auto.Checked = false;
                    string path = null;
                    if (action == CaptureAction.Save && pagedPdf)
                        using (var dialog = new SaveFileDialog
                        {
                            Filter = pagedPdf ? "PDF 文档|*.pdf" : "PNG 图片|*.png",
                            FileName = "长截图", DefaultExt = pagedPdf ? "pdf" : "png"
                        })
                        {
                            if (dialog.ShowDialog(bar) != DialogResult.OK)
                                return;
                            path = dialog.FileName;
                        }
                    status.Text = "正在生成长图…";
                    using (var image = await Task.Run(() => LongImage(stitch, horizontal)))
                    {
                        if (action == CaptureAction.Copy) Pin.CopyToClipboard(image);
                        else if (action == CaptureAction.Pin) PinImage((Bitmap)image.Clone());
                        else if (action == CaptureAction.CopyText)
                            ShowRecognition(image, false, prefs.OcrDirectCopy, bar, null, true);
                        else if (action == CaptureAction.QuickSave)
                        {
                            var settings = prefs.Copy();
                            NotifyQuickSave(await Task.Run(() => ImageOutput.QuickSave(image, settings)));
                        }
                        else if (pagedPdf) await Task.Run(() => SaveLongPdf(path, image, horizontal));
                        else {
                            path=ImageSaveWindow.Save(bar,image,prefs.ExportDirectory,"长截图");
                            if(path==null)return;
                        }
                        if (archive && !pagedPdf && action != CaptureAction.CopyText) await Task.Run(() => SaveArchive(image));
                    }
                    if (pagedPdf)
                        status.Text = "已保存分片 PDF";
                    else if (action == CaptureAction.CopyText)
                        status.Text = "识字窗口已关闭，可以继续拼接或保存。";
                    else
                    {
                        allowClose = true;
                        bar.Close();
                    }
                }
                catch (Exception error) { JadeDialog.Show(bar, error.Message, "保存长截图"); }
                finally { resume(); }
            };
            done.Click += async (s, e) => await finish(true);
            copy.Click += async (s, e) => await deliver(CaptureAction.Copy, false);
            save.Click += async (s, e) => await deliver(CaptureAction.Save, false);
            pin.Click += async (s, e) => await deliver(CaptureAction.Pin, false);
            pdf.Click += async (s, e) => await deliver(CaptureAction.Save, true);
            ocr.Click += async (s, e) => await deliver(CaptureAction.CopyText, false);
            quick.Click += async (s, e) => await deliver(CaptureAction.QuickSave, false);
            bar.KeyPreview = true;
            bar.KeyDown += (s, e) =>
            {
                SoftButton button;
                if (e.KeyData == Keys.Escape)
                {
                    bar.Close();
                    e.SuppressKeyPress = true;
                    return;
                }
                if (!prefs.LongShortcuts) return;
                switch (e.KeyData)
                {
                    case Keys.A:
                        if (auto.Enabled) auto.Checked = !auto.Checked;
                        e.SuppressKeyPress = true;
                        return;
                    case Keys.E: button = done; break;
                    case Keys.L: button = restart; break;
                    case Keys.Shift | Keys.C: button = ocr; break;
                    case Keys.Control | Keys.C: button = copy; break;
                    case Keys.Control | Keys.S: button = save; break;
                    case Keys.Control | Keys.Shift | Keys.S: button = quick; break;
                    case Keys.Control | Keys.T: button = pin; break;
                    default: return;
                }
                button.PerformClick();
                e.SuppressKeyPress = true;
            };
            bar.Shown += (s, e) =>
            {
                positionPanels(false);
                bar.EnableEscape(true);
                frameTask = capture(true);
                tick.Start();
            };
            Action bringForward = () =>
            {
                if (bar.IsDisposed || !bar.Visible) return;
                var owned = bar.OwnedForms.FirstOrDefault(form => form.Visible && form != previewWindow);
                if (owned != null) { owned.Activate(); return; }
                if (!Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(bar.Bounds)))
                    positionPanels(true);
                if (bar.WindowState == FormWindowState.Minimized) bar.WindowState = FormWindowState.Normal;
                bar.Activate();
            };
            restoreLongCapture = bringForward;
            configureLongCapture = async () =>
            {
                if (actionBusy) { restoreLongCapture(); return; }
                begin();
                await frameTask;
                try
                {
                    auto.Checked = false;
                    bringForward();
                    OpenSettings(bar);
                }
                catch (Exception error) { JadeDialog.Show(bar, error.Message, "FlyPin 设置"); }
                finally { resume(); }
            };
            cancelLongCapture = () => bar.Close();
            try
            {
                positionPanels(true);
                shade.Follow(area);
                var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bar.FormClosed += (s, e) => closed.TrySetResult(true);
                shade.Show();
                bar.Show(shade);
                if (shown != null) shown();
                bar.BringToFront();
                await closed.Task;
                return finished;
            }
            finally
            {
                restoreLongCapture = configureLongCapture = cancelLongCapture = null;
                tick.Stop();
                shade.Hide();
                previewWindow.Hide();
                if (stitch != null) stitch.Dispose();
                if (preview.Image != null) preview.Image.Dispose();
            }
        }
    }
    internal static void SaveLongPdf(string path, Bitmap image, bool horizontal)
    {
        const int pageSpan = 1600;
        int length = horizontal ? image.Width : image.Height;
        ImagePdf.SavePages(path,(length+pageSpan-1)/pageSpan,index=>{
            int offset=index*pageSpan, span=Math.Min(pageSpan,length-offset);
            var rect=horizontal ? new Rectangle(offset,0,span,image.Height) : new Rectangle(0,offset,image.Width,span);
            return image.Clone(rect,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        });
    }
    Bitmap FinishLongResult(LongCapture stitch,bool horizontal,bool hasScroll,bool accepted)
    {
        bool archive=WantsArchive(ArchiveEvent.Long);
        if(!accepted && !(archive && hasScroll)) return null;
        var result=LongImage(stitch,horizontal);
        if(archive) SaveArchive(result);
        if(accepted) return result;
        result.Dispose();
        return null;
    }
    static Bitmap LongImage(LongCapture stitch,bool horizontal)
    {
        var image=stitch.Finish();
        if(horizontal) image.RotateFlip(RotateFlipType.Rotate270FlipNone);

        stitch.DrawPointer(image);
        return image;
    }
}
