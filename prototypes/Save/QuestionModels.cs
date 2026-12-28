using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed record QuestionModel(string Name, string? Endpoint, params string[] Models)
{
    // The 1.0.1 vision picker names and model IDs. Choosing a preset never
    // contacts its provider. An arbitrary model uses the custom address field.
    internal static readonly QuestionModel[] Presets =
    [
        new("DeepSeek", "https://api.deepseek.com/chat/completions", "deepseek-flash"),
        new("智谱 GLM", "https://open.bigmodel.cn/api/paas/v4/chat/completions", "glm-4.6v-flash", "glm-4.6v-flashx", "glm-4.6v"),
        new("OpenAI", "https://api.openai.com/v1/chat/completions", "gpt-5.4-mini", "gpt-5.4-nano"),
        new("自定义接口（兼容 OpenAI）", null)
    ];

    internal static int Find(string model, Uri? address = null)
    {
        if (model.Length == 0 && address == null) return 0;
        int index = Array.FindIndex(Presets, p => p.Models.Contains(model) &&
            (address == null || p.Endpoint == address.AbsoluteUri));
        return index >= 0 ? index : Presets.Length - 1;
    }
}

public partial class QuestionWindow
{
    private async void Configure(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || running != null) return;
        if (FullscreenFront()) { Status.Text = "请退出全屏后再配置模型连接。"; return; }
        configuring = true;
        bool sendCaptures = false;
        try
        {
            var saved = ReadModel();
            string model = connection?.Model ?? saved;
            var providers = QuestionModel.Presets;
            int initial = QuestionModel.Find(model, connection?.Address);
            var service = new ComboBox { ItemsSource = providers.Select(p => p.Name).ToArray(), SelectedIndex = initial };
            var presetModel = new ComboBox();
            var customModel = new TextBox { Text = providers[initial].Endpoint == null ? model : "", MaxLength = 512 };
            var address = new TextBox { Text = providers[initial].Endpoint == null ? connection?.Address.AbsoluteUri : null,
                PlaceholderText = "https://…/v1/chat/completions" };
            var secret = new TextBox { PasswordChar = '●', Text = connection?.Token, PlaceholderText = "仅本次窗口使用" };
            var remember = new CheckBox { Content = "记住模型名称", IsChecked = saved.Length > 0 };
            var store = new CheckBox { Content = "保存连接到系统凭据库", IsChecked = false };
            var load = new Button { Content = "载入已保存连接" };
            var forget = new Button { Content = "删除本机副本" };
            var credentials = new WrapPanel { Children = { store, load, forget } };
            foreach (var item in credentials.Children) item.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(store, "默认仅本次窗口使用。勾选并应用后保存地址、模型和密钥，下次可手动载入。");
            var verify = new Button { Content = "验证连接", Width = 112, HorizontalContentAlignment = HorizontalAlignment.Center };
            var hint = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var apply = new Button { Content = "使用此连接", Classes = { "accent" } };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var disclosure = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = connection == null
                ? "应用后，待发的问答截图及后续问答截图会自动发送至此服务。输入的文字和粘贴图片需另行发送。"
                : "后续问答截图会自动发至此服务。切换连接将清空已完成的对话，保留草稿。" };
            Grid Field(string label, Control control)
            {
                AutomationProperties.SetName(control, label);
                control.HorizontalAlignment = HorizontalAlignment.Stretch;
                var row = new Grid { ColumnDefinitions = new("104,*"), MinHeight = 42, ColumnSpacing = 8 };
                Grid.SetColumn(control, 1);
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(control);
                return row;
            }
            var serviceRow = Field("模型服务", service);
            var addressRow = Field("完整接口地址", address);
            var presetRow = Field("视觉模型", presetModel);
            var customRow = Field("视觉模型", customModel);
            var secretRow = Field("API Key", secret);
            var verifyRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(verify, 1);
            verifyRow.Children.Add(hint);
            verifyRow.Children.Add(verify);
            var footer = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 10 };
            Grid.SetColumn(cancel, 1);
            Grid.SetColumn(apply, 2);
            footer.Children.Add(remember);
            footer.Children.Add(cancel);
            footer.Children.Add(apply);
            var dialog = new Window { Title = "问答模型连接", Width = 510, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
                Content = new StackPanel { Margin = new Thickness(20), Spacing = 10,
                    Children = { serviceRow, addressRow, presetRow, customRow, secretRow, verifyRow, credentials, disclosure, footer } } };
            DesktopTheme.StyleDialog(dialog);
            QuestionModel Service() => providers[service.SelectedIndex];
            ChatConnection Current()
            {
                string url = Service().Endpoint ?? address.Text ?? "";
                string engine = Service().Endpoint == null ? customModel.Text ?? "" : presetModel.SelectedItem as string ?? "";
                if (Service().Endpoint != null && string.IsNullOrWhiteSpace(secret.Text))
                    throw new ArgumentException("请填写所选服务的 API Key。");
                return ChatConnection.Create(url, engine, secret.Text ?? "");
            }

            CancellationTokenSource? checking = null;
            void ResetProbe()
            {
                checking?.Cancel();
                checking = null;
                verify.Content = "验证连接";
                verify.IsEnabled = true;
                hint.Text = "验证只发送内置测试图。";
            }
            void SelectService(string? selected)
            {
                bool custom = Service().Endpoint == null;
                presetRow.IsVisible = !custom;
                addressRow.IsVisible = customRow.IsVisible = custom;
                presetModel.ItemsSource = Service().Models;
                presetModel.SelectedIndex = custom ? -1 : Math.Max(0, Array.IndexOf(Service().Models, selected));
                ResetProbe();
            }
            SelectService(model);
            service.SelectionChanged += (_, _) =>
            {
                if (service.SelectedIndex < 0) return;
                secret.Clear();
                SelectService(null);
            };
            address.TextChanging += (_, _) => { secret.Clear(); ResetProbe(); };
            customModel.TextChanging += (_, _) => ResetProbe();
            presetModel.SelectionChanged += (_, _) => ResetProbe();
            secret.TextChanging += (_, _) => ResetProbe();
            bool accessing = false;
            async Task<bool> WithVault(Func<Task> action)
            {
                if (accessing || closed || !dialog.IsVisible) return false;
                accessing = true;
                ResetProbe();
                var content = (Control)dialog.Content!;
                content.IsEnabled = false;
                hint.Text = "正在访问系统凭据库…";
                try { await action(); return !closed && dialog.IsVisible; }
                catch (Exception ex)
                {
                    if (!closed && dialog.IsVisible)
                        hint.Text = ex is IOException ? ex.Message : "凭据库操作失败，可取消勾选后仅在本次窗口使用。";
                    return false;
                }
                finally { accessing = false; content.IsEnabled = true; }
            }
            dialog.Closing += (_, args) => { if (accessing && !closed) args.Cancel = true; };
            load.Click += async (_, _) => await WithVault(async () =>
            {
                var loaded = await Task.Run(() => QuestionVault.Load(Portable.Data));
                if (closed || !dialog.IsVisible) return;
                int index = QuestionModel.Find(loaded.Model, loaded.Address);
                service.SelectedIndex = index;
                SelectService(loaded.Model);
                address.Text = providers[index].Endpoint == null ? loaded.Address.AbsoluteUri : "";
                customModel.Text = providers[index].Endpoint == null ? loaded.Model : "";
                secret.Text = loaded.Token;
                store.IsChecked = false;
                hint.Text = "已载入。核对后点击“使用此连接”才会生效。";
            });
            forget.Click += async (_, _) =>
            {
                if (accessing || !await Confirm(dialog, "删除本机副本", "从系统凭据库删除这个资料目录的问答连接？当前窗口中的连接将保留。", "删除")) return;
                await WithVault(async () =>
                {
                    await Task.Run(() => QuestionVault.Forget(Portable.Data));
                    store.IsChecked = false;
                    hint.Text = "已删除本机凭据库中的连接。";
                });
            };
            dialog.Closed += (_, _) => checking?.Cancel();
            dialog.Opened += (_, _) => service.Focus();
            cancel.Click += (_, _) => dialog.Close(false);
            verify.Click += async (_, _) =>
            {
                using var job = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                checking = job;
                verify.IsEnabled = false;
                hint.Text = "正在检查图片识别能力…";
                try
                {
                    await VerifyVision(Current(), job.Token);
                    if (checking != job) return;
                    verify.Content = "验证通过";
                    hint.Text = "已连接，图片识别正常。";
                }
                catch (Exception error)
                {
                    if (checking != job) return;
                    hint.Text = error is ArgumentException or InvalidDataException ? error.Message : "验证失败，请检查接口地址和连接。";
                    verify.Content = "重新验证";
                    verify.IsEnabled = true;
                }
                finally { if (checking == job) checking = null; }
            };
            apply.Click += async (_, _) =>
            {
                try
                {
                    var next = Current();
                    if (connection != null && next != connection && (pages[0].Length > 0 || queue.Count > 0 || interruptedReply != null))
                    {
                        var detail = queue.Count > 0 ? $"保留 {queue.Count} 条排队内容，点击继续后会按顺序发往新连接。" : "保留当前草稿和待发图片。";
                        if (!await Confirm(dialog, "切换模型", $"切换到 {next.Model}（{next.Address.Host}）会清空对话和未完成回答。{detail}", "切换")) return;
                        if (closed || !dialog.IsVisible) return;
                    }
                    if (store.IsChecked == true && !await WithVault(() =>
                            Task.Run(() => QuestionVault.Save(Portable.Data, next)))) return;
                    RememberModel(remember.IsChecked == true ? next.Model : "");
                    if (next != connection)
                    {
                        retryHead = false;
                        history.Clear();
                        ResetTranscript();
                        ClearInterruptedReply();
                    }
                    sendCaptures = connection == null && queue.Count > 0 && queue.All(t => t.Capture);
                    connection = next;
                    Destination.Text = next.Model + " · " + next.Address.Host;
                    ToolTip.SetTip(Destination, next.Address.GetLeftPart(UriPartial.Authority));
                    Status.Text = queue.Count > 0 && !sendCaptures ? "队列已暂停。请核对模型和排队内容，再点击继续。" :
                        "问答截图将自动发送。可继续截图或输入文字追问。";
                    RefreshActions();
                    dialog.Close(true);
                }
                catch (ArgumentException ex) { hint.Text = ex.Message; }
                catch (Exception) { hint.Text = "无法更新本机模型名称，请检查数据目录的写入权限。"; }
            };
            if (editor != null) await editor.ShowSettingsDialog(dialog, this);
            else await dialog.ShowDialog(this);
        }
        catch (Exception) { if (!closed) Status.Text = "无法打开问答模型连接。"; }
        finally { configuring = false; if (!closed) FocusDraft(); }
        if (sendCaptures && !closed)
        {
            allowCaptureSend = true;
            DrainCaptures();
        }
    }

    internal static async Task VerifyVision(ChatConnection target, CancellationToken cancel, HttpClient? transport = null)
    {
        using var sample = LanguageService.Sample();
        var image = ChatImage.Encode(sample);
        const string prompt = "Read the exact text in the supplied image. Return only the text.";
        string reply = await ChatClient.Complete(target, [ChatClient.User(prompt, [image])],
            image.EncodedLength + prompt.Length, new StreamPreview(), cancel, transport: transport);
        cancel.ThrowIfCancellationRequested();
        if (!reply.Contains("FLYPIN 8246", StringComparison.Ordinal))
            throw new InvalidDataException("已连接，但模型未正确读出测试图中的文字。");
    }
}
