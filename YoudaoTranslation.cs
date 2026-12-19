using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class YoudaoTranslation
{
    internal static readonly string[] Names = { "简体中文", "繁體中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语" };
    internal static readonly string[] Languages = { "zh-CHS", "zh-CHT", "en", "ja", "ko", "fr", "de", "es", "ru" };
    internal static readonly Uri Service = new Uri("https://openapi.youdao.com/ocrtransapi/v2");
    internal static async Task<TranslationResult> Request(Uri service, Bitmap bitmap, string appId, string key,
                                               string language, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("请在设置的「视觉识别」中填写有道 App ID 和应用密钥。");
        if (!Languages.Contains(language)) throw new ArgumentException("请选择受支持的目标语言。");
        var dataUrl = Vision.Encode(bitmap);
        var image = dataUrl.Substring(dataUrl.IndexOf(',') + 1);
        var salt = Guid.NewGuid().ToString("N");
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var input = image.Length <= 20 ? image : image.Substring(0,10) +
                    image.Length.ToString(CultureInfo.InvariantCulture) + image.Substring(image.Length-10);
        string signature;
        using (var sha = SHA256.Create())
            signature = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(appId + input + salt + time + key)))
                .Replace("-", "").ToLowerInvariant();
        // Framework FormUrlEncodedContent uses URI escaping, which rejects large
        // Base64 fields. Encode the POST body as form data without a URI limit.
        var fields = new Dictionary<string,string> {
            { "q", image }, { "type", "1" }, { "from", "auto" }, { "to", language },
            { "appKey", appId }, { "salt", salt }, { "curtime", time }, { "signType", "v3" },
            { "sign", signature }, { "docType", "json" }, { "render", "0" }
        };
        cancel.ThrowIfCancellationRequested();
        var body = string.Join("&", fields.Select(pair => pair.Key + "=" + WebUtility.UrlEncode(pair.Value)));
        var json = await ServiceHttp.Post(service, Encoding.UTF8.GetBytes(body), "application/x-www-form-urlencoded",
            null, 45, cancel, code => "有道图片翻译返回 HTTP " + code + "。");
        var parsed = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }
            .Deserialize<TranslationResponse>(json);
        if (parsed == null || string.IsNullOrEmpty(parsed.errorCode))
            throw new InvalidDataException("有道未返回有效的图片翻译结果。");
        if (parsed.errorCode != "0")
        {
            int code;
            var detail = int.TryParse(parsed.errorCode, out code) ? code.ToString(CultureInfo.InvariantCulture) : "未知";
            throw new IOException("有道图片翻译失败，错误码 " + detail + "。请核对应用密钥和图片翻译权限。");
        }
        var regions = (parsed.resRegions ?? new ServiceRegion[0])
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.tranContent))
            .Select(r => new TranslationRegion(r.tranContent, r.boundingBox)).ToArray();
        if (regions.Length == 0) throw new InvalidDataException("有道未在图中返回可翻译的文字。");
        double tilt;
        double.TryParse(parsed.textAngle, NumberStyles.Float, CultureInfo.InvariantCulture, out tilt);
        bool upright = (string.IsNullOrEmpty(parsed.orientation) || parsed.orientation == "Up") && Math.Abs(tilt) < 1.0;
        return new TranslationResult(Vision.EncodedSize(bitmap.Size), regions, upright);
    }

    sealed class TranslationResponse
    {
        public string errorCode { get; set; }
        public ServiceRegion[] resRegions { get; set; }
        public string orientation { get; set; }
        public string textAngle { get; set; }
    }
    sealed class ServiceRegion
    {
        public string tranContent { get; set; }
        public string boundingBox { get; set; }
    }
}

internal static class ScreenshotTranslation
{
    internal static async Task<TranslationResult> Translate(Bitmap bitmap,Preferences settings,Uri youdao,string language,CancellationToken cancel)
    {
        if(!settings.CustomTranslation)
            return await YoudaoTranslation.Request(youdao,bitmap,settings.YoudaoAppId,settings.YoudaoKey(),language,cancel);
        var index=Array.IndexOf(YoudaoTranslation.Languages,language);
        if(index<0) throw new ArgumentException("请选择受支持的目标语言。");
        string text=await Vision.Request(bitmap,settings.TranslationAddress,settings.TranslationModel,settings.TranslationKey(),
            "识别图中可读文字，按原阅读顺序翻译成"+YoudaoTranslation.Names[index]+"。只返回译文，保留有意义的分段。",cancel);
        return new TranslationResult(bitmap.Size,new[]{new TranslationRegion(text.Trim(),null)},false);
    }
}

internal partial class Workbench
{
    internal Uri TranslationEndpoint = YoudaoTranslation.Service;

