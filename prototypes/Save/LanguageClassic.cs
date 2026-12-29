using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace FlyPin.Desktop;

internal sealed partial class LanguageWindow
{
    private void StyleCommands(params Button[] actions)
    {
        // Fluent's accent class and default top alignment otherwise override
        // the colors and vertical centering of the 1.0.1 command row.
        foreach (var action in actions)
        {
            bool primary = action == submit;
            action.HorizontalContentAlignment = HorizontalAlignment.Center;
            action.VerticalContentAlignment = VerticalAlignment.Center;
            action.Bind(Button.BackgroundProperty,action.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
            action.Bind(Button.ForegroundProperty,action.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
            action.Bind(Button.BorderBrushProperty,action.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinEdge"));
        }
    }

    private void SetupClassicTranslation()
    {
        Title = "翻译";
        ClassicCaptureFields.Apply(this);
        Width = 810; Height = 465 + 41; MinWidth = 670; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        language.SelectedIndex = LanguageService.Current.Language;
        language.Width = 150;
        var languageLabel = new TextBlock { Text = "目标语言", VerticalAlignment = VerticalAlignment.Center };
        language.Height = 34;
        language.Name = "translationLanguage";
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { languageLabel, language } };
        using var source = snapshot();
        var original = SaveWindow.TranslationPreview(source);
        var image = new Image { Name = "translationPreview", Source = original, Stretch = Stretch.Uniform };
        Avalonia.Automation.AutomationProperties.SetName(image,"翻译图片预览");
        var layer = new ComboBox { ItemsSource = new[] { "原图", "译文覆盖" }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        layer.SelectionChanged += (_, _) => image.Source = layer.SelectedIndex == 1 && overlay != null ? overlay.Translated : original;
        layer.Height = 35;
        layer.Name = "translationLayer";
        Grid.SetRow(layer, 1);
        var images = new Grid { RowDefinitions = new("*,35"), Children = { image, layer } };
        images.Bind(Panel.BackgroundProperty,images.GetResourceObservable("FlyPinNight"));
        result.Name = "translationResult";
        Grid.SetColumn(result, 1);
        SaveWindow.ConfigureEditor(result);
        result.IsReadOnly = true;
        result.Text = "选择目标语言。开始翻译后会将当前截图发送至已配置的服务。";
        var body = new Grid { ColumnDefinitions = new("57*,43*"), ColumnSpacing = 8, Children = { images, result } };
        var read = new Button { Content = "朗读", Width = 89, IsEnabled = false };
        BindReading(read);
        StyleCommands(submit,copy,read,saveOverlay);
        submit.Width = 126;
        submit.Content = "开始翻译";
        copy.Content = "复制译文";
        copy.Width = 105;
        saveOverlay.Content = "保存覆盖图…";
        saveOverlay.IsVisible = true;
        saveOverlay.Width = 128;
        submit.Name = "sendTranslation"; copy.Name = "copyTranslation";
        read.Name = "readTranslation"; saveOverlay.Name = "saveOverlay";
        submit.Height = copy.Height = read.Height = saveOverlay.Height = 36;
        var actions = new WrapPanel { ItemSpacing = 8, Margin = new Thickness(0,5,0,0),
            Children = { submit, copy, read, saveOverlay } };
        Grid.SetRow(body, 1); Grid.SetRow(feedback, 2); Grid.SetRow(actions, 3);
        var layout = new Grid { RowDefinitions = new("46,*,Auto,48"),
            Children = { head, body, feedback, actions } };
        Grid.SetRow(layout,1);
        Content = new Grid { Margin = new Thickness(12), RowDefinitions = new("41,*"),
            Children = { SaveWindow.ClassicTitleStrip("翻译"),layout } };
        saveOverlay.Click += async (_, _) => await SaveTranslation(PickTranslation);
        copy.Click += async (_, _) => await CopyResult(false);
        submit.Click += async (_, _) =>
        {
            if (closed || savingOverlay != null) return;
            if (active != null) { active.Cancel(); return; }
            if (!LanguageService.Current.Ready)
            {
                submit.IsEnabled=false;
                try
                {
                    var selected=await LanguageService.ForRequest();
                    if (closed) return;
                    if (!selected.Ready && editor != null && await editor.ConfigureTranslation(this))
                        language.SelectedIndex = LanguageService.Current.Language;
                }
                catch (Exception error) { if (!closed) feedback.Text=error.Message; return; }
                finally { if (!closed) submit.IsEnabled=true; }
                if (closed || !LanguageService.Current.Ready) return;
            }
            stopSpeech?.Invoke();
            var target = LanguageService.Current with { Language = language.SelectedIndex };
            using var job = active = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            layer.SelectedIndex = 0;
            overlay?.Dispose();
            overlay = null;
            spokenLanguage = null;
            result.Text = "正在翻译…";
            language.IsEnabled = read.IsEnabled = copy.IsEnabled = layer.IsEnabled = saveOverlay.IsEnabled = false;
            submit.Content = "取消翻译";
            feedback.Text = "正在翻译…";
            try
            {
                using var pixels = snapshot();
                var reply = await target.WithOverlay(pixels, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (closed) return;
                ShowTranslatedText(reply.Text);
                spokenLanguage = target.Language;
                copy.IsEnabled = read.IsEnabled = true;
                archive?.Save(ArchiveTrigger.Translate, pixels);
                if (reply.Blocks.Length > 0)
                {
                    await RenderOverlay(pixels, reply.Blocks, job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if (closed || overlay == null) return;
                    layer.IsEnabled = true;
                    layer.SelectedIndex = 1;
                }
                feedback.Text = overlay != null ? "翻译完成。" :
                    target.Custom ? "译文已就绪。" : "已翻译，未返回可用的文字位置。";
            }
            catch (OperationCanceledException)
            {
                if (closed) return;
                feedback.Text = "已停止或请求超时。";
                if (!copy.IsEnabled) result.Text = feedback.Text;
            }
            catch (Exception e)
            {
                if (closed) return;
                if (copy.IsEnabled) feedback.Text = "译文可用，覆盖图生成失败。";
                else
                {
                    feedback.Text = e is IOException or InvalidDataException or ArgumentException ? e.Message : "无法完成翻译，请检查服务连接。";
                    result.Text = feedback.Text;
                }
            }
            finally
            {
                active = null;
                if (!closed)
                {
                    language.IsEnabled = true;
                    saveOverlay.IsEnabled = layer.IsEnabled = overlay != null;
                    submit.Content = "开始翻译";
                }
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (active != null) active.Cancel(); else Close();
            e.Handled = true;
        };
        Closed += (_, _) =>
        {
            closed = true;
            active?.Cancel(); savingOverlay?.Cancel();
            image.Source = null;
            original.Dispose();
            overlay?.Dispose();
            overlay = null;
        };
    }
}
