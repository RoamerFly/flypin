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
    private readonly List<object> messages = [];
    private string transcript = "";
    private ChatConnection? connection;
    private CancellationTokenSource? running;
    private bool closed, selecting, configuring;

    public QuestionWindow() => InitializeComponent();

    internal QuestionWindow(SaveWindow owner) : this()
    {
        editor = owner;
        SaveWindow.ConfigureEditor(Draft);
        SaveWindow.ConfigureEditor(Transcript);
        Status.Text = "请先设置模型连接。图片仅在点击发送后提交给所选服务。";
        AddCurrent(null, new RoutedEventArgs());
        Opened += (_, _) => Draft.Focus();
        Closed += (_, _) =>
        {
            closed = true;
            running?.Cancel();
            ClearImages();
            messages.Clear();
            connection = null;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Draft.IsFocused && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                if (running == null) Submit(null, new RoutedEventArgs());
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
        if (editor?.ChatSource is not { } image) { Status.Text = "可以按 F1 截图，或直接输入问题。"; return; }
        try { Attach(image); }
        catch (Exception) { Status.Text = "图片处理失败，请缩小选区再试。"; }
    }

    private async void PasteAttachment(object? sender, RoutedEventArgs e)
    {
        if (running != null || selecting || configuring) return;
        selecting = true;
        Connect.IsEnabled = Reset.IsEnabled = Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = Send.IsEnabled = false;
        try
        {
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (closed) return;
            if (bitmap == null) { Status.Text = "剪贴板中没有可用图片。"; return; }
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, new PngBitmapEncoderOptions());
            buffer.Position = 0;
            using var image = SKBitmap.Decode(buffer) ?? throw new IOException("无法读取图片。");
            Attach(image);
            Status.Text = $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        }
        catch (Exception) { Status.Text = "无法粘贴该图片，请重新复制。"; }
        finally
        {
            selecting = false;
            if (!closed)
            {
                Connect.IsEnabled = Reset.IsEnabled = Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = Send.IsEnabled = true;
                Draft.Focus();
            }
        }
    }

    private void Attach(SKBitmap source)
    {
        if (closed) return;
        var image = ChatImage.Encode(source);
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
            if (running != null || !pending.Remove(entry)) return;
            Attachments.Children.Remove(button);
            preview.Dispose();
            Draft.Focus();
        };
        pending.Add(entry);
        Attachments.Children.Add(button);
    }

    private void ContinueCapture(object? sender, RoutedEventArgs e) => CaptureNext();

    internal async void CaptureNext()
    {
        if (editor == null || closed || running != null || selecting || configuring) return;
        selecting = true;
        Hide();
        try
        {
            int count = pending.Count;
            await editor.Capture(attachment: Attach);
            Status.Text = pending.Count == count ? "已取消截图，草稿保留。" : $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        }
        catch (Exception) { Status.Text = "截图未完成，请检查屏幕权限后重试。"; }
        finally
        {
            selecting = false;
            if (!closed) { Show(); Activate(); Draft.Focus(); }
        }
    }

    private static string ModelFile => Path.Combine(Portable.Data, "question-model.txt");

    private static string ReadModel()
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
        if (configuring || running != null) return;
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
            address.TextChanged += (_, _) =>
            {
                if (address.Text != connection?.Address.AbsoluteUri) secret.Clear();
            };
            secret.Text = connection?.Token;
            cancel.Click += (_, _) => dialog.Close();
            apply.Click += (_, _) =>
            {
                try
                {
                    var next = ChatConnection.Create(address.Text ?? "", model.Text ?? "", secret.Text ?? "");
                    try { RememberModel(remember.IsChecked == true ? next.Model : ""); }
                    catch (Exception) { note.Text = "无法更新模型名称，请检查数据目录写入权限。"; return; }
                    if (next != connection)
                    {
                        messages.Clear();
                        Transcript.Text = transcript = "";
                    }
                    connection = next;
                    Destination.Text = next.Model + " · " + next.Address.Host;
                    ToolTip.SetTip(Destination, next.Address.GetLeftPart(UriPartial.Authority));
                    Status.Text = "发送将提交问题、待发图片和当前对话上下文。";
                    dialog.Close();
                }
                catch (ArgumentException ex) { note.Text = ex.Message; }
            };
            await dialog.ShowDialog(this);
        }
        finally { configuring = false; if (!closed) Draft.Focus(); }
    }

    private async void StartOver(object? sender, RoutedEventArgs e)
    {
        if (configuring || running != null) return;
        configuring = true;
        try
        {
            var yes = new Button { Content = "清空" };
            var no = new Button { Content = "保留", IsCancel = true };
            var dialog = new Window { Title = "新对话", Width = 330, Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
                Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = {
                    new TextBlock { Text = "清空当前对话、草稿和待发图片？" },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { no, yes } }
                } }};
            yes.Click += (_, _) => dialog.Close(true);
            no.Click += (_, _) => dialog.Close(false);
            if (await dialog.ShowDialog<bool>(this))
            {
                ClearImages();
                messages.Clear();
                Transcript.Text = transcript = "";
                Draft.Clear();
                Send.Content = "发送";
                Status.Text = "已开始新对话。";
            }
        }
        finally { configuring = false; if (!closed) Draft.Focus(); }
    }

    private void Display(string value)
    {
        Transcript.Text = value;
        Transcript.CaretIndex = value.Length;
    }

    private async void Submit(object? sender, RoutedEventArgs e)
    {
        if (selecting || configuring) return;
        if (running != null) { running.Cancel(); return; }
        if (connection == null) { Configure(sender, e); return; }
        string question = Draft.Text?.Trim() ?? "";
        if (question.Length == 0 && pending.Count == 0) { Status.Text = "请先输入问题或添加图片。"; return; }
        if (question.Length == 0) question = "请分析这些图片。";
        var user = ChatClient.User(question, pending.Select(p => p.Data).ToArray());
        string label = pending.Count == 0 ? "" : $"  ·  {pending.Count} 张图";
        string prefix = transcript + $"我{label}\n{question}\n\n回答\n";
        Display(prefix);
        using var operation = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        running = operation;
        Send.Content = "停止";
        Status.Text = "正在等待回答…";
        Connect.IsEnabled = Reset.IsEnabled = Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = Attachments.IsEnabled = false;
        Draft.IsReadOnly = true;
        var partial = new System.Text.StringBuilder();
        long lastRender = Environment.TickCount64 - 50;
        var progress = new Progress<string>(part =>
        {
            if (closed || running != operation || deadline.IsCancellationRequested) return;
            partial.Append(part);
            long now = Environment.TickCount64;
            if (now - lastRender < 40) return;
            lastRender = now;
            Display(prefix + partial);
            Status.Text = "正在接收回答…";
        });
        bool success = false;
        try
        {
            var reply = await ChatClient.Complete(connection, [.. messages, user], progress, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (closed) return;
            messages.Add(user);
            messages.Add(new { role = "assistant", content = reply });
            transcript = prefix + reply + "\n\n";
            Display(transcript);
            ClearImages();
            Draft.Clear();
            Status.Text = "可以继续截图或输入文字追问。";
            success = true;
        }
        catch (OperationCanceledException) { Status.Text = operation.IsCancellationRequested ? "已停止，草稿保留。" : "请求超时，请重试。"; }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
        catch (Exception) { Status.Text = "无法完成回答，请检查连接和接口格式后重试。"; }
        finally
        {
            running = null;
            if (!closed)
            {
                if (!success) Display(transcript);
                Send.Content = success ? "发送" : "重试";
                Connect.IsEnabled = Reset.IsEnabled = Add.IsEnabled = Again.IsEnabled = PasteImage.IsEnabled = Attachments.IsEnabled = true;
                Draft.IsReadOnly = false;
                Draft.Focus();
            }
        }
    }
}
