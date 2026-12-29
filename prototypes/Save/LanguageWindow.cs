using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class SpeechButton
{
    internal static Action Bind(Button button, Func<string> read, TextBlock status, Window owner,
        Func<int?>? language = null, Func<string, int?, CancellationToken, Task>? speak = null,
        Func<string, Task>? windowsError = null)
    {
        CancellationTokenSource? active = null;
        owner.Closed += (_, _) => active?.Cancel();
        button.Click += async (_, _) =>
        {
            if (active != null) { active.Cancel(); return; }
            string text = read();
            if (string.IsNullOrWhiteSpace(text)) { status.Text = "请先输入或选中要朗读的文字。"; return; }
            using var stop = active = new CancellationTokenSource();
            string? alert = null;
            button.Content = "停止朗读";
            try { await (speak ?? DesktopSpeech.ReadAsync)(text, language?.Invoke(), stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (stop.IsCancellationRequested) return;
                status.Text = error.Message;
                if (error is DesktopSpeech.WindowsSpeechError) alert = error.Message;
            }
            finally { active = null; button.Content = "朗读"; }
            if (alert != null && windowsError != null && owner.IsVisible)
            {
                try { await windowsError(alert); }
                catch (Exception) { /* Keep the visible inline feedback if the dialog cannot open. */ }
            }
        };
        return () => active?.Cancel();
    }
}

public partial class SaveWindow
{
    private bool imageLanguageOpen;

    private async void TranslateImage(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (closed || imageLanguageOpen || !IsEnabled) return;
        if (source == null) { Report("请先截图或打开一张图片。"); return; }
        imageLanguageOpen = true;
        try
        {
            // CurrentPixels may share the editor's buffer. Freeze the selected
            // image now, including rotation and flips, even if a new capture arrives.
            using var snapshot = FreezeImage();
            var dialog = new LanguageWindow("", () => snapshot.Copy()
                ?? throw new IOException("无法读取截图副本。"), this, currentArchive, LanguageTask.Overlay);
            await ShowSettingsDialog(dialog, this);
        }
        catch (Exception error) { if (!closed) Report("无法打开翻译与提取。" + error.Message); }
        finally { imageLanguageOpen = false; }

        SKBitmap FreezeImage()
        {
            using var pixels = CurrentPixels();
            return pixels?.Copy() ?? throw new IOException("无法复制当前图片。");
        }
    }


}

internal sealed partial class OcrWindow
{
    private bool languageOpen;

    private SKBitmap Upright()
    {
        int w = image.Width, h = image.Height;
        var result = rotation % 2 == 0 ? new SKBitmap(w, h) : new SKBitmap(h, w);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.White);
            canvas.Translate(result.Width / 2f, result.Height / 2f);
            canvas.RotateDegrees(rotation * 90);
            canvas.DrawImage(image, -w / 2f, -h / 2f);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private async void OpenLanguageTools()
    {
        if (closed || languageOpen || !IsEnabled) return;
        languageOpen = true;
        try
        {
            var host = Owner as SaveWindow;
            string text = string.IsNullOrEmpty(editor.SelectedText) ? Result : editor.SelectedText;
            var dialog = new LanguageWindow(text, Upright, host, Archive);
            if (host != null) await host.ShowSettingsDialog(dialog, this);
            else await dialog.ShowDialog(this);
        }
        catch (Exception error) { if (!closed) status.Text = error.Message; }
        finally { languageOpen = false; }
    }
}

internal sealed partial class LanguageWindow : Window
{
    private readonly ComboBox mode = new() { ItemsSource = new[] { "翻译文字", "覆盖译文", "公式转 LaTeX", "版面转 Markdown" },
        MinWidth = 164 };
    private readonly ComboBox language = new() { ItemsSource = new[] { "简体中文", "繁體中文", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语" },
        SelectedIndex = 0, MinWidth = 115 };
    private readonly TextBox endpoint = new() { PlaceholderText = "完整接口地址  https://…/v1/chat/completions" };
    private readonly TextBox model = new() { PlaceholderText = "模型名称", Text = QuestionWindow.ReadModel() };
    private readonly TextBox secret = new() { PasswordChar = '●', PlaceholderText = "密钥（可选，仅本窗口）" };
    private readonly TextBox sourceText = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 90,
        PlaceholderText = "输入要翻译的文字" };
    private readonly TextBox result = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        IsReadOnly = true, PlaceholderText = "结果显示在这里" };
    private readonly TextBlock note = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button submit = new() { HotKey = new KeyGesture(Key.Enter, KeyModifiers.Control) };
    private readonly Button copy = new() { Content = "复制文字", IsEnabled = false };
    private readonly Button pin = new() { Content = "贴出译图", IsVisible = false };
    private readonly Button copyImage = new() { Content = "复制图片", IsVisible = false };
    private readonly Func<SKBitmap> snapshot;
    private readonly SaveWindow? editor;
    private readonly SaveWindow.ArchiveTicket? archive;
    private CancellationTokenSource? active;
    private bool closed;
    private int? spokenLanguage;
    private Action? stopSpeech;
    internal Func<string, int?, CancellationToken, Task> Speaker { get; init; } = DesktopSpeech.ReadAsync;

    private void ShowTranslatedText(string text)
    {
        result.Text = text;
        // A selection is meaningful only in its own reply. Do not read or
        // copy the previous reply's character range from the next translation.
        result.SelectionStart = result.SelectionEnd = result.CaretIndex = 0;
    }

    private void BindReading(Button read) => stopSpeech = SpeechButton.Bind(read,
        () => string.IsNullOrEmpty(result.SelectedText) ? result.Text ?? "" : result.SelectedText,
        feedback, this, () => spokenLanguage, (text, target, cancel) => Speaker(text, target, cancel),
        editor == null ? null : message => editor.ShowClassicMessage(this,"Windows 朗读",message));

    internal LanguageWindow(string text, Func<SKBitmap> snapshot, SaveWindow? editor,
        SaveWindow.ArchiveTicket? archive = null, LanguageTask? initialMode = null)
    {
        this.snapshot = snapshot;
        this.editor = editor;
        this.archive = archive;
        DesktopTheme.StyleDialog(this);
        if (initialMode == LanguageTask.Overlay)
        {
            SetupClassicTranslation();
            return;
        }
        if (initialMode == LanguageTask.Formula)
        {
            SetupClassicVision();
            return;
        }
        Title = "翻译与提取";
        Width = 680; Height = 650; MinWidth = 545; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        sourceText.Text = text;
        SaveWindow.ConfigureEditor(sourceText);
        SaveWindow.ConfigureEditor(result);
        var fields = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10, Children = { model, secret } };
        Grid.SetColumn(secret, 1);
        var settings = new StackPanel { Spacing = 8, Children = {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { mode, language, submit } },
            endpoint, fields, note, sourceText
        }};
        var content = BuildOverlayPreview();
        var read = new Button { Content = "朗读" };
        BindReading(read);
        var dismiss = new Button { Content = "关闭", IsCancel = true };
        var actions = new WrapPanel { Children = { copy, read, copyImage, pin, saveOverlay, dismiss } };
        foreach (var item in actions.Children) item.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetRow(content, 1); Grid.SetRow(feedback, 2); Grid.SetRow(actions, 3);
        Content = new Grid { Margin = new Thickness(18), RowDefinitions = new("Auto,*,Auto,Auto"),
            RowSpacing = 10, Children = { settings, content, feedback, actions } };
        submit.Classes.Add("accent");
        DesktopKeys.AddMacCommand(this, submit, Key.Enter);
        submit.Click += async (_, _) => await Submit();
        dismiss.Click += (_, _) => Close();
        mode.SelectionChanged += (_, _) => UpdateMode();
        mode.SelectedIndex = initialMode is { } initial ? (int)initial : string.IsNullOrWhiteSpace(text) ? 1 : 0;
        UpdateMode();
        endpoint.TextChanging += (_, _) => secret.Clear();
        copy.Click += async (_, _) => await CopyResult(false);
        copyImage.Click += async (_, _) => await CopyResult(true);
        pin.Click += (_, _) =>
        {
            try { if (overlay != null) editor?.PinTranslation(overlay.Png, result.Text); }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        Opened += (_, _) => endpoint.Focus();
        Closed += (_, _) => { closed = true; active?.Cancel(); savingOverlay?.Cancel(); secret.Clear(); SetOverlay(null); };
    }

    private void UpdateMode()
    {
        bool textOnly = mode.SelectedIndex == 0;
        language.IsVisible = mode.SelectedIndex <= 1;
        sourceText.IsVisible = textOnly;
        note.Text = textOnly
            ? "只发送下方文字给指定模型。接口和密钥不会保存。"
            : "将发送当前整张图片给指定的视觉模型，包含原图中的全部内容。接口和密钥不会保存。";
        submit.Content = textOnly ? "发送文字" : "发送图片";
    }

    private async Task CopyResult(bool picture)
    {
        try
        {
#if CLASSIC_NATIVE
            if (!picture && TestResultOutput != null)
            {
                await TestResultOutput(result.Text ?? "");
                return;
            }
#endif
            var board = Clipboard ?? throw new IOException("剪贴板不可用。");
            if (picture && overlay != null)
            {
                using var stream = new MemoryStream(overlay.Png, writable: false);
                await board.SetBitmapAsync(new Bitmap(stream));
            }
            else await board.SetTextAsync(result.Text ?? "");
            feedback.Text = picture ? "已复制译图。" : "已复制文字。";
        }
        catch (Exception error) { feedback.Text = error.Message; }
    }

    private async Task Submit()
    {
        if (closed || savingOverlay != null) return;
        if (active != null) { active.Cancel(); return; }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = stop.Token;
        try
        {
            var connection = ChatConnection.Create(endpoint.Text ?? "", model.Text ?? "", secret.Text ?? "");
            var task = (LanguageTask)mode.SelectedIndex;
            string lang = language.SelectedItem as string ?? "简体中文";
            string text = sourceText.Text ?? "";
            bool plain = task == LanguageTask.Translate;
            if (plain && (string.IsNullOrWhiteSpace(text) || text.Length > 100000))
                throw new IOException("请输入 1 到 100000 个字符。");
            stopSpeech?.Invoke();
            active = stop;
            saveOverlay.IsEnabled = copyImage.IsEnabled = pin.IsEnabled = false;
            mode.IsEnabled = language.IsEnabled = sourceText.IsEnabled =
                endpoint.IsEnabled = model.IsEnabled = secret.IsEnabled = false;
            submit.Content = "停止";
            feedback.Text = "正在处理，可点击停止…";
            using var pixels = plain ? null : snapshot();
            ChatImage[] pictures = pixels == null ? [] :
                [await Task.Run(() => ChatImage.Encode(pixels, singleFrame: task == LanguageTask.Overlay), token)];
            string instruction = LanguageTasks.Prompt(task, lang);
            object[] messages = [new { role = "system", content = instruction }, ChatClient.User(plain ? text : "处理这张图。", pictures)];
            token.ThrowIfCancellationRequested();
            if (archive != null && task is LanguageTask.Translate or LanguageTask.Overlay)
            {
                // Plain translation keeps the associated screenshot local only.
                if (pixels != null) archive.Save(ArchiveTrigger.Translate, pixels);
                else archive.SaveView(ArchiveTrigger.Translate, snapshot);
            }
            var answer = await ChatClient.Complete(connection, messages,
                instruction.Length + (plain ? text.Length : pictures[0].EncodedLength), new Progress<string>(), token);
            token.ThrowIfCancellationRequested();
            if (closed) return;
            if (task == LanguageTask.Overlay && pixels != null)
            {
                var blocks = LanguageTasks.ParseOverlay(answer, pixels.Width, pixels.Height);
                if (blocks.Length == 0) throw new IOException("没有找到可翻译的文字。");
                spokenLanguage = language.SelectedIndex;
                ShowTranslatedText(string.Join(Environment.NewLine, blocks.Select(b => b.Text)));
                SetOverlay(null);
                copy.IsEnabled = true;
                await RenderOverlay(pixels, blocks, token);
            }
            else
            {
                SetOverlay(null);
                spokenLanguage = plain ? language.SelectedIndex : null;
                ShowTranslatedText(answer);
                copy.IsEnabled = true;
            }
            if (!closed) feedback.Text = "处理完成。";
        }
        catch (OperationCanceledException) { if (!closed) feedback.Text = "已停止或请求超时，可重试。"; }
        catch (Exception error)
        {
            if (!closed) feedback.Text = error is IOException or InvalidDataException or ArgumentException
                ? error.Message : "模型请求失败，请检查网络、接口和模型名称。";
        }
        finally
        {
            active = null;
            if (!closed)
            {
                saveOverlay.IsEnabled = copyImage.IsEnabled = pin.IsEnabled = overlay != null;
                mode.IsEnabled = language.IsEnabled = sourceText.IsEnabled =
                    endpoint.IsEnabled = model.IsEnabled = secret.IsEnabled = true;
                UpdateMode();
            }
        }
    }
}
