using System;
using System.Drawing;
using System.Windows.Forms;

internal partial class Workbench
{
    static bool ScrollOnce(Rectangle area, Anchor anchor, bool horizontal)
    {
        var p = Desktop.Center(area);
        if (anchor.Handle == 0 || Desktop.At(p).ToInt64() != anchor.Handle)
            return false;
        IntPtr result;
        return SendMessageTimeout(Desktop.WindowFromPoint(p), horizontal ? 0x20eu : 0x20au,
                                  new IntPtr((horizontal ? 120 : -120) << 16), new IntPtr((p.X & 65535) | (p.Y << 16)),
                                  2, 120, out result) != IntPtr.Zero;
    }
    void StartLongCapture(Anchor anchor, bool horizontal)
    {
        Bitmap result = null;
        NoOverlay(() => result = ScrollWindow(anchor, horizontal));
        if (result != null)
            OpenImage(result, "长截图");
    }
    Bitmap ScrollWindow(Anchor anchor, bool horizontal)
    {
        var area = anchor.Resolve();
        using (var first = GrabAgain(anchor)) using (
            var bar = ControlsOutside(area, "FlyPin · 长截图",
                                      new Size(364, 324))) using (var tick = new Timer { Interval = 400 })
        {
            var direction = new JadeSelect(
                "向下滚动", "向右滚动") { Name = "direction", Bounds = new Rectangle(10, 8, 134, 34),
                                          SelectedIndex = horizontal ? 1 : 0, AccessibleName = "拼接方向" };
            var auto = new JadeCheck { Name = "auto", Text = "自动滚动", Bounds = new Rectangle(157, 9, 135, 32),
                                       Enabled = anchor.Handle != 0 };
            var preview = new PictureBox { Name = "preview", Bounds = new Rectangle(10, 48, 330, 111),
                                           SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Aurora.Night,
                                           AccessibleName = "长图拼接预览" };
            var status = new Label { Name = "progress", Bounds = new Rectangle(10, 163, 330, 32),
                                     TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                                     BackColor = Color.Transparent };
            var restart =
                new SoftButton { Name = "restart", Text = "重新开始", Bounds = new Rectangle(10, 198, 108, 34) };
            var done = new SoftButton { Name = "done", Text = "完成长图", Primary = true,
                                        Bounds = new Rectangle(212, 198, 128, 34), DialogResult = DialogResult.OK };
            var pdf = new SoftButton { Name="splitPdf", Text="分片 PDF…", Bounds=new Rectangle(122,198,86,34) };
            var copy=new SoftButton {Name="copyLong",Text="复制长图",Bounds=new Rectangle(10,240,108,34)};
            var saveImage=new SoftButton {Name="saveLong",Text="保存 PNG…",Bounds=new Rectangle(122,240,104,34)};
            var pin=new SoftButton {Name="pinLong",Text="贴图",Bounds=new Rectangle(230,240,110,34)};
            bar.Controls.AddRange(new Control[] { direction, auto, preview, status, restart, done, pdf, copy, saveImage, pin });
            LongCapture stitch = null;
            int steady = 0;
            bool sent = false, hasScroll = false, recovering = false;
            Action refresh = () =>
            {
                var thumbnail = stitch.Preview(preview.ClientSize, horizontal);
                var old = preview.Image;
                preview.Image = thumbnail;
                if (old != null)
                    old.Dispose();
                int span = horizontal ? area.Height : area.Width;
                status.Text = horizontal ? "已拼接  " + stitch.TotalHeight + " × " + span + " px"
                                         : "已拼接  " + span + " × " + stitch.TotalHeight + " px";
            };
            Action<Bitmap> reset = frame =>
            {
                using (var aligned = new Bitmap(frame))
                {
                    if (horizontal)
                        aligned.RotateFlip(RotateFlipType.Rotate90FlipNone);
                    var next = new LongCapture(aligned);
                    if (stitch != null)
                        stitch.Dispose();
                    stitch = next;
                }
                auto.Checked = false;
                hasScroll = false;
                recovering = false;
                direction.Enabled = true;
                refresh();
            };
            auto.CheckedChanged += (s, e) =>
            {
                sent = false;
                steady = 0;
            };
            direction.SelectedIndexChanged += (s, e) =>
            {
                bool next = direction.SelectedIndex == 1;
                if (next == horizontal)
                    return;
                horizontal = next;
                try
                {
                    area = anchor.Resolve();
                    if (!Desktop.RegionVisible(area, anchor.Handle))
                        throw new InvalidOperationException("请移开遮挡目标的窗口。");
                    using (var frame = Desktop.Grab(area)) reset(frame);
                }
                catch (Exception ex)
                {
                    horizontal = !next;
                    direction.SelectedIndex = horizontal ? 1 : 0;
                    status.Text = ex.Message;
                }
            };
            restart.Click += (s, e) =>
            {
                tick.Stop();
                auto.Checked = false;
                try
                {
                    if (hasScroll && JadeDialog.Show(bar, "清空当前拼接结果，从此刻画面重新开始？", "重新开始长截图",
                                                     MessageBoxButtons.YesNo) != DialogResult.Yes)
                        return;
                    area = anchor.Resolve();
                    if (!Desktop.RegionVisible(area, anchor.Handle))
                        throw new InvalidOperationException("请移开遮挡目标的窗口。");
                    using (var frame = Desktop.Grab(area)) reset(frame);
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                }
                finally
                {
                    tick.Start();
                }
            };
            tick.Tick += (s, e) =>
            {
                try
                {
                    area = anchor.Resolve();
                    if (!Desktop.RegionVisible(area, anchor.Handle))
                    {
                        recovering = true;
                        auto.Checked = false;
                        status.Text = "目标被遮挡，请移开窗口后继续。";
                        return;
                    }
                    int n;
                    bool shortened;
                    using (var frame = Desktop.Grab(area))
                    {
                        if (horizontal)
                            frame.RotateFlip(RotateFlipType.Rotate90FlipNone);
                        n = stitch.Append(frame, prefs.LongTrimReverse, out shortened);
                    }
                    if (n < 0)
                    {
                        recovering = true;
                        auto.Checked = false;
                        status.Text = "画面重叠不足，请回退到上次拼接位置。";
                        return;
                    }
                    if (n > 0)
                    {
                        hasScroll = stitch.TotalHeight > (horizontal ? area.Width : area.Height);
                        direction.Enabled = !hasScroll;
                        steady = 0;
                        if (shortened)
                            auto.Checked = false;
                        refresh();
                    }
                    else if (recovering)
                        refresh();
                    recovering = false;
                    if (!auto.Checked)
                        return;
                    if (n == 0 && sent && ++steady >= 3)
                    {
                        auto.Checked = false;
                        status.Text = "画面连续未变，已停止自动滚动。";
                        return;
                    }
                    sent = ScrollOnce(area, anchor, horizontal);
                    if (!sent)
                    {
                        auto.Checked = false;
                        status.Text = "目标未响应滚动，请手动滚动。";
                    }
                }
                catch (Exception ex)
                {
                    auto.Checked = false;
                    tick.Stop();
                    status.Text = ex.Message;
                }
            };
            bar.KeyPreview = true;
            bool delivered=false;
            Action<CaptureAction> deliver=action=>{
                tick.Stop();
                try
                {
                    string path=null;
                    if(action==CaptureAction.Save)
                        using(var save=new SaveFileDialog {Filter="PNG 图片|*.png",FileName="长截图",DefaultExt="png"})
                        {
                            if(save.ShowDialog(bar)!=DialogResult.OK) return;
                            path=save.FileName;
                        }
                    using(var image=LongImage(stitch,horizontal))
                    {
                        if(action==CaptureAction.Copy) Pin.CopyToClipboard(image);
                        else if(action==CaptureAction.Pin) PinImage((Bitmap)image.Clone());
                        else ImageOutput.SavePng(image,path);
                        if(WantsArchive(ArchiveEvent.Long)) SaveArchive(image);
                    }
                    delivered=true;
                    bar.DialogResult=DialogResult.OK;
                }
                catch(Exception error) { JadeDialog.Show(bar,error.Message,"长截图"); }
                finally { if(!delivered) tick.Start(); }
            };
            copy.Click+=(s,e)=>deliver(CaptureAction.Copy);
            saveImage.Click+=(s,e)=>deliver(CaptureAction.Save);
            pin.Click+=(s,e)=>deliver(CaptureAction.Pin);
            pdf.Click += (s,e) => {
                tick.Stop();
                try
                {
                    using (var save = new SaveFileDialog { Filter="PDF 文档|*.pdf",FileName="长截图" })
                    {
                        if (save.ShowDialog(bar)!=DialogResult.OK) return;
                        using (var image = LongImage(stitch,horizontal)) SaveLongPdf(save.FileName,image,horizontal);
                        status.Text="已保存分片 PDF";
                    }
                }
                catch (Exception error) { JadeDialog.Show(bar,error.Message,"保存长截图"); }
                finally { tick.Start(); }
            };
            bar.KeyDown += (s, e) =>
            {
                if (prefs.LongShortcuts && e.KeyData == Keys.A && auto.Enabled)
                    auto.Checked = !auto.Checked;
                else if (prefs.LongShortcuts && e.KeyData == Keys.E)
                    bar.DialogResult = DialogResult.OK;
                else if(prefs.LongShortcuts && e.KeyData==(Keys.Control|Keys.C))
                    deliver(CaptureAction.Copy);
                else if(prefs.LongShortcuts && e.KeyData==(Keys.Control|Keys.S))
                    deliver(CaptureAction.Save);
                else if(prefs.LongShortcuts && e.KeyData==(Keys.Control|Keys.T))
                    deliver(CaptureAction.Pin);
                else if (e.KeyData == Keys.Escape)
                    bar.DialogResult = DialogResult.Cancel;
                else
                    return;
                e.SuppressKeyPress = true;
            };
            try
            {
                reset(first);
                tick.Start();
                bool accepted=bar.ShowDialog()==DialogResult.OK;
                return delivered ? null : FinishLongResult(stitch,horizontal,hasScroll,accepted);
            }
            finally
            {
                tick.Stop();
                if (stitch != null)
                    stitch.Dispose();
                if (preview.Image != null)
                    preview.Image.Dispose();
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
        return image;
    }
}
