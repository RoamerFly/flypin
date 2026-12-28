using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class QuestionWindow : Window
{
    private readonly SaveWindow? editor;
    private readonly List<(ChatImage Data, Bitmap Preview)> pending = [];
    private ChatConnection? connection;
    private CancellationTokenSource? running;
    private bool closed, selecting, configuring;
    private CancellationTokenSource? captureRequest;

    public QuestionWindow() => InitializeComponent();

    internal QuestionWindow(SaveWindow owner) : this()
    {
        editor = owner;
        SaveWindow.ConfigureEditor(Draft);
        SaveWindow.ConfigureEditor(Transcript);
        Status.Text = "请先设置模型连接。图片仅在点击发送后提交给所选服务。";
        AddCurrent(null, new RoutedEventArgs());
        LoadInstructions();
        Opened += (_, _) => Draft.Focus();
        Closed += (_, _) =>
        {
            closed = true;
            captureRequest?.Cancel();
            running?.Cancel();
            ClearImages();
            ClearQueue();
            ClearInterruptedReply();
            history.Clear();
            connection = null;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Draft.IsFocused && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                if (running != null || queue.Count > 0) QueueDraft(null, new RoutedEventArgs());
                else Submit(null, new RoutedEventArgs());
            }
            else if (e.Key == Key.F1) { e.Handled = true; CaptureNext(); }
        }, RoutingStrategies.Tunnel);
    }

    private void ClearImages()
    {
        Attachments.Children.Clear();
        foreach (var image in pending) image.Preview.Dispose();
        pending.Clear();
    }

    private void AddCurrent(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var image = editor?.CurrentPixels();
            if (image == null) { Status.Text = "可以按 F1 截图，或直接输入问题。"; return; }
            Attach(image);
        }
        catch (Exception) { Status.Text = "图片处理失败，请缩小选区再试。"; }
    }

    private async void PasteAttachment(object? sender, RoutedEventArgs e)
    {
        if (selecting || configuring) return;
        selecting = true;
        RefreshActions();
        try
        {
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (closed) return;
            if (bitmap == null) { Status.Text = "剪贴板中没有可用图片。"; return; }
            DesktopCapture.CheckImageSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, new PngBitmapEncoderOptions());
            buffer.Position = 0;
            using var image = SKBitmap.Decode(buffer) ?? throw new IOException("无法读取图片。");
            Attach(image);
        }
        catch (IOException error) { Status.Text = error.Message; }
        catch (Exception) { Status.Text = "无法粘贴该图片，请重新复制。"; }
        finally
        {
            selecting = false;
            if (!closed)
            {
                RefreshActions();
                Draft.Focus();
            }
        }
    }

    internal void AttachSelection(SKBitmap source)
    {
        if (closed) return;
        if (selecting || configuring)
        {
            Status.Text = "请先完成当前操作，再从编辑器添加这张截图。";
            return;
        }
        if (Attach(source)) Draft.Focus();
    }

    private bool Attach(SKBitmap source)
    {
        if (closed || !FitsDraft(0, true)) return false;
        ChatImage image;
        try { image = ChatImage.Encode(source); }
        catch (OutOfMemoryException)
        {
            Status.Text = "可用内存不足，请缩小选区或减少待发图片后重试。";
            return false;
        }
        if (!FitsDraft(image.EncodedLength, true)) return false;
        double ratio = Math.Min(1, Math.Min(115d / source.Width, 58d / source.Height));
        using var thumbnail = ChatImage.EncodePng(source, Math.Max(1,(int)(source.Width * ratio)),
            Math.Max(1,(int)(source.Height * ratio)));
        using var stream = thumbnail.AsStream();
        var preview = new Bitmap(stream);
        var entry = (image, preview);
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new Image { Source = preview, Width = Math.Clamp(preview.PixelSize.Width, 22, 96),
            Height = 50, Stretch = Avalonia.Media.Stretch.Uniform });
        if (image.Tiles.Count > 1)
            panel.Children.Add(new TextBlock { Text = (image.Vertical ? "竖长图" : "横长图") + $" · {image.Tiles.Count} 段",
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = "×", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        var button = new Button { Content = panel, Height = 62, Padding = new Thickness(6,4) };
        ToolTip.SetTip(button, $"原图 {source.Width} × {source.Height}，点击移除");
        button.Click += (_, _) =>
        {
            if (!pending.Remove(entry)) return;
            Attachments.Children.Remove(button);
            preview.Dispose();
            Status.Text = $"待发图片 {pending.Count} 张。";
            Draft.Focus();
        };
        pending.Add(entry);
        Attachments.Children.Add(button);
        if (IsVisible) Status.Text = $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        return true;
    }

    private void ContinueCapture(object? sender, RoutedEventArgs e) => CaptureNext();

    internal async void CaptureNext() => await CollectScreenshot();

    private async Task CollectScreenshot(Func<PixelSize, PixelRect?>? select = null)
    {
        if (editor == null || closed || selecting || configuring) return;
        using var request = new CancellationTokenSource();
        captureRequest = request;
        selecting = true;
        RefreshActions();
        Hide();
        try
        {
            int count = pending.Count;
            bool rejected = false;
            await editor.Capture(select: select, attachment: image => rejected = !Attach(image), cancel: request.Token);
            if (closed || rejected) return;
            // A portal can report cancellation when its screenshot backend failed.
            if (pending.Count == count)
                Status.Text = DesktopCapture.UsesPortal
                    ? "未添加截图，草稿已保留。按 F1 重试。"
                    : "已取消截图，草稿保留。";
            else Status.Text = $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        }
        catch (Exception)
        {
            // Some Wayland portals report an escaped region picker as a backend error.
            Status.Text = DesktopCapture.UsesPortal
                ? "截图未完成，草稿已保留。按 F1 重试。"
                : "截图未完成，请检查屏幕权限后重试。";
        }
        finally
        {
            captureRequest = null;
            selecting = false;
            if (!closed) { RefreshActions(); Show(); Activate(); Draft.Focus(); }
        }
    }

    private static string ModelFile => Path.Combine(Portable.Data, "question-model.txt");

    internal static string ReadModel()
    {
        try { return File.Exists(ModelFile) ? File.ReadAllText(ModelFile).Trim() : ""; }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    private static void RememberModel(string model)
    {
        if (model.Length == 0) { if (File.Exists(ModelFile)) File.Delete(ModelFile); return; }
        Directory.CreateDirectory(Portable.Data);
        var temp = ModelFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, model); File.Move(temp, ModelFile, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private async void Configure(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || running != null) return;
        configuring = true;
        try
        {
            var address = new TextBox { Text = connection?.Address.AbsoluteUri, PlaceholderText = "https://…/v1/chat/completions" };
            var saved = ReadModel();
            var remember = new CheckBox { Content = "记住模型名称，接口和密钥仅本次使用", IsChecked = saved.Length > 0 };
            var model = new TextBox { Text = connection?.Model ?? saved, PlaceholderText = "模型名称" };
            var secret = new TextBox { PasswordChar = '●', PlaceholderText = "密钥，仅用于本次窗口" };
            var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = "使用兼容 Chat Completions 的完整接口地址。切换连接将清空已完成的对话，保留待发内容。" };
            var apply = new Button { Content = "应用", IsDefault = true };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var dialog = new Window { Title = "问答模型连接", Width = 500, CanResize = false,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel { Margin = new Thickness(20), Spacing = 10,
                    Children = { new TextBlock { Text = "接口地址" }, address, model, secret, remember, note,
                        new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                            Children = { apply, cancel } } } } };
            dialog.Opened += (_, _) => address.Focus();
            address.TextChanging += (_, _) =>
            {
                if (address.Text != connection?.Address.AbsoluteUri) secret.Clear();
            };
            secret.Text = connection?.Token;
            cancel.Click += (_, _) => dialog.Close();
            apply.Click += async (_, _) =>
            {
                try
                {
                    var next = ChatConnection.Create(address.Text ?? "", model.Text ?? "", secret.Text ?? "");
                    if (connection != null && next != connection && (pages[0].Length > 0 || queue.Count > 0 || interruptedReply != null))
                    {
                        var detail = queue.Count > 0
                            ? $"保留 {queue.Count} 条排队内容及各自的统一要求。点击继续后将按顺序发往新连接。"
                            : "保留当前草稿和待发图片。";
                        if (!await Confirm(dialog, "切换模型", $"切换到 {next.Model}（{next.Address.Host}）会清空对话和未完成回答。{detail}", "切换")) return;
                        if (closed || !dialog.IsVisible) return;
                    }
                    try { RememberModel(remember.IsChecked == true ? next.Model : ""); }
                    catch (Exception) { note.Text = "无法更新模型名称，请检查数据目录写入权限。"; return; }
                    if (next != connection)
                    {
                        history.Clear();
                        ResetTranscript();
                        ClearInterruptedReply();
                    }
                    connection = next;
                    Destination.Text = next.Model + " · " + next.Address.Host;
                    ToolTip.SetTip(Destination, next.Address.GetLeftPart(UriPartial.Authority));
                    Status.Text = queue.Count > 0 ? "队列已暂停。请核对模型和排队内容，再点击继续。" : "发送将提交问题、待发图片和当前对话上下文。";
                    RefreshActions();
                    dialog.Close();
                }
                catch (ArgumentException ex) { note.Text = ex.Message; }
            };
            if (editor != null) await editor.ShowSettingsDialog(dialog, this);
            else await dialog.ShowDialog(this);
        }
        finally { configuring = false; if (!closed) Draft.Focus(); }
    }

    private async void StartOver(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || running != null) return;
        configuring = true;
        try
        {
            if (await Confirm(this, "新对话", "清空对话、未完成回答、草稿、排队内容和图片？统一要求会保留。", "清空") && !closed)
            {
                ClearImages();
                history.Clear();
                ResetTranscript();
                ClearInterruptedReply();
                Draft.Clear();
                ClearQueue();
                RefreshActions();
                Status.Text = "已开始新对话。";
            }
        }
        finally { configuring = false; if (!closed) Draft.Focus(); }
    }

}
