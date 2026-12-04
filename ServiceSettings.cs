using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class SettingsWindow
{
    void ServiceRows()
    {
        Group("截图问答与视觉识别");
        ActionButton(rows, "使用 DeepSeek", () =>
        {
            if (Draft.VisionEndpoint != "https://api.deepseek.com/chat/completions") Draft.ProtectedVisionKey = "";
            Draft.VisionEndpoint = "https://api.deepseek.com/chat/completions";
            Draft.VisionModel = "deepseek-flash";
            Display("视觉识别");
        }, false);
        var address = TextRow("视觉接口完整地址", Draft.VisionEndpoint, x => Draft.VisionEndpoint = x, false, 310);
        TextRow("视觉模型名", Draft.VisionModel, x => Draft.VisionModel = x, false, 310);
        var visionKey = TextRow("视觉 API Key", Draft.VisionKey(), x => Draft.SaveVisionKey(x), true, 310);
        address.TextChanged += (s,e) => { Draft.ProtectedVisionKey = ""; visionKey.Clear(); };
        ServiceProbe("验证视觉连接", async (settings, picture, cancel) =>
        {
            if (settings.VisionEndpoint.StartsWith("https://api.deepseek.com/", StringComparison.OrdinalIgnoreCase)
                && settings.VisionKey().Length == 0) throw new ArgumentException("请填写 DeepSeek API Key。");
            var text = await Vision.Request(picture, settings.VisionEndpoint, settings.VisionModel, settings.VisionKey(),
                "Read the exact text in the supplied image. Return only the text.", cancel);
            if (!text.Contains("FLYPIN 8246")) throw new InvalidOperationException("服务已响应，但图片文字回读未通过。");
        });
        Group("截图翻译 · 有道");
        var appId = TextRow("有道 App ID", Draft.YoudaoAppId, x => Draft.YoudaoAppId = x, false, 310);
        var youdaoKey = TextRow("有道应用密钥", Draft.YoudaoKey(), x => Draft.SaveYoudaoKey(x), true, 310);
        appId.TextChanged += (s,e) => { Draft.ProtectedYoudaoKey = ""; youdaoKey.Clear(); };
        var language = new JadeSelect(YoudaoTranslation.Names) {
            SelectedIndex = Math.Max(0, Array.IndexOf(YoudaoTranslation.Languages, Draft.YoudaoLanguage))
        };
        language.SelectedIndexChanged += (s,e) => Draft.YoudaoLanguage = YoudaoTranslation.Languages[language.SelectedIndex];
        Row("默认目标语言", language);
        ServiceProbe("验证有道连接", async (settings, picture, cancel) =>
        {
            await YoudaoTranslation.Translate(picture, settings.YoudaoAppId, settings.YoudaoKey(),
                                              settings.YoudaoLanguage, cancel);
        });
        Info("验证会发送内置测试图片。密钥受当前 Windows 账户保护，导出配置时会排除密钥。");
    }

    void ServiceProbe(string label, Func<Preferences, Bitmap, CancellationToken, Task> check)
    {
        var button = new SoftButton { Text = "验证", AccessibleName = label };
        Row(label, button);
        button.Click += async (s,e) =>
        {
            button.Enabled = false;
            button.Text = "正在验证…";
            using (var cancel = new CancellationTokenSource())
            {
                EventHandler disposed = (owner, args) => cancel.Cancel();
                button.Disposed += disposed;
                try
                {
                    using (var sample = new Bitmap(410, 100))
                    using (var g = Graphics.FromImage(sample))
                    using (var font = new Font("Arial", 25, FontStyle.Bold))
                    {
                        g.Clear(Color.White);
                        g.DrawString("FLYPIN 8246", font, Brushes.Black, 14, 18);
                        await check(Draft.Copy(), sample, cancel.Token);
                    }
                    if (!button.IsDisposed) button.Text = "验证通过";
                }
                catch (Exception ex)
                {
                    if (!button.IsDisposed)
                    {
                        button.Text = "重新验证";
                        JadeDialog.Show(this, ex.Message, label);
                    }
                }
                finally
                {
                    button.Disposed -= disposed;
                    if (!button.IsDisposed) button.Enabled = true;
                }
            }
        };
    }
}
