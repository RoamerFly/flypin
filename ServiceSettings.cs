using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class SettingsWindow
{
    internal void FocusTranslation(Rectangle selection)
    {
        Display("视觉识别");
        StartPosition = FormStartPosition.Manual;
        var work = Screen.FromRectangle(selection).WorkingArea;
        Location = new Point(work.Left + Math.Max(0, (work.Width - Width) / 2),
                             work.Top + Math.Max(0, (work.Height - Height) / 2));
        TopMost = true;
        Shown += (s, e) => {
            BringToFront();
            Activate();
            foreach (Control row in rows.Controls)
                if (row.Text == "截图翻译")
                {
                    rows.AutoScrollPosition = new Point(0, Math.Max(0, row.Top - rows.AutoScrollPosition.Y - 8));
                    break;
                }
        };
    }

    void ServiceRows()
    {
        Group("截图问答与视觉识别");
        var connection=new VisionConnection(Draft.VisionEndpoint,Draft.VisionModel,Draft.VisionKey());
        connection.Changed+=()=>{
            Draft.VisionEndpoint=connection.Endpoint;
            Draft.VisionModel=connection.Model;
            Draft.SaveVisionKey(connection.Key);
        };
        rows.Controls.Add(connection);
        Group("截图翻译");
        var provider=new JadeSelect("有道图片翻译","自定义视觉接口") {AccessibleName="翻译服务",SelectedIndex=Draft.CustomTranslation ? 1 : 0};
        provider.SelectedIndexChanged+=(s,e)=>{
            Draft.CustomTranslation=provider.SelectedIndex==1;
            BeginInvoke((Action)(()=>{if(!IsDisposed && page=="视觉识别") Display(page);}));
        };
        Row("翻译服务",provider);
        if(Draft.CustomTranslation)
        {
            var endpoint=TextRow("翻译接口完整地址",Draft.TranslationAddress,x=>Draft.TranslationAddress=x,false,310);
            TextRow("翻译模型名",Draft.TranslationModel,x=>Draft.TranslationModel=x,false,310);
            var key=TextRow("翻译 API Key",Draft.TranslationKey(),x=>Draft.SaveTranslationKey(x),true,310);
            endpoint.TextChanged+=(s,e)=>{Draft.ProtectedTranslationKey="";key.Clear();};
            Info("接口须兼容 Chat Completions，模型须支持图片输入。");
        }
        else AddYoudaoCredentials();
        var language = new JadeSelect(YoudaoTranslation.Names) {
            SelectedIndex = Math.Max(0, Array.IndexOf(YoudaoTranslation.Languages, Draft.YoudaoLanguage))
        };
        language.SelectedIndexChanged += (s,e) => Draft.YoudaoLanguage = YoudaoTranslation.Languages[language.SelectedIndex];
        Row("默认目标语言", language);
        ServiceProbe(Draft.CustomTranslation ? "验证翻译连接" : "验证有道连接", async (settings, picture, cancel) =>
        {
            await ScreenshotTranslation.Translate(picture,settings,YoudaoTranslation.Service,settings.YoudaoLanguage,cancel);
        });
        Info("验证会发送内置测试图片。密钥受当前 Windows 账户保护，导出配置时会排除密钥。");
    }
    void AddYoudaoCredentials()
    {
        var appId = TextRow("有道 App ID", Draft.YoudaoAppId, x => Draft.YoudaoAppId = x, false, 310);
        var youdaoKey = TextRow("有道应用密钥", Draft.YoudaoKey(), x => Draft.SaveYoudaoKey(x), true, 310);
        appId.TextChanged += (s,e) => { Draft.ProtectedYoudaoKey = ""; youdaoKey.Clear(); };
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
