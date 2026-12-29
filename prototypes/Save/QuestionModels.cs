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
    private async Task RestoreRememberedQuestion()
    {
        string profile=Portable.Data;
        if (closed || connection!=null || configuring || !QuestionVault.HasApproval(profile)) return;
        configuring=true;
        Connect.IsEnabled=false;
        Status.Text="正在载入已保存的问答连接…";
        try
        {
            var saved=await Task.Run(()=>QuestionVault.Restore(profile));
            if (closed || !IsVisible || Portable.Data!=profile || connection!=null) return;
            if (saved==null) throw new IOException();
            connection=saved;
            Destination.Text=saved.Model+" · "+saved.Address.Host;
            ToolTip.SetTip(Destination,saved.Address.GetLeftPart(UriPartial.Authority));
            Status.Text="问答截图将发送至 "+saved.Address.Host+"。";
            allowCaptureSend=queue.Count>0 && queue.All(item=>item.Capture);
        }
        catch (Exception)
        {
            if (!closed) Status.Text="未能恢复问答连接，请检查模型设置。尚未发送。";
        }
        finally { configuring=false; if (!closed) RefreshActions(); }
    }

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
            var form = new VisionConnection(editor,connection?.Address.AbsoluteUri ?? "",model,connection?.Token ?? "");
            var hint = form.Hint;
            var remember = new CheckBox { Content = "记住模型名称", IsChecked = saved.Length > 0 };
            var store = new CheckBox { Content = "保存连接到系统凭据库", IsChecked = false };
            var load = new Button { Content = "载入已保存连接" };
            var forget = new Button { Content = "删除本机副本" };
            var credentials = new WrapPanel { Children = { store, load, forget } };
            foreach (var item in credentials.Children) item.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(store, "默认仅本次窗口使用。勾选并应用后保存地址、模型和密钥，下次主动打开问答时恢复连接。");
            var apply = new Button { Content = "使用此连接", Classes = { "accent" } };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var disclosure = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = connection == null
                ? "应用后，待发的问答截图及后续问答截图会自动发送至此服务。输入的文字和粘贴图片需另行发送。"
                : "后续问答截图会自动发至此服务。切换连接将清空已完成的对话，保留草稿。" };
            var footer = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 10 };
            Grid.SetColumn(cancel, 1);
            Grid.SetColumn(apply, 2);
            footer.Children.Add(remember);
            footer.Children.Add(cancel);
            footer.Children.Add(apply);
            var dialog = new Window { Title="问答模型连接", Width=500, CanResize=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner, SizeToContent=SizeToContent.Height,
                Content=new StackPanel { Children={
                    SaveWindow.ClassicTitleStrip("模型连接"),
                    new StackPanel { Margin=new Thickness(12,10,12,12), Spacing=8,
                        Children={ form,credentials,footer,disclosure } }
                } } };
            DesktopTheme.StyleDialog(dialog);
            bool accessing = false;
            async Task<bool> WithVault(Func<Task> action)
            {
                if (accessing || closed || !dialog.IsVisible) return false;
                accessing = true;
                form.ResetProbe();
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
                form.Load(loaded.Address.AbsoluteUri,loaded.Model,loaded.Token);
                store.IsChecked = false;
                hint.Text = "已载入。核对后点击“使用此连接”才会生效。";
            });
            forget.Click += async (_, _) =>
            {
                if (accessing || !await Confirm(dialog, "删除本机副本", "从系统凭据库删除这个资料目录的问答连接？当前窗口中的连接将保留。", "删除")) return;
                await WithVault(async () =>
                {
                    await Task.Run(() => QuestionVault.Remember(Portable.Data,null));
                    store.IsChecked = false;
                    hint.Text = "已删除本机凭据库中的连接。";
                });
            };
            dialog.Opened += (_, _) => form.FocusService();
            cancel.Click += (_, _) => dialog.Close(false);
            apply.Click += async (_, _) =>
            {
                try
                {
                    var next = form.Current();
                    if (connection != null && next != connection && (pages[0].Length > 0 || queue.Count > 0 || interruptedReply != null))
                    {
                        var detail = queue.Count > 0 ? $"保留 {queue.Count} 条排队内容，点击继续后会按顺序发往新连接。" : "保留当前草稿和待发图片。";
                        if (!await Confirm(dialog, "切换模型", $"切换到 {next.Model}（{next.Address.Host}）会清空对话和未完成回答。{detail}", "切换")) return;
                        if (closed || !dialog.IsVisible) return;
                    }
                    string modelChoice=remember.IsChecked==true ? next.Model : "";
                    if (store.IsChecked==true)
                    {
                        string profile=Portable.Data;
                        if (!await WithVault(async () =>
                        {
                            if (modelChoice!=saved) RememberModel(modelChoice);
                            try { await Task.Run(()=>QuestionVault.Remember(profile,next)); }
                            catch { if (modelChoice!=saved) RememberModel(saved); throw; }
                        })) return;
                    }
                    else if (modelChoice!=saved) RememberModel(modelChoice);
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
