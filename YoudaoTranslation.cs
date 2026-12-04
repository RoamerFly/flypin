using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Http;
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
    static readonly Uri Service = new Uri("https://openapi.youdao.com/ocrtransapi/v2");
    internal static Task<string> Translate(Bitmap bitmap, string appId, string key, string language, CancellationToken cancel)
    {
        return Request(Service, bitmap, appId, key, language, cancel);
    }

    internal static async Task<string> Request(Uri service, Bitmap bitmap, string appId, string key,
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
        string json;
        using (var form = new FormUrlEncodedContent(new Dictionary<string,string> {
            { "q", image }, { "type", "1" }, { "from", "auto" }, { "to", language },
            { "appKey", appId }, { "salt", salt }, { "curtime", time }, { "signType", "v3" },
            { "sign", signature }, { "docType", "json" }, { "render", "0" }
        }))
            json = await ServiceHttp.Post(service, await form.ReadAsByteArrayAsync(), form.Headers.ContentType.ToString(),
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
        var lines = (parsed.resRegions ?? new TranslationRegion[0]).Where(r => r != null)
            .Select(r => r.tranContent).Where(line => !string.IsNullOrWhiteSpace(line));
        var text = string.Join(Environment.NewLine + Environment.NewLine, lines);
        if (text.Length == 0) throw new InvalidDataException("有道未在图中返回可翻译的文字。");
        return text;
    }

    sealed class TranslationResponse
    {
        public string errorCode { get; set; }
        public TranslationRegion[] resRegions { get; set; }
    }
    sealed class TranslationRegion
    {
        public string tranContent { get; set; }
    }
}

internal partial class Workbench
{
    internal Func<Bitmap, string, string, string, CancellationToken, Task<string>> TranslationRequest =
        YoudaoTranslation.Translate;

    void TranslateImage(Review source)
    {
        using (var dialog = new AuroraWindow { Banner = "截图翻译 · 有道", Text = "截图翻译 · 有道",
            ClientSize = new Size(555, 370), StartPosition = FormStartPosition.CenterParent, Padding = new Padding(12) })
        using (var cancel = new CancellationTokenSource())
        {
            var result = new TextBox { Name = "translationResult", Multiline = true, Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical, ReadOnly = true, Text = "选择目标语言。发送后，有道将收到当前截图。" };
            var header = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46 };
            var language = new JadeSelect(YoudaoTranslation.Names) { Name = "translationLanguage", Width = 150,
                Height = 34, SelectedIndex = Math.Max(0, Array.IndexOf(YoudaoTranslation.Languages, prefs.YoudaoLanguage)) };
            header.Controls.Add(new Label { Text = "目标语言", AutoSize = true, Padding = new Padding(0,9,0,0) });
            header.Controls.Add(language);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
            var send = new SoftButton { Name = "sendTranslation", Text = "发送给有道", Width = 126, Height = 36, Primary = true };
            var copy = new SoftButton { Name = "copyTranslation", Text = "复制译文", Width = 105, Height = 36, Enabled = false };
            footer.Controls.Add(send);
            footer.Controls.Add(copy);
            dialog.Controls.Add(new JadeField(result));
            dialog.Controls.Add(footer);
            dialog.Controls.Add(header);
            send.Click += async (s,e) =>
            {
                send.Enabled = copy.Enabled = false;
                try
                {
                    var settings = prefs;
                    using (var image = source.Image(true))
                    {
                        var key = settings.YoudaoKey();
                        var request = TranslationRequest(image, settings.YoudaoAppId, key,
                            YoudaoTranslation.Languages[language.SelectedIndex], cancel.Token);
                        result.Text = "正在翻译…";
                        var text = await request;
                        if (dialog.IsDisposed) return;
                        result.Text = text;
                        copy.Enabled = true;
                        Archive(source, ArchiveEvent.Translate, image);
                    }
                }
                catch (Exception ex) { if (!dialog.IsDisposed) result.Text = ex.Message; }
                finally { if (!dialog.IsDisposed) send.Enabled = true; }
            };
            copy.Click += async (s,e) =>
            {
                var error = await OcrClipboard.Copy(dialog, result.Text);
                if (!dialog.IsDisposed) dialog.Banner = error ?? "译文已复制";
            };
            dialog.FormClosing += (s,e) => cancel.Cancel();
            dialog.ShowDialog(this);
        }
    }
}
