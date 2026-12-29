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
#if CLASSIC_NATIVE
    internal static Func<SKImage,int,CancellationToken,Task<string>>? pinReadFixture { get; set; }
    internal static OcrTextTransfer? previewTransferFixture { get; set; }
#endif
    private readonly SKImage image;
    private readonly TextBox editor = new() {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16,
        Padding = new Thickness(14), PlaceholderText = "识别完成后可在此校对文字"
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button repairOcr = new() { Content = "检查与修复组件", IsVisible = false };
    private readonly Button retryOcr = new() { Content = "原方向重试", IsVisible = false };
    private bool retryTable;
    private readonly Button rotate = new() { Content = "右转 90° 重识" };
    private readonly Button copy = new() { Content = "复制文字", IsEnabled = false };
    private readonly CheckBox autoCopy = new() { Content = "识别后自动复制" };
    private readonly CancellationTokenSource lifetime = new();
    private int rotation;
    private bool closed;
    private readonly bool workbenchReview;
    internal SaveWindow.ArchiveTicket? Archive { get; set; }
    internal Task Reading { get; private set; } = Task.CompletedTask;
    internal string Result => editor.Text ?? "";
    internal string Notice => status.Text ?? "";

    internal OcrWindow(SKImage snapshot, int turns, bool fromSelection = false,
        string? recovered = null, string? problem = null, bool direct = false, bool readFailed = false,
        bool workbenchReview = false)
    {
        image = snapshot;
        selectionPreview = fromSelection;
        this.workbenchReview = workbenchReview;
        rotation = turns;
        DesktopTheme.StyleDialog(this);
        Title = fromSelection ? "识别文字" : "图片转文字";
        Topmost = fromSelection;
        Width = fromSelection ? 572 : 610;
        Height = fromSelection ? 315 + PreviewBand : workbenchReview ? 430 + PreviewBand : 430;
        MinWidth = 380;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new Grid { Margin = new Thickness(10), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8 };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = fromSelection ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var tools = new Button { Content = "翻译与提取", HotKey = new KeyGesture(Key.L, KeyModifiers.Control) };
        DesktopKeys.AddMacCommand(this, tools, Key.L);
        tools.Click += (_, _) => OpenLanguageTools();
        var speak = new Button { Content = "朗读" };
        SpeechButton.Bind(speak, () => string.IsNullOrEmpty(editor.SelectedText) ? Result : editor.SelectedText, status, this);
        repairOcr.Click += async (_, _) =>
        {
            if (!Reading.IsCompleted || !repairOcr.IsEnabled || closed) return;
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                { MainWindow: SaveWindow main }) return;
            repairOcr.IsEnabled = false;
            try
            {
                string next = retryOcr.Content as string ?? "原方向重试";
                if (await main.RepairToContinue(this, next, lifetime.Token) && !closed &&
                    Reading.IsCompleted && retryOcr.IsVisible && retryOcr.IsEnabled)
                    Reading = retryTable ? RecognizeTable() : Recognize();
            }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
            finally { repairOcr.IsEnabled = true; }
        };
        retryOcr.Click += (_, _) =>
        {
            if (!closed && Reading.IsCompleted && retryOcr.IsVisible)
                Reading = retryTable ? RecognizeTable() : Recognize();
        };
        copy.Classes.Add("accent");
        copy.Width = 104;
        table.Click += (_, _) => Reading = RecognizeTable();
        var extra = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        extra.Children.Add(repairOcr);
        extra.Children.Add(retryOcr);
        if (fromSelection)
        {
            copy.Content = "复制";
            autoCopy.Content = "下次直接复制文本";
            autoCopy.IsChecked = direct;
            ToolTip.SetTip(autoCopy, "复制成功后记住选择，适用于选区和长截图识字。");
            format.SelectionChanged += (_, _) => editor.Text = LayoutText(scanned, format.SelectedIndex == 1);
            actions.Children.Add(autoCopy);
            actions.Children.Add(format);
            actions.Children.Add(copy);
        }
        else
        {
            ToolTip.SetTip(autoCopy, "本窗口识别完成后自动复制全文。");
            var advanced = new Button { Content = "更多" };
            var flyout = new Flyout { Content = new StackPanel { Spacing = 5, Children = { autoCopy, speak, tools, table } } };
            advanced.Flyout = flyout;
            extra.Children.Add(advanced);
            actions.Children.Add(copy);
            actions.Children.Add(TextExportButton());
            actions.Children.Add(left);
            actions.Children.Add(rotate);
            left.Click += (_, _) => { rotation = (rotation + 3) % 4; Reading = Recognize(); };
        }
        foreach (var action in actions.Children) { action.Margin = new Thickness(4, 3); action.Height = 37; }
        SaveWindow.ConfigureEditor(editor);
        var body = new Grid { Children = { editor } };
        Grid.SetRow(body, 1);
        Grid.SetRow(actions, 2);
        status.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(body);
        root.Children.Add(actions);
        if (fromSelection || workbenchReview) Content = ProofreadLayout(root, actions, extra);
        else
        {
            var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children = { status, extra } };
            Grid.SetColumn(extra, 1);
            root.Children.Add(header);
            Content = root;
        }
        Opened += (_, _) => CompareSource(body);
        if (recovered == null) Opened += (_, _) => Reading = Recognize();
        else
        {
            // Never run recognition twice after a failed clipboard write.
            SetScanned(recovered);
            status.Text = problem;
            if (readFailed) ShowReadFailure(problem ?? "识别未完成。");
            RefreshTextActions();
        }
        Closed += async (_, _) => {
            closed = true;
            lifetime.Cancel();
            comparison?.Dispose();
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
            if (!await CopyText(text) || closed) return;
            // A failed automatic transfer leaves the long-image editor open.
            // On a successful manual retry, return to the same scroll session.
            if (copyLong) { Close(); return; }
            if (!fromSelection) return;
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
        format.IsEnabled = copy.IsEnabled;
        exportText.IsEnabled = copy.IsEnabled && !exportingText;
    }

    private readonly bool selectionPreview;

    internal OcrTextTransfer? TextTransfer { private get; init; }
    private bool copying;

    private async Task<bool> CopyText(string text)
    {
        if (copying || closed) return false;
        copying = true;
        if (workbenchReview) status.Text = "正在复制文字…";
        bool writable = !editor.IsReadOnly;
        bool tableEnabled = table.IsEnabled, retryEnabled = retryOcr.IsEnabled;
        bool rotateEnabled = rotate.IsEnabled, leftEnabled = left.IsEnabled;
        editor.IsReadOnly = true;
        autoCopy.IsEnabled = table.IsEnabled = retryOcr.IsEnabled = false;
        left.IsEnabled = rotate.IsEnabled = false;
        RefreshTextActions();
        try
        {
            await (TextTransfer ?? OcrTextTransfer.For(this)).Copy(text, lifetime.Token);
            if (closed) return false;
            status.Text = selectionPreview || workbenchReview ? "已复制识别文字" : "已复制文字。";
            return true;
        }
        catch (Exception ex) { if (!closed) status.Text = ex.Message; }
        finally
        {
            copying = false;
            if (!closed)
            {
                editor.IsReadOnly = !writable;
                autoCopy.IsEnabled = true;
                table.IsEnabled = tableEnabled;
                retryOcr.IsEnabled = retryEnabled;
                left.IsEnabled = leftEnabled;
                rotate.IsEnabled = rotateEnabled;
                RefreshTextActions();
            }
        }
        return false;
    }

    private void ArchiveOcr()
    {
        if (Archive is { } ticket) ticket.SaveView(ArchiveTrigger.Ocr, Upright);
    }

    private async Task Recognize()
    {
        retryOcr.IsVisible = repairOcr.IsVisible = false;
        status.Text = selectionPreview || workbenchReview ? "正在识别文字…" : "正在本机识别中英文…";
        if (selectionPreview) editor.PlaceholderText = "正在本机识别…";
        table.IsEnabled = left.IsEnabled = rotate.IsEnabled = copy.IsEnabled = exportText.IsEnabled = format.IsEnabled = false;
        editor.IsReadOnly = true;
        try
        {
            ArchiveOcr();
            string text =
#if CLASSIC_NATIVE
                pinReadFixture != null ? await pinReadFixture(image,rotation,lifetime.Token) :
#endif
                await OfflineOcr.Read(image, rotation, lifetime.Token, (part, count) => {
                if (!closed) status.Text = $"正在本机识别长图，第 {part} / {count} 段…";
            });
            if (closed) return;
            SetScanned(text);
            status.Text = selectionPreview || workbenchReview
                ? string.IsNullOrWhiteSpace(text) ? "未识别到文字，可调整方向再识别"
                    : workbenchReview ? "图片转文字 · 可编辑" : "识别文字 · 可编辑"
                : text.Length == 0 ? "未识别到文字，可旋转图片后重试。" : $"已离线识别 {text.Length} 个字符，可直接修改。";
            if (!selectionPreview && (copyLong || autoCopy.IsChecked == true) && !string.IsNullOrWhiteSpace(text) &&
                await CopyText(text) && copyLong && !closed) Close();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { ShowReadFailure(ex.Message); }
        finally
        {
            if (!closed)
            {
                if (selectionPreview) editor.PlaceholderText = null;
                editor.IsReadOnly = false;
                table.IsEnabled = left.IsEnabled = rotate.IsEnabled = true;
                RefreshTextActions();
            }
        }
    }
}
