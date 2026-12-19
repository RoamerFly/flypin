using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    sealed class TranslationProgress : CapturePrivateForm
    {
        internal bool Passive;
        protected override bool ShowWithoutActivation { get { return Passive; } }
    }
    // The selector disposes its Review when the action returns. Own a rendered
    // snapshot throughout the asynchronous request, including cancellation.
    async void TranslateToPin(Review source, Rectangle selection, string target = null)
    {
        try
        {
            using (var image = source.Image(true))
            using (var cancel = new CancellationTokenSource())
            using (var progress = new TranslationProgress { Passive = KeepFullscreenFocus(),
                Name = "translationProgress", FormBorderStyle = FormBorderStyle.None,
                TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                AutoScaleMode = AutoScaleMode.None, BackColor = Aurora.Panel, ForeColor = Aurora.Light,
                Font = AuroraWindow.UiFont, ClientSize = new Size(180, 38), KeyPreview = true })
            {
                var work = Screen.FromRectangle(selection).WorkingArea;
                progress.Location = TranslationLocation(selection, progress.Size, work);
                progress.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "正在翻译…",
                    TextAlign = ContentAlignment.MiddleCenter });
                var stop = new Button { Dock = DockStyle.Right, Text = "×", Width = 38,
                    FlatStyle = FlatStyle.Flat, AccessibleName = "取消翻译" };
                stop.FlatAppearance.BorderSize = 0;
                stop.Click += (s,e) => progress.Close();
                progress.Controls.Add(stop);
                progress.KeyDown += (s,e) => { if (e.KeyCode == Keys.Escape) progress.Close(); };
                progress.FormClosed += (s,e) => cancel.Cancel();
                progress.Show();
                var settings = prefs.Copy();
                var endpoint = TranslationEndpoint;
                var language = target ?? settings.YoudaoLanguage;
                var token = cancel.Token;
                try
                {
                    var result = await Task.Run(() => ScreenshotTranslation.Translate(image, settings, endpoint, language, token), token);
                    if (token.IsCancellationRequested || IsDisposed || Disposing) return;
                    var text = result.Text.Trim();
                    if (text.Length == 0) throw new InvalidOperationException("没有识别到可翻译的文字。");
                    var card = TranslationCard(text, selection.Size, work.Size);
                    var pin = AddPin(card);
                    pin.ConfigureText(text);
                    pin.Name = "translationPin";
                    pin.Text = "译文贴图";
                    pin.ContextMenuStrip.Items[0].Text = "复制译文";
                    pin.StartPosition = FormStartPosition.Manual;
                    double scale = Math.Min(1, Math.Min((double)work.Height / card.Height, (double)work.Width / card.Width));
                    pin.ClientSize = new Size(Math.Max(1,(int)(card.Width * scale)), Math.Max(1,(int)(card.Height * scale)));
                    pin.Location = TranslationLocation(selection, pin.Size, work);
                    progress.Hide();
                    pin.Show();
                    if (WantsArchive(ArchiveEvent.Translate)) SaveArchive(image);
                    status.Text = "译文已置顶。按 Ctrl+C 复制译文，Esc 关闭。";
                }

                catch (Exception ex)
                {
                    if (token.IsCancellationRequested || IsDisposed) return;
                    progress.Hide();
                    if (JadeDialog.Show(ex.Message + "\n\n打开“截图翻译”设置？", "截图翻译", MessageBoxButtons.YesNo) == DialogResult.Yes)
                        OpenSettings(null, selection);
                }
            }
        }
        catch (Exception ex) { if (!IsDisposed) JadeDialog.Show(ex.Message, "截图翻译"); }
    }

    static Point TranslationLocation(Rectangle area, Size size, Rectangle work)
    {
        return new Point(Math.Max(work.Left, Math.Min(area.Left, work.Right - size.Width)),
                         Math.Max(work.Top, Math.Min(area.Top, work.Bottom - size.Height)));
    }

    static Bitmap TranslationCard(string text, Size area, Size work)
    {
        int width = Math.Min(work.Width, Math.Max(160, area.Width));
        int pad = Math.Min(20, width / 12);
        using (var probe = new Bitmap(1,1))
        using (var measure = Graphics.FromImage(probe))
        using (var format = new StringFormat { LineAlignment = StringAlignment.Center })
        {
            measure.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            for (int px = 19; px >= 14; px--)
            using (var font = new Font("Microsoft YaHei UI", px, GraphicsUnit.Pixel))
            {
                int needed = (int)Math.Ceiling(measure.MeasureString(text, font, width - 2 * pad, format).Height) + 20;
                if (needed > area.Height && px > 14) continue;
                int height = Math.Max(area.Height, needed);
                if (height > 32000 || (long)width * height > 32000000)
                    throw new InvalidOperationException("译文过长，请分段截图。");
                var bitmap = new Bitmap(width, height);
                using (var g = Graphics.FromImage(bitmap))
                using (var brush = new SolidBrush(Aurora.Light))
                {
                    g.Clear(Aurora.Field);
                    g.TextRenderingHint = measure.TextRenderingHint;
                    g.DrawString(text, font, brush, new RectangleF(pad, 0, width - 2 * pad, height), format);
                }
                return bitmap;
            }
        }
        throw new InvalidOperationException();
    }
}
