using Avalonia.Controls;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed partial class PreferenceEditor
    {
        private void Services()
        {
            Group("截图问答与视觉识别");
            var connection = new VisionConnection(host,draft.VisionAddress,draft.Model,draft.VisionKey);
            connection.Changed += () =>
            {
                draft.VisionAddress = connection.Endpoint;
                draft.Model = connection.Model;
                draft.VisionKey = connection.Key;
            };
            view.Rows.Children.Add(connection);
            Field("统一要求", draft.Instructions, s => draft.Instructions = s, 4000, true);
            Info("配置接口后，新问答会自动发送问答截图及统一要求。文字草稿和粘贴图片需另行发送。");
            Group("截图翻译");
            Select("翻译服务", ["有道图片翻译", "自定义视觉接口"], draft.Translation.Custom ? 1 : 0, index =>
            {
                if ((index == 1) == draft.Translation.Custom) return;
                var offset = view.Body.Offset;
                draft.RememberTranslation = null;
                draft.Translation = draft.Translation with { Custom = index == 1 };
                Display(page);
                view.Body.Offset = offset;
            });
            TextBox? secret = null;
            if (draft.Translation.Custom)
            {
                Field("翻译接口完整地址", draft.Translation.Address, text =>
                {
                    if (text.Trim() == draft.Translation.Address) return;
                    draft.Translation = draft.Translation with { Address = text.Trim(), Token = "" };
                    secret?.Clear();
                }, 4096);
                Field("翻译模型名", draft.Translation.Model, s => draft.Translation = draft.Translation with { Model = s.Trim() }, 512);
                secret = Field("翻译 API Key", draft.Translation.Token,
                    s => draft.Translation = draft.Translation with { Token = s }, 4096, secret: true);
                Info("接口须兼容 Chat Completions，模型须支持图片输入。");
            }
            else
            {
                Field("有道 App ID", draft.Translation.AppId, text =>
                {
                    if (text.Trim() == draft.Translation.AppId) return;
                    draft.Translation = draft.Translation with { AppId = text.Trim(), YoudaoKey = "" };
                    secret?.Clear();
                }, 256);
                secret = Field("有道应用密钥", draft.Translation.YoudaoKey,
                    s => draft.Translation = draft.Translation with { YoudaoKey = s }, 4096, secret: true);
            }
            Select("默认目标语言", LanguageService.Names, draft.Translation.Language,
                i => draft.Translation = draft.Translation with { Language = i });
            var verify = new Button { Content="验证" };
            Row(draft.Translation.Custom ? "验证翻译连接" : "验证有道连接",verify);
            verify.Click += async (_,_) =>
            {
                if (!verify.IsEnabled) return;
                var service=draft.Translation;
                verify.IsEnabled=false;
                verify.Content="正在验证…";
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                void Stop(object? sender,Avalonia.VisualTreeAttachmentEventArgs args)=>cancel.Cancel();
                verify.DetachedFromVisualTree+=Stop;
                try
                {
                    using var image = LanguageService.Sample();
                    Feedback("正在验证翻译服务…");
                    await service.Translate(image,cancel.Token);
                    if (!view.IsVisible || !verify.IsEffectivelyVisible) return;
                    bool unchanged=service==draft.Translation;
                    verify.Content=unchanged ? "验证通过" : "重新验证";
                    Feedback(unchanged ? "验证通过。" : "连接已变化，请重新验证。");
                }
                catch (Exception error)
                {
                    if (!view.IsVisible || !verify.IsEffectivelyVisible) return;
                    verify.Content="重新验证";
                    Feedback(error is IOException or InvalidDataException or ArgumentException or InvalidOperationException
                        ? error.Message : "验证失败，请检查翻译服务后重试。");
                }
                finally { verify.DetachedFromVisualTree-=Stop; verify.IsEnabled=true; }
            };
            var remember=new CheckBox { Content="在本机记住当前翻译连接", IsChecked=draft.RememberTranslation==true };
            var forget=new CheckBox { Content="删除本机保存的当前翻译连接",IsChecked=draft.RememberTranslation==false };
            remember.Click+=(_,_)=>{ forget.IsChecked=false; draft.RememberTranslation=remember.IsChecked==true ? true : null; };
            forget.Click+=(_,_)=>{ remember.IsChecked=false; draft.RememberTranslation=forget.IsChecked==true ? false : null; };
            view.Rows.Children.Add(remember);
            if (File.Exists(Path.Combine(Data,QuestionVault.TranslationRef(draft.Translation.Custom))))
            {
                ActionRow("读取当前服务的本机连接","载入翻译连接",async () =>
                {
                    var current=draft.Translation;
                    string profile=Data;
                    var loaded=await Task.Run(()=>QuestionVault.ReadTranslation(profile,current));
                    if (!ReferenceEquals(current,draft.Translation) || profile!=Data || page!="视觉识别") return;
                    if (ReferenceEquals(loaded,current)) throw new IOException("本机没有保存该翻译连接。");
                    var offset=view.Body.Offset;
                    draft.Translation=loaded;
                    draft.RememberTranslation=null;
                    Display(page);
                    view.Body.Offset=offset;
                    Feedback("已载入翻译连接。点击应用设置后使用。");
                });
                view.Rows.Children.Add(forget);
            }
            Info("验证只发送内置测试图。默认仅本次使用。勾选记住后请先应用设置，再切换服务。连接由系统凭据库保护，下次主动翻译时载入。导出不含密钥。");
        }
    }
}
