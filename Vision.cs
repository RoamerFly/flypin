using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Vision
{
    static readonly HttpClient client =
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) {
            Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
    static Vision()
    {
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
    }
    public static Uri Address(string input)
    {
        Uri uri;
        if (!Uri.TryCreate(input, UriKind.Absolute, out uri) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)))
            throw new ArgumentException("请输入 HTTPS 接口，或本机 HTTP 回环地址。");
        return uri;
    }
    internal static async Task<string> Request(Bitmap source, string endpoint, string model, string token,
                                               string instruction, CancellationToken cancel)
    {
        return await Complete(endpoint, model, token, new object[] { UserMessage(instruction, Encode(source)) },
                              cancel);
    }

    internal static string Encode(Bitmap source)
    {
        using (var stream = new MemoryStream())
        {
            double f = Math.Min(1, 2048.0 / Math.Max(source.Width, source.Height));
            using (var small = f==1 ? (Bitmap)source.Clone() : new Bitmap(
                       source, new Size(Math.Max(1, (int)(source.Width * f)), Math.Max(1, (int)(source.Height * f)))))
                small.Save(stream, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
        }
    }

    internal static string[] EncodeAttachment(Bitmap source)
    {
        const int tileSize = 2048, overlap = 96, maxTiles = 8, maxData = 14000000;
        bool vertical = source.Height > source.Width;
        int length = vertical ? source.Height : source.Width;
        int shortSide = vertical ? source.Width : source.Height;
        if (length <= tileSize || length < shortSide * 2.5)
            return new[] { Encode(source) };

        double scale = Math.Min(1, Math.Min((tileSize + (maxTiles-1)*(tileSize-overlap)) / (double)length,
                                            tileSize / (double)shortSide));
        for (int attempt = 0; attempt < 6; attempt++, scale *= .7)
        {
            int span = Math.Max(1, (int)(length * scale)), cross = Math.Max(1, (int)(shortSide * scale));
            var data = new List<string>();
            int total = 0;
            for (int start = 0; start < span; start += tileSize-overlap)
            {
                int size = Math.Min(tileSize, span-start);
                int from = (int)Math.Round(start / (double)span * length);
                int to = (int)Math.Round((start+size) / (double)span * length);
                var region = vertical ? new Rectangle(0, from, shortSide, to-from)
                                      : new Rectangle(from, 0, to-from, shortSide);
                using (var tile = source.Clone(region, PixelFormat.Format32bppArgb))
                {
                    var bounds = vertical ? new Size(cross, size) : new Size(size, cross);
                    using (var resized = tile.Size == bounds ? null : new Bitmap(tile, bounds))
                        data.Add(Encode(resized ?? tile));
                }
                total += data[data.Count-1].Length;
                if (total > maxData || start+size == span) break;
            }
            if (total <= maxData) return data.ToArray();
        }
        throw new IOException("长图数据过大，请缩小选区后重试。");
    }

    internal static object UserMessage(string text, string image)
    {
        if (image == null)
            return new { role = "user", content = text };
        return new { role = "user",
                     content = new object[] { new { type = "text", text = text },
                                              new { type = "image_url", image_url = new { url = image } } } };
    }

    internal static object UserMessage(string text, string[] images, bool vertical)
    {
        if (images == null || images.Length <= 1)
            return UserMessage(text, images == null ? null : images[0]);
        string direction = vertical ? "从上到下" : "从左到右";
        var parts = new List<object> {
            new { type = "text", text = text + "\n这是同一张长截图，分为 " + images.Length +
                                        " 张相邻有重叠的图，请按" + direction + "的顺序合起来阅读。" }
        };
        foreach (var image in images)
            parts.Add(new { type = "image_url", image_url = new { url = image } });
        return new { role = "user", content = parts.ToArray() };
    }

    internal static async Task<string> Complete(string endpoint, string model, string token, IList<object> messages,
                                                CancellationToken cancel)
    {
        var target = Address(endpoint);
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("请填写视觉模型名称。");
        var json = new JavaScriptSerializer { MaxJsonLength = 64000000 };
        var payload = new { model = model, messages = messages };
        using (var req = new HttpRequestMessage(HttpMethod.Post, target))
        {
            if (token.Length > 0)
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(json.Serialize(payload), Encoding.UTF8, "application/json");
            using (var resp = await client.SendAsync(req, cancel))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    string hint = code == 401 || code == 403 ? "检查 API 密钥和模型权限。"
                                  : code == 400 || code == 415 || code == 422
                                      ? "请确认模型支持 image_url 图片输入，并检查对话长度。"
                                  : code == 413 ? "对话图片过多，请开启新对话。"
                                                : "请核对接口地址和模型，稍后可以重试。";
                    throw new IOException("服务返回 HTTP " + code + "。" + hint);
                }
                var data = json.DeserializeObject(await resp.Content.ReadAsStringAsync()) as Dictionary<string, object>;
                try
                {
                    var item = (Dictionary<string, object>)((object[])data["choices"])[0];
                    var message = (Dictionary<string, object>)item["message"];
                    var text = message["content"] as string;
                    if (string.IsNullOrWhiteSpace(text))
                        throw new ArgumentException();
                    return text;
                }
                catch
                {
                    throw new InvalidDataException("接口未返回可显示的文本。");
                }
            }
        }
    }
}
internal partial class Workbench
{
    void VisionDialog()
    {
        VisionImage(review);
    }
    void VisionImage(Review source)
    {
        using (var dialog =
                   new AuroraWindow { Banner = "视觉识别", Text = "视觉识别", Icon = Icon, StartPosition = FormStartPosition.CenterParent,
                              ClientSize = new Size(630, 480), BackColor = Aurora.Panel, ForeColor = Aurora.Light,
                              Font = Font }) using (var cancel = new CancellationTokenSource())
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7,
                                                Padding = new Padding(12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            dialog.Controls.Add(layout);
            var mode = new JadeSelect("截图翻译", "数学公式 → LaTeX", "版面 → Markdown");
            var endpoint = new TextBox { Text = prefs.VisionEndpoint };
            var model = new TextBox { Text = prefs.VisionModel };
            var secret = new TextBox { UseSystemPasswordChar = true };
            var language = new TextBox { Text = "简体中文" };
            var fields = new Control[] { mode, endpoint, model, secret, language };
            var labels = new[] { "任务", "接收图片的接口", "模型名", "密钥（本次）", "目标语言" };
            for (int i = 0; i < fields.Length; i++)
            {
                layout.Controls.Add(
                    new Label { Text = labels[i], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0,
                    i);
                fields[i].Dock = DockStyle.Fill;
                var edit = fields[i] as TextBox;
                layout.Controls.Add(edit == null ? fields[i] : new JadeField(edit), 1, i);
            }
            mode.SelectedIndexChanged += (s, e) => language.Enabled = mode.SelectedIndex == 0;
            var result =
                new TextBox { Dock = DockStyle.Fill,        Multiline = true,
                              ScrollBars = ScrollBars.Both, Text = "确认地址后点击发送。接收方将获得当前截图。",
                              BackColor = Aurora.Night,     ForeColor = Aurora.Light };
            var output = new JadeField(result);
            layout.Controls.Add(output, 0, 5);
            layout.SetColumnSpan(output, 2);
            var foot = new FlowLayoutPanel { Dock = DockStyle.Fill };
            layout.Controls.Add(foot, 0, 6);
            layout.SetColumnSpan(foot, 2);
            var send = new SoftButton { Text = "发送截图并识别", Primary = true, Size = new Size(155, 36) };
            var copy = new SoftButton { Text = "复制结果", Enabled = false, Size = new Size(100, 36) };
            foot.Controls.Add(send);
            foot.Controls.Add(copy);
            copy.Click += (s, e) =>
            {
                if (result.TextLength > 0)
                    Clipboard.SetText(result.Text);
            };
            send.Click += async (s, e) =>
            {
                send.Enabled = copy.Enabled = false;
                try
                {
                    var prompt = new[] { "Translate the visible text into " + language.Text +
                                             ". Preserve paragraphs. Return translation only.",
                                         "Transcribe the mathematical expression as LaTeX. Return only LaTeX. Mark " +
                                             "unreadable symbols explicitly.",
                                         "Transcribe the document as Markdown. Preserve headings, order, tables and " +
                                             "math. Mark illegible spans." }[mode.SelectedIndex];
                    result.Text = "正在识别…";
                    using (var img = source.Image(true))
                    {
                        Archive(source,mode.SelectedIndex==0 ? ArchiveEvent.Translate : ArchiveEvent.Ocr,img);
                        string text =
                            await Vision.Request(img, endpoint.Text, model.Text, secret.Text, prompt, cancel.Token);
                        if (dialog.IsDisposed)
                            return;
                        result.Text = text;
                        copy.Enabled = true;
                    }
                }
                catch (Exception ex)
                {
                    if (!dialog.IsDisposed)
                        result.Text = ex.Message;
                }
                finally
                {
                    if (!dialog.IsDisposed)
                        send.Enabled = true;
                }
            };
            dialog.FormClosing += (s, e) => cancel.Cancel();
            dialog.ShowDialog(this);
        }
    }
}
