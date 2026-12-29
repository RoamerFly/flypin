using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed partial class LanguageWindow
{
    private void SetupClassicVision()
    {
        ClassicCaptureFields.Apply(this);
        Bind(BackgroundProperty,this.GetResourceObservable("FlyPinPanel"));
        Title = "视觉识别";
        // AuroraWindow.OnLoad added its 41px banner to the 630x480 content.
        Width = 630; Height = 480 + 41;
        MinWidth = 430; MinHeight = 382;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        mode.ItemsSource = new[] { "数学公式 → LaTeX", "版面 → Markdown" };
        mode.SelectedIndex = 0;
        mode.HorizontalAlignment = HorizontalAlignment.Stretch;
        var configured = LanguageService.Vision;
        endpoint.Text = configured?.Address.AbsoluteUri ?? "http://127.0.0.1:1234/v1/chat/completions";
        model.Text = configured?.Model ?? "";
        secret.Text = configured?.Token ?? "";
        endpoint.TextChanging += (_,_) => secret.Clear();
        var layout = new Grid { Margin = new Thickness(12), ColumnDefinitions = new("120,*"),
            RowDefinitions = new("38,38,38,38,38,*,42") };
        Control[] fields = [mode,endpoint,model,secret];
        string[] labels = ["任务","接收图片的接口","模型名","API Key"];
        for (int i=0;i<fields.Length;i++)
        {
            var label = new TextBlock { Text = labels[i], VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label,i);
            var field = fields[i];
            field.Margin = new Thickness(3);
            Grid.SetColumn(field,1); Grid.SetRow(field,i);
            layout.Children.Add(label); layout.Children.Add(field);
        }
        SaveWindow.ConfigureEditor(result);
        result.IsReadOnly = false;
        result.TextWrapping = TextWrapping.NoWrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(result,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(result,Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        result.Text = "确认地址后点击发送。接收方将获得当前截图。";
        Grid.SetRow(result,5); Grid.SetColumnSpan(result,2);
        layout.Children.Add(result);
        submit.HotKey = null;
        submit.Content = "发送截图并识别";
        StyleCommands(submit,copy);
        submit.Width = 155; submit.Height = 36;
        copy.Content = "复制结果"; copy.Width = 100; copy.Height = 36;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { submit,copy } };
        Grid.SetRow(footer,6); Grid.SetColumnSpan(footer,2);
        layout.Children.Add(footer);
        Grid.SetRow(layout,1);
        Content = new Grid { RowDefinitions = new("41,*"),
            Children = { SaveWindow.ClassicTitleStrip("视觉识别"),layout } };
        submit.Click += async (_,_) => await SubmitVision();
        copy.Click += async (_,_) => { if (!string.IsNullOrEmpty(result.Text)) await CopyResult(false); };
        Closed += (_,_) => { closed = true; active?.Cancel(); secret.Clear(); };
    }

    private async Task SubmitVision()
    {
        if (closed || active != null) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        active = request;
        submit.IsEnabled = copy.IsEnabled = mode.IsEnabled = endpoint.IsEnabled = model.IsEnabled = secret.IsEnabled = false;
        try
        {
            var connection = ChatConnection.Create(endpoint.Text ?? "",model.Text ?? "",secret.Text ?? "");
            var task = mode.SelectedIndex == 1 ? LanguageTask.Layout : LanguageTask.Formula;
            var prompt = LanguageTasks.Prompt(task,"");
            ShowTranslatedText("正在识别…");
            using var pixels = snapshot();
            archive?.Save(ArchiveTrigger.Ocr,pixels);
            var token = request.Token;
            var picture = await Task.Run(() => ChatImage.Encode(pixels),token);
            token.ThrowIfCancellationRequested();
            HttpClient? transport = null;
#if CLASSIC_NATIVE
            transport = TestVisionTransport ?? throw new IOException("需要离线识别替身。");
#endif
            var text = await ChatClient.Complete(connection,[ChatClient.User(prompt,[picture])],
                prompt.Length + picture.EncodedLength,new Progress<string>(),token,transport: transport);
            token.ThrowIfCancellationRequested();
            if (closed) return;
            ShowTranslatedText(text);
            copy.IsEnabled = true;
        }
        catch (OperationCanceledException) { if (!closed) ShowTranslatedText("识别请求已超时，请重试。"); }
        catch (Exception error) { if (!closed) ShowTranslatedText(error.Message); }
        finally
        {
            active = null;
            if (!closed) submit.IsEnabled = mode.IsEnabled = endpoint.IsEnabled = model.IsEnabled = secret.IsEnabled = true;
        }
    }
}