    void TranslateImage(Review source)
    {
        using (var dialog = new AuroraWindow { Banner = "翻译", Text = "翻译",
            ClientSize = new Size(810, 465), MinimumSize = new Size(670, 380),
            StartPosition = FormStartPosition.CenterParent, Padding = new Padding(12) })
        using (var cancel = new CancellationTokenSource())
        using (var original = source.Image(true))
        using (var speechTimer = new System.Windows.Forms.Timer { Interval = 180 })
        {
            Bitmap overlay = null;
            WindowsSpeech speech = null;
            string translatedLanguage = null;
            var result = new TextBox { Name = "translationResult", Multiline = true, Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical, ReadOnly = true, Text = "选择目标语言。开始翻译后会将当前截图发送至已配置的服务。" };
            var header = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46 };
            var language = new JadeSelect(YoudaoTranslation.Names) { Name = "translationLanguage", Width = 150,
                Height = 34, SelectedIndex = Math.Max(0, Array.IndexOf(YoudaoTranslation.Languages, prefs.YoudaoLanguage)) };
            header.Controls.Add(new Label { Text = "目标语言", AutoSize = true, Padding = new Padding(0,9,0,0) });
            header.Controls.Add(language);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
            var send = new SoftButton { Name = "sendTranslation", Text = "开始翻译", Width = 126, Height = 36, Primary = true };
            var copy = new SoftButton { Name = "copyTranslation", Text = "复制译文", Width = 105, Height = 36, Enabled = false };
            var read = new SoftButton { Name = "readTranslation", Text = "朗读", Width = 89, Height = 36, Enabled = false };
            var saveImage = new SoftButton { Name = "saveOverlay", Text = "保存覆盖图…", Width = 128, Height = 36, Enabled = false };
            footer.Controls.Add(send);
            footer.Controls.Add(copy);
            footer.Controls.Add(read);
            footer.Controls.Add(saveImage);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            var preview = new PictureBox { Name = "translationPreview", Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
                Image = original, BackColor = Aurora.Night, AccessibleName = "翻译图片预览" };
            var layer = new JadeSelect("原图", "译文覆盖") { Name = "translationLayer", Dock = DockStyle.Bottom,
                Height = 35, SelectedIndex = 0, Enabled = false };
            layer.SelectedIndexChanged += (s,e) => preview.Image = layer.SelectedIndex == 1 && overlay != null ? overlay : original;
            var images = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0,0,8,0) };
            images.Controls.Add(preview);
            images.Controls.Add(layer);
            body.Controls.Add(images,0,0);
            body.Controls.Add(new JadeField(result),1,0);
            dialog.Controls.Add(body);
            dialog.Controls.Add(footer);
            dialog.Controls.Add(header);
            send.Click += async (s,e) =>
            {
                send.Enabled = copy.Enabled = read.Enabled = saveImage.Enabled = layer.Enabled = false;
                StopSpeech(ref speech);
                read.Text = "朗读";
                speechTimer.Stop();
                preview.Image = original;
                layer.SelectedIndex = 0;
                if (overlay != null) { overlay.Dispose(); overlay = null; }
                try
                {
                    var settings = prefs;
                    translatedLanguage = YoudaoTranslation.Languages[language.SelectedIndex];
                    result.Text = "正在翻译…";
                    var translation = await ScreenshotTranslation.Translate(original,settings,TranslationEndpoint,translatedLanguage,cancel.Token);
                    if (dialog.IsDisposed) return;
                    result.Text = translation.Text;
                    copy.Enabled = read.Enabled = true;
                    int regions;
                    overlay = TranslationOverlay.Render(original, translation, out regions);
                    layer.Enabled = saveImage.Enabled = overlay != null;
                    if (overlay != null) layer.SelectedIndex = 1;
                    dialog.Banner = overlay != null ? "翻译 · 已覆盖原图" : "翻译 · 译文已就绪";
                    Archive(source, ArchiveEvent.Translate, original);
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                    {
                        if (copy.Enabled) dialog.Banner = "译文可用，覆盖图生成失败";
                        else result.Text = ex.Message;
                    }
                }
                finally { if (!dialog.IsDisposed) send.Enabled = true; }
            };
            saveImage.Click += (s,e) =>
            {
                using (var picker = new SaveFileDialog { Filter = "PNG 图片|*.png", FileName = "译文覆盖" })
                    if (overlay != null && picker.ShowDialog(dialog) == DialogResult.OK)
                    {
                        try { overlay.Save(picker.FileName, System.Drawing.Imaging.ImageFormat.Png); }
                        catch (Exception ex) { JadeDialog.Show(dialog, ex.Message, "保存覆盖图失败"); }
                    }
            };
            read.Click += (s,e) =>
            {
                if (speech != null)
                {
                    StopSpeech(ref speech);
                    speechTimer.Stop();
                    read.Text = "朗读";
                    return;
                }
                try
                {
                    speech = new WindowsSpeech(translatedLanguage);
                    speech.Play(result.Text);
                    read.Text = "停止朗读";
                    speechTimer.Start();
                }
                catch (Exception ex)
                {
                    StopSpeech(ref speech);
                    JadeDialog.Show(dialog, ex.Message, "Windows 朗读");
                }
            };
            speechTimer.Tick += (s,e) =>
            {
                try { if (speech != null && speech.Playing) return; }
                catch (System.Runtime.InteropServices.COMException) { dialog.Banner = "Windows 语音播放已中断"; }
                StopSpeech(ref speech);
                read.Text = "朗读";
                speechTimer.Stop();
            };
            copy.Click += async (s,e) =>
            {
                var error = await OcrClipboard.Copy(dialog, result.Text);
                if (!dialog.IsDisposed) dialog.Banner = error ?? "译文已复制";
            };
            dialog.FormClosing += (s,e) => cancel.Cancel();
            try { dialog.ShowDialog(this); }
            finally
            {
                preview.Image = null;
                if (overlay != null) overlay.Dispose();
                StopSpeech(ref speech);
            }
        }
    }
    static void StopSpeech(ref WindowsSpeech speech)
    {
        if (speech == null) return;
        try { speech.Dispose(); }
        catch (System.Runtime.InteropServices.COMException) { }
        finally { speech = null; }
    }
}
