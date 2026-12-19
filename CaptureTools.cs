using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    Button screenTools;
    void AddScreenTools()
    {
        ButtonFor("识别图片文字", () => Recognize(false), true);
        ButtonFor("翻译图片", () => TranslateImage(review), true);
        ButtonFor("公式 / 版面", VisionDialog, true);
        ButtonFor("表格转 Excel", () => Recognize(true), true);
        ButtonFor("识别二维码 / 条码", ReadCode, true);
        screenTools = ButtonFor("长截图 / 录屏…", ChooseLiveTool, true);
        ButtonFor("多图拼接…", JoinFiles, false);
    }
    static internal string DecodeCode(Bitmap image)
    {
        var result = ScanCode(image,0);
        return result == null ? null : result.Text;
    }
    static ZXing.Result ScanCode(Bitmap image,int mode)
    {
        var reader = new ZXing.BarcodeReader { AutoRotate = true };
        reader.Options.TryHarder = true;
        if(mode!=0)
        {
            reader.Options.PossibleFormats = new[] { ZXing.BarcodeFormat.MSI };
            reader.Options.AssumeMSICheckDigit=mode==2;
        }
        return reader.Decode(image);
    }
    void ReadCode()
    {
        using (var source = review.Image(true))
        {
            using (var dialog = new AuroraWindow { Banner = "条码内容", Padding = new Padding(10), Text = "条码内容", ClientSize = new Size(460, 250),
                                           StartPosition = FormStartPosition.CenterParent, Icon = Icon })
            {
                var field = new TextBox { Multiline = true, Dock = DockStyle.Fill, ReadOnly = true,
                                          ScrollBars = ScrollBars.Vertical };
                var mode = new JadeSelect("自动检测常见码制","MSI（校验位作为内容）","MSI（验证 Mod 10）") {
                    Name="barcodeMode", AccessibleName="条码识别模式",Dock=DockStyle.Top,Height=34 };
                var info = new Label { Name="barcodeFormat",Dock=DockStyle.Top,Height=25 };
                var copy = new SoftButton { Text = "复制内容", Dock = DockStyle.Bottom, Height = 38, Primary = true };
                Action read = () => {
                    var result = ScanCode(source,mode.SelectedIndex);
                    field.Text=result==null ? "" : result.Text;
                    info.Text=result==null ? "未识别到匹配的二维码或条码" : result.BarcodeFormat.ToString();
                    copy.Enabled=result!=null && result.Text.Length>0;
                };
                copy.Click += (s, e) => Clipboard.SetText(field.Text);
                mode.SelectedIndexChanged += (s,e) => read();
                dialog.Controls.Add(new JadeField(field));
                dialog.Controls.Add(copy);
                dialog.Controls.Add(info);
                dialog.Controls.Add(mode);
                read();
                dialog.ShowDialog(this);
            }
        }
    }
    void ChooseLiveTool()
    {
        var menu = new CapturePrivateMenu { BackColor = Aurora.Panel, ForeColor = Aurora.Light, Renderer = new JadeMenuRenderer(), ShowImageMargin = false };
        Item(menu.Items, "向下滚动长截图", async () => { try { await StartLongCapture(review.Info.Anchor,false); } catch (Exception ex) { JadeDialog.Show(ex.Message, "长截图"); } });
        Item(menu.Items, "向右滚动长截图", async () => { try { await StartLongCapture(review.Info.Anchor,true); } catch (Exception ex) { JadeDialog.Show(ex.Message, "长截图"); } });
        Item(menu.Items, "网页录课…", OpenTabRecorder);
        Item(menu.Items, "录制 MP4 / GIF / WebP", () => RecordRegion(review.Info.Anchor, null));
        Item(menu.Items, "实时窗口贴图",
             () =>
             {
                 var pin = PinImage(review.Image(false));
                 try
                 {
                     pin.Follow(review.Info.Anchor);
                 }
                 catch
                 {
                     pin.Close();
                     throw;
                 }
             },
             null, review.Info.Anchor.Handle != 0);
        menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose);
        menu.Show(screenTools, new Point(screenTools.Width, 0));
    }
    void Recognize(bool table)
    {
        using (var src = review.Image(true))
        {
            Archive(review,ArchiveEvent.Ocr,src);
            RecognizeImage(src,table,false);
        }
    }
    void RecognizeImage(Bitmap src,bool table,bool copyOnSuccess)
    {
        ShowRecognition(src,table,copyOnSuccess,this,null);
    }
    void ShowRecognition(Bitmap src,bool table,bool copyOnSuccess,Form owner,Action rememberDirectCopy,bool compareSource=false)
    {
        bool preview=rememberDirectCopy!=null;
        using (
            var dialog = new AuroraWindow { Banner = table ? "表格识别" : preview ? "识别文字" : "图片转文字", Padding = new Padding(10), Text = table ? "表格识别" : preview ? "识别文字" : "图片转文字", Icon = Icon,
                                    Name=preview ? "captureOcrPreview" : "ocrResult", TopMost=preview,
                                    StartPosition = FormStartPosition.CenterParent,
                                    ClientSize = compareSource ? new Size(790,430) : preview ? new Size(572,315) : new Size(610,430),
                                    BackColor = Aurora.Panel, ForeColor = Aurora.Light, Font = Font })
        {
            var edit = new TextBox { Name="ocrText",Dock = DockStyle.Fill,    Multiline = true,         ScrollBars = ScrollBars.Both,
                                     WordWrap = !table,        AcceptsTab = table,       AcceptsReturn = true,
                                     BackColor = Aurora.Night, ForeColor = Aurora.Light, Text = "正在本机识别…",
                                     ReadOnly = true };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(5),
                FlowDirection=preview ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            var copy = new SoftButton { Name = "copyOcr", Text = preview ? "复制" : "复制文字", Enabled = false, Primary = true, Size = new Size(104, 37) };
            var save = new SoftButton { Text = "导出文档…", Enabled = false, Size = new Size(115, 37) };
            var left = new SoftButton { Name = "ocrLeft", Text = "左转 90° 重识", Enabled = false, Size = new Size(126, 37) };
            var right = new SoftButton { Name = "ocrRight", Text = "右转 90° 重识", Enabled = false, Size = new Size(126, 37) };
            var direct=new JadeCheck {Name="ocrDirectNext",Text="下次直接复制文本",Width=152,Height=37};
            var format=new JadeSelect("保留换行","合并成段") {Name="ocrFormat",AccessibleName="排版",Width=118,Height=37,Enabled=false};
            bar.Controls.Add(copy);
            bar.Controls.AddRange(preview ? new Control[]{format,direct} : new Control[]{save,left,right});
            string scanned="";
            format.SelectedIndexChanged+=(s,e)=>{
                edit.Text=format.SelectedIndex==0 ? scanned : System.Text.RegularExpressions.Regex.Replace(
                    scanned.Trim(),@"(?<=\S)[ \t]*\r?\n[ \t]*(?=\S)"," ");
            };
            var grid = table ? new RecognizedTable() : null;
            var field = new JadeField(edit) { Visible = !table };
            if (compareSource && !table)
            {
                var comparison = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
                comparison.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
                comparison.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
                comparison.Controls.Add(new PictureBox { Name = "ocrSource", AccessibleName = "原始图片",
                    Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Aurora.Night, Image = src }, 0, 0);
                comparison.Controls.Add(field, 1, 0);
                dialog.Controls.Add(comparison);
            }
            else dialog.Controls.Add(field);
            if (table) dialog.Controls.Add(grid);
            dialog.Controls.Add(bar);
            bool busy = true;
            Action<string> message = value => { dialog.Text = dialog.Banner = value; dialog.Invalidate(); };
            Action refresh = () =>
            {
                copy.Enabled = save.Enabled = !busy && (table ? grid.RowCount != 0 : !string.IsNullOrWhiteSpace(edit.Text));
                format.Enabled=copy.Enabled && preview;
                if (table) grid.ReadOnly = busy;
                left.Enabled = right.Enabled = !busy;
            };
            edit.TextChanged += (s,e) => refresh();
            Func<string,Task> copyText = async value =>
            {
                busy = true;
                edit.ReadOnly = true;
                refresh();
                string error = await OcrClipboard.Copy(dialog, value);
                if (dialog.IsDisposed || !dialog.Visible) return;
                busy = false;
                edit.ReadOnly = false;
                refresh();
                if (error != null) { status.Text = error; message(error); return; }
                status.Text = "已将识别文字复制到剪贴板。";
                if(preview && direct.Checked)
                {
                    try { rememberDirectCopy(); }
                    catch(Exception ex) { message("已复制。偏好保存失败："+ex.Message);return; }
                }
                if (copyOnSuccess) dialog.DialogResult = DialogResult.OK;
                else message("已复制识别文字");
            };
            copy.Click += async (s,e) => await copyText(table ? grid.ClipboardText() :
                                                    edit.SelectionLength > 0 ? edit.SelectedText : edit.Text);
            if (table)
            {
                copy.Text = "复制表格";
                grid.SelectionChanged += (s,e) => copy.Text = grid.SelectedCells.Count == 0 ? "复制表格" : "复制选区";
                grid.KeyDown += (s,e) => {
                    if (e.KeyData != (Keys.Control | Keys.C) || busy) return;
                    e.SuppressKeyPress = true;
                    copy.PerformClick();
                };
            }
            save.Click += (s, e) =>
            {
                using (var picker =
                           new SaveFileDialog { Filter = table ? "Excel 工作簿|*.xlsx|CSV 表格|*.csv"
                                                               : "Word 文档|*.docx|Markdown|*.md|文本文件|*.txt",
                                                FileName = table ? "识别表格" : "识别文字" })
                {
                    if (picker.ShowDialog(dialog) != DialogResult.OK)
                        return;
                    try
                    {
                        if (table)
                            TableGrid.SaveCells(picker.FileName, grid.Values(false), grid.Merges);
                        else if (picker.FilterIndex == 1)
                            Recognition.SaveWord(picker.FileName, edit.Text);
                        else
                            File.WriteAllText(picker.FileName, edit.Text, new UTF8Encoding(false));
                        status.Text = "已导出：" + picker.FileName;
                        message("已导出 " + Path.GetFileName(picker.FileName));
                    }
                    catch (Exception ex)
                    {
                        JadeDialog.Show(dialog, ex.Message);
                    }
                }
            };
            int turns = 0;
            Func<int,Task> recognize = async delta =>
            {
                turns = (turns + delta + 4) % 4;
                busy = true;
                edit.ReadOnly = true;
                refresh();
                message(table ? "正在识别表格…" : "正在识别文字…");
                try
                {
                    var copyOfSource = new Bitmap(src);
                    string result = "";
                    TableResult tableResult = null;
                    await Task.Run(() =>
                    {
                        using (copyOfSource)
                        {
                            if (turns != 0) copyOfSource.RotateFlip((RotateFlipType)turns);
                            if (table) tableResult = Recognition.ReadTable(copyOfSource);
                            else result = Recognition.Read(copyOfSource);
                        }
                    });
                    if (dialog.IsDisposed || !dialog.Visible) return;
                    edit.Text = scanned = result.Replace("\r\n", "\n").Replace("\n", "\r\n");
                    if (table) grid.LoadResult(tableResult);
                    edit.Select(0, 0);
                    edit.ReadOnly = false;
                    busy = false;
                    refresh();
                    if(copyOnSuccess && !string.IsNullOrWhiteSpace(result))
                    {
                        await copyText(edit.Text);
                        return;
                    }
                    message(table ? "表格识别 · 双击编辑，右键编辑多行文字"
                                  : string.IsNullOrWhiteSpace(result) ? "未识别到文字，可调整方向再识别"
                                                                    : preview ? "识别文字 · 可编辑" : "图片转文字 · 可编辑");
                }
                catch (Exception ex)
                {
                    if (dialog.IsDisposed || !dialog.Visible) return;
                    busy = false;
                    edit.Clear();
                    if (table) grid.LoadResult(null);
                    refresh();
                    message(ex.Message);
                }
            };
            left.Click += async (s,e) => await recognize(-1);
            right.Click += async (s,e) => await recognize(1);
            dialog.Shown += async (s,e) => await recognize(0);
            dialog.ShowDialog(owner);
            if(!preview) { format.Dispose(); direct.Dispose(); }
        }
    }
    static Form ControlsOutside(Rectangle area, string title, Size? size = null)
    {
        var b = size ?? new Size(330, 108);
        Rectangle work = Screen.FromRectangle(area).WorkingArea;
        var f = new AuroraWindow { Compact = true, Text = title,
                           Icon = Canvas.BrandIcon,
                           TopMost = true,
                           FormBorderStyle = FormBorderStyle.FixedToolWindow,
                           Size = b,
                           StartPosition = FormStartPosition.Manual,
                           BackColor = Aurora.Panel,
                           ForeColor = Aurora.Light,
                           ShowInTaskbar = true };
        foreach (var screen in Screen.AllScreens)
        {
            var w = screen.WorkingArea;
            foreach (var p in new[] { w.Location, new Point(w.Right - b.Width, w.Top),
                                      new Point(w.Left, w.Bottom - b.Height),
                                      new Point(w.Right - b.Width, w.Bottom - b.Height) })
                if (!area.IntersectsWith(new Rectangle(p, b)))
                {
                    f.Location = p;
                    return f;
                }
        }
        f.Location = new Point(work.Right - b.Width, work.Bottom - b.Height);
        return f;
    }
    [DllImport("user32", SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms,
                                            out IntPtr result);
    internal static Rectangle ResolveRecordingArea(Anchor anchor, Rectangle? currentSelection)
    {
        // Only a selection just confirmed by the user can survive an unavailable window anchor.
        try { return anchor.Resolve(); }
        catch (InvalidOperationException)
        {
            if (!currentSelection.HasValue || currentSelection.Value.Width < 2 || currentSelection.Value.Height < 2 ||
                !Desktop.VisibleArea(currentSelection.Value)) throw;
            return currentSelection.Value;
        }
    }

    void RecordRegion(Anchor anchor, Rectangle? currentSelection)
    {
        using (var save = new SaveFileDialog { Filter = "MP4 视频|*.mp4|GIF 动图|*.gif|WebP 动图|*.webp",
                                               InitialDirectory = prefs.ExportDirectory,
                                               FileName = "录屏-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") })
        {
            var options = RecordingOptions.Choose(this);
            if (options == null)
                return;
            if (options.Quick)
            {
                save.Filter = "MP4 视频|*.mp4";
                if (save.ShowDialog(this) != DialogResult.OK)
                    return;
            }
            NoOverlay(
                () =>
                {
                    var area = ResolveRecordingArea(anchor, currentSelection);
                    if (!currentSelection.HasValue && anchor.Handle != 0)
                        using (var check = GrabAgain(anchor))
                        {
                            area = anchor.Resolve();
                        }
                    if (options.Quick)
                    {
                        status.Text =
                            QuickRecord(area, save.FileName, options,prefs) ? "录制已保存：" + save.FileName : "录制已取消。";
                        return;
                    }
                    using (var session = new RecordingSession(area, options))
                    {
                        session.Resume();
                        if (!RecordSegments(area, session,prefs))
                        {
                            status.Text = "录制已取消。";
                            return;
                        }
                        using (var editor = new RecordingEdit(
                                   session, owner => save.ShowDialog(owner) == DialogResult.OK ? save.FileName : null))
                            status.Text = editor.ShowDialog() == DialogResult.OK ? "录制已保存：" + save.FileName
                                                                                 : "已放弃本次录制。";
                    }
                });
        }
    }
    internal static bool QuickRecord(Rectangle area, string file, RecordingOptions options, Preferences prefs=null)
    {
        using (var bar = ControlsOutside(area, "FlyPin · 快速 MP4",RecordingInkToolbar.WindowSize)) using (
            var recorder = new ScreenRecorder(area, file, options)) using (var tick = new Timer { Interval = 200 })
        {
            var info = new Label { Dock = DockStyle.Top, Height = 26 };
            var stop = new SoftButton { Name = "save", Text = "停止并保存", Primary = true,
                                        Bounds = new Rectangle(155, 28, 150, 34) };
            bar.Controls.AddRange(new Control[] { info, stop });
            var ink=new RecordingInkToolbar(bar,area,prefs);
            bar.Shown += (s,e) => ink.SetInputCues(options.InputCues);
            bool saving = false;
            Exception error = null;
            stop.Click += async (s, e) =>
            {
                if (saving)
                    return;
                saving = true;
                ink.SetInputCues(false);
                ink.Enabled=false;
                stop.Enabled = false;
                tick.Stop();
                info.Text = "正在保存 MP4…";
                try
                {
                    await Task.Run(() => recorder.Finish());
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    saving = false;
                    bar.DialogResult = DialogResult.OK;
                }
            };
            bar.FormClosing += (s, e) =>
            {
                if (saving)
                {
                    e.Cancel = true;
                    return;
                }
                if (bar.DialogResult != DialogResult.OK)
                    e.Cancel = JadeDialog.Show(bar, "放弃本次快速录制？", "退出录屏", MessageBoxButtons.YesNo) !=
                               DialogResult.Yes;
            };
            tick.Tick += (s, e) =>
            {
                info.Text = recorder.VideoEncoder + "   " +
                            TimeSpan.FromSeconds(recorder.Frames / 12.0).ToString(@"hh\:mm\:ss");
                if (recorder.InterruptedInput != null)
                    stop.PerformClick();
            };
            tick.Start();
            var outcome = bar.ShowDialog();
            tick.Stop();
            if (error != null)
                throw new IOException("快速录制失败。" + error.Message, error);
            if (outcome == DialogResult.OK && recorder.RecoveredInput)
                JadeDialog.Show("录制设备或编码器中断。已保存仍可读取的画面和声音。", "快速 MP4");
            return outcome == DialogResult.OK;
        }
    }
    internal static bool RecordSegments(Rectangle area, RecordingSession session, Preferences prefs=null)
    {
        using (var bar = ControlsOutside(area, "FlyPin · 录屏",RecordingInkToolbar.WindowSize)) using (var tick = new Timer { Interval = 180 })
        {
            var label = new Label { Dock = DockStyle.Top, Height = 24 };
            var pause = new SoftButton { Name = "pause", Text = "暂停", Bounds = new Rectangle(3, 28, 80, 34) };
            var restart = new SoftButton { Name = "restart", Text = "重录", Bounds = new Rectangle(85, 28, 76, 34) };
            var stop = new SoftButton { Name = "stop", Text = "停止并剪辑", Primary = true,
                                        Bounds = new Rectangle(165, 28, 138, 34) };
            bar.Controls.AddRange(new Control[] { label, pause, restart, stop });
            var ink=new RecordingInkToolbar(bar,area,prefs);
            bar.Shown += (s,e) => ink.SetInputCues(session.InputCues && session.Active);
            bool changing = false;
            string inputNotice = null;
            bar.FormClosing += (s, e) =>
            {
                if (changing)
                {
                    e.Cancel = true;
                    return;
                }
                if (bar.DialogResult != DialogResult.OK && (session.Active || session.Frames > 0))
                    e.Cancel = JadeDialog.Show(bar, "放弃本次录制及所有片段？", "退出录屏", MessageBoxButtons.YesNo) !=
                               DialogResult.Yes;
            };
            Func<Action, bool, Task> change = async (action, done) =>
            {
                if (changing)
                    return;
                changing = true;
                ink.SetInputCues(false);
                ink.Enabled = pause.Enabled = restart.Enabled = stop.Enabled = false;
                label.Text = "正在处理录制片段…";
                bool ready = false;
                try
                {
                    await Task.Run(action);
                    if (session.Active) inputNotice = null;
                    ready = done && session.Frames > 0;
                }
                catch (Exception ex)
                {
                    JadeDialog.Show(bar, ex.Message, "录屏");
                }
                finally
                {
                    changing = false;
                    ink.SetInputCues(session.InputCues && session.Active);
                    ink.Enabled = pause.Enabled = restart.Enabled = true;
                    stop.Enabled = session.Active || session.Frames > 0;
                }
                if (ready)
                    bar.DialogResult = DialogResult.OK;
                pause.Text = session.Active ? "暂停" : "继续";
            };
            pause.Click += async (s, e) =>
            {
                if (session.Active)
                    await change(session.Pause, false);
                else
                    await change(session.Resume, false);
            };
            restart.Click += async (s, e) =>
            {
                if (JadeDialog.Show(bar, "从头录制并放弃前面的片段？", "重新录制", MessageBoxButtons.YesNo) ==
                    DialogResult.Yes)
                {
                    ink.ResetMarks();
                    await change(session.Restart, false);
                }
            };
            stop.Click += async (s, e) => await change(session.Pause, true);
            tick.Tick += async (s, e) =>
            {
                if (changing)
                    return;
                label.Text =
                    !session.Active && inputNotice != null ? inputNotice :
                    (session.Active ? "录制中   " : "已暂停   ") +
                    TimeSpan.FromSeconds(session.CurrentFrame / (double)RecordingSession.Fps).ToString(@"hh\:mm\:ss") +
                    "     " + area.Width + " × " + area.Height;
                var interrupted = session.InterruptedInput;
                if (interrupted != null)
                {
                    inputNotice = interrupted + "中断 · 重连后点继续，也可停止并剪辑";
                    await change(session.Pause, false);
                }
            };
            tick.Start();
            return bar.ShowDialog() == DialogResult.OK;
        }
    }
    void OpenImage(Bitmap b, string label)
    {
        var r = new Review { Before = b };
        r.Info.Captured = DateTime.Now;
        Replace(r, false);
        status.Text = label + "已打开，可继续标注或导出。";
    }
    void JoinFiles()
    {
        using (var choose = new OpenFileDialog { Multiselect = true,
                                                 Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" })
        {
            if (choose.ShowDialog() != DialogResult.OK)
                return;
            bool vertical = JadeDialog.Show("纵向拼接？选择“否”可横向拼接。", "多图拼接", MessageBoxButtons.YesNo) ==
                            DialogResult.Yes;
            int w = 0, h = 0;
            foreach (string f in choose.FileNames)
                using (var im = Image.FromFile(f))
                {
                    w = vertical ? Math.Max(w, im.Width) : checked(w + im.Width);
                    h = vertical ? checked(h + im.Height) : Math.Max(h, im.Height);
                }
            if ((long)w * h > 32000000 || w > 32000 || h > 32000)
                throw new InvalidOperationException("图片总尺寸过大，请减少图片数量。");
            var result = new Bitmap(w, h);
            try
            {
                using (var g = Graphics.FromImage(result))
                {
                    g.Clear(Color.White);
                    int x = 0, y = 0;
                    foreach (string f in choose.FileNames)
                        using (var im = Image.FromFile(f))
                        {
                            g.DrawImageUnscaled(im, x, y);
                            if (vertical)
                                y += im.Height;
                            else
                                x += im.Width;
                        }
                }
            }
            catch
            {
                result.Dispose();
                throw;
            }
            OpenImage(result, choose.FileNames.Length == 1 ? "图片" : "拼图");
        }
    }
}
