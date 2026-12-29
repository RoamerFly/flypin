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
            ActionRow("验证只发送内置测试图", draft.Translation.Custom ? "验证翻译连接" : "验证有道连接", async () =>
            {
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                using var image = LanguageService.Sample();
                Feedback("正在验证翻译服务…");
                _ = await draft.Translation.Translate(image, cancel.Token);
                Feedback("验证通过。");
            });
            Info("配置后，点击选区翻译会将截图发送至所选服务。连接和密钥只在本次运行中使用，导出不含密钥。");
        }
    }
}
