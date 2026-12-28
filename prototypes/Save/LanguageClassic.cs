using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class LanguageWindow
{
    private void SetupClassicTranslation()
    {
        Title = "翻译";
        Width = 810; Height = 465; MinWidth = 670; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        language.SelectedIndex = LanguageService.Current.Language;
        language.Width = 150;
        var languageLabel = new TextBlock { Text = "目标语言", VerticalAlignment = VerticalAlignment.Center };
        var service = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var settings = new Button { Content = "设置翻译服务…", IsVisible = editor != null };
        var head = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto"), ColumnSpacing = 8,
            Children = { languageLabel, language, service, settings } };
        Grid.SetColumn(language, 1); Grid.SetColumn(service, 2); Grid.SetColumn(settings, 3);
        using var source = snapshot();
        var original = SaveWindow.TranslationPreview(source);
        var image = new Image { Source = original, Stretch = Stretch.Uniform };
        var layer = new ComboBox { ItemsSource = new[] { "原图", "译文覆盖" }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        layer.SelectionChanged += (_, _) => image.Source = layer.SelectedIndex == 1 && overlay != null ? overlay.Translated : original;
        Grid.SetRow(layer, 1);
        var images = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 6, Children = { image, layer } };
        Grid.SetColumn(result, 1);
        SaveWindow.ConfigureEditor(result);
        result.IsReadOnly = true;
        result.Text = "选择目标语言。开始翻译后会将当前截图发送至已配置的服务。";
        var body = new Grid { ColumnDefinitions = new("57*,43*"), ColumnSpacing = 8, Children = { images, result } };
        var read = new Button { Content = "朗读", Width = 89, IsEnabled = false };
        BindReading(read);
        submit.Classes.Add("accent");
        submit.Width = 126;
        submit.Content = "开始翻译";
        copy.Content = "复制译文";
        copy.Width = 105;
        saveOverlay.Content = "保存覆盖图…";
        saveOverlay.IsVisible = true;
        saveOverlay.Width = 128;
        var actions = new WrapPanel { ItemSpacing = 8, Children = { submit, copy, read, saveOverlay } };
        Grid.SetRow(body, 1); Grid.SetRow(feedback, 2); Grid.SetRow(actions, 3);
        Content = new Grid { Margin = new Thickness(12), RowSpacing = 8, RowDefinitions = new("Auto,*,Auto,Auto"),
            Children = { head, body, feedback, actions } };

        void Refresh()
        {
            var selected = LanguageService.Current;
            service.Text = selected.Ready ? selected.ToString() : "尚未配置翻译服务";
            language.SelectedIndex = selected.Language;
        }
        Refresh();
        settings.Click += async (_, _) =>
        {
            if (editor != null && await editor.ConfigureTranslation(this)) Refresh();
        };
        saveOverlay.Click += async (_, _) => await SaveTranslation(PickTranslation);
        copy.Click += async (_, _) => await CopyResult(false);
        submit.Click += async (_, _) =>
        {
            if (closed || savingOverlay != null) return;
            if (active != null) { active.Cancel(); return; }
            if (!LanguageService.Current.Ready)
            {
                if (editor != null && await editor.ConfigureTranslation(this)) Refresh();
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
            settings.IsEnabled = language.IsEnabled = read.IsEnabled = copy.IsEnabled = layer.IsEnabled = saveOverlay.IsEnabled = false;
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
                    settings.IsEnabled = language.IsEnabled = true;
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
