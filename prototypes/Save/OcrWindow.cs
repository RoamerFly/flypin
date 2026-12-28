using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow : Window
{
    private readonly SKImage image;
    private readonly TextBox editor = new() {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16,
        Padding = new Thickness(14), PlaceholderText = "识别完成后可在此校对文字"
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button repairOcr = new() { Content = "检查与修复组件", IsVisible = false };
    private readonly Button retryOcr = new() { Content = "原方向重试", IsVisible = false };
    private bool retryTable;
    private readonly Button rotate = new() { Content = "旋转 90° 重识别" };
    private readonly Button copy = new() { Content = "复制文字", IsEnabled = false };
    private readonly CheckBox autoCopy = new() { Content = "识别后自动复制" };
    private readonly CancellationTokenSource lifetime = new();
    private int rotation;
    private bool closed;
    internal SaveWindow.ArchiveTicket? Archive { get; set; }
    internal Task Reading { get; private set; } = Task.CompletedTask;
    internal string Result => editor.Text ?? "";
    internal string Notice => status.Text ?? "";

    internal OcrWindow(SKImage snapshot, int turns, bool fromSelection = false,
        string? recovered = null, string? problem = null, bool direct = false, bool readFailed = false)
    {
        image = snapshot;
        selectionPreview = fromSelection;
        rotation = turns;
        Title = "FlyPin · 识别文字";
        Width = 700;
        Height = 430;
        MinWidth = 380;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { Margin = new Thickness(20), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14 };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var tools = new Button { Content = "翻译与提取", HotKey = new KeyGesture(Key.L, KeyModifiers.Control) };
        tools.Click += (_, _) => OpenLanguageTools();
        var speak = new Button { Content = "朗读" };
        SpeechButton.Bind(speak, () => string.IsNullOrEmpty(editor.SelectedText) ? Result : editor.SelectedText, status, this);
        repairOcr.Click += async (_, _) =>
        {
            if (!Reading.IsCompleted || !repairOcr.IsEnabled || closed) return;
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                { MainWindow: SaveWindow main }) return;
            repairOcr.IsEnabled = false;
            try { await main.ShowRuntimeRepair(this); }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
            finally { repairOcr.IsEnabled = true; }
        };
        retryOcr.Click += (_, _) =>
        {
            if (!closed && Reading.IsCompleted && retryOcr.IsVisible)
                Reading = retryTable ? RecognizeTable() : Recognize();
        };
        actions.Children.Add(repairOcr);
        actions.Children.Add(retryOcr);
        actions.Children.Add(speak);
        actions.Children.Add(tools);
        copy.Classes.Add("accent");
        table.Click += (_, _) => Reading = RecognizeTable();
        actions.Children.Add(table);
        actions.Children.Add(rotate);
        actions.Children.Add(TextExportButton());
        actions.Children.Add(copy);
        foreach (var action in actions.Children) action.Margin = new Thickness(4, 3);
        SaveWindow.ConfigureEditor(editor);
        Grid.SetRow(editor, 1);
        Grid.SetRow(actions, 2);
        if (fromSelection)
        {
            autoCopy.Content = "下次选区直接复制";
            autoCopy.IsChecked = direct;
            ToolTip.SetTip(autoCopy, "点击复制文字成功后，记住这里的选择。仅影响从选区启动的识字。");
        }
        else ToolTip.SetTip(autoCopy, "仅本窗口生效。识别或旋转重识完成后复制全文，仍可继续校对。");
        var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10, Children = { status, autoCopy } };
        Grid.SetColumn(autoCopy, 1);
        status.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(header);
        root.Children.Add(editor);
        root.Children.Add(actions);
        Content = root;
        if (recovered == null) Opened += (_, _) => Reading = Recognize();
        else
        {
            // Never run recognition twice after a failed clipboard write.
            editor.Text = recovered;
            status.Text = problem;
            if (readFailed) ShowReadFailure(problem ?? "识别未完成。");
            RefreshTextActions();
        }
        Closed += async (_, _) => {
            closed = true;
            lifetime.Cancel();
            await Reading;
            lifetime.Dispose();
            image.Dispose();
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        rotate.Click += (_, _) => { rotation = (rotation + 1) % 4; Reading = Recognize(); };
        editor.TextChanged += (_, _) => RefreshTextActions();
        bool remembered = direct;
        copy.Click += async (_, _) =>
        {
            string text = string.IsNullOrEmpty(editor.SelectedText) ? Result : editor.SelectedText;
            if (!await CopyText(text) || closed || !fromSelection) return;
            bool requested = autoCopy.IsChecked == true;
            if (requested == remembered) return;
            try
            {
                OcrCopyPreference.Write(Portable.Data, requested);
                remembered = requested;
                status.Text = requested ? "已复制。下次选区识字后直接复制全文。" : "已复制。下次选区识字会先打开校对窗口。";
            }
            catch (Exception error) { status.Text = "已复制，未能保存设置。" + error.Message; }
        };
    }

    private void ShowReadFailure(string message, bool asTable = false)
    {
        if (closed) return;
        status.Text = message;
        retryTable = asTable;
        retryOcr.IsVisible = true;
        repairOcr.IsVisible = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
            { MainWindow: SaveWindow };
        RefreshTextActions();
    }

    private void RefreshTextActions()
    {
        if (retryOcr.IsVisible)
            retryOcr.Content = retryTable ? "重试表格识别" : Result.Length == 0 ? "原方向重试" : "重新识别并替换文字";
        copy.IsEnabled = !editor.IsReadOnly && !string.IsNullOrWhiteSpace(Result);
        exportText.IsEnabled = copy.IsEnabled && !exportingText;
    }

    private readonly bool selectionPreview;

    private async Task<bool> CopyText(string text)
    {
        try
        {
            var board = Clipboard ?? throw new IOException("剪贴板不可用。");
            await board.SetTextAsync(text);
            for (int attempt = 0; attempt < 4 && !closed; attempt++)
            {
                if ((await board.TryGetTextAsync())?.ReplaceLineEndings() == text.ReplaceLineEndings())
                {
                    status.Text = "已复制文字。";
                    return true;
                }
                await Task.Delay(60);
            }
            if (!closed) status.Text = "未能确认复制，请选中文字后手动复制。";
        }
        catch (Exception ex) { if (!closed) status.Text = ex.Message; }
        return false;
    }

    private void ArchiveOcr()
    {
        if (Archive is { } ticket) ticket.SaveView(ArchiveTrigger.Ocr, Upright);
    }

    private async Task Recognize()
    {
        retryOcr.IsVisible = repairOcr.IsVisible = false;
        status.Text = "正在本机识别中英文…";
        table.IsEnabled = rotate.IsEnabled = copy.IsEnabled = exportText.IsEnabled = false;
        editor.IsReadOnly = true;
        try
        {
            ArchiveOcr();
            string text = await OfflineOcr.Read(image, rotation, lifetime.Token, (part, count) => {
                if (!closed) status.Text = $"正在本机识别长图，第 {part} / {count} 段…";
            });
            if (closed) return;
            editor.Text = text;
            status.Text = text.Length == 0 ? "未识别到文字，可旋转图片后重试。" : $"已离线识别 {text.Length} 个字符，可直接修改。";
            if (!selectionPreview && autoCopy.IsChecked == true && !string.IsNullOrWhiteSpace(text)) await CopyText(text);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { ShowReadFailure(ex.Message); }
        finally
        {
            if (!closed)
            {
                editor.IsReadOnly = false;
                table.IsEnabled = rotate.IsEnabled = true;
                RefreshTextActions();
            }
        }
    }
}
