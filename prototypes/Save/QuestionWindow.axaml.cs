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
    private readonly FullscreenFocus? foreground;
    private GnomeFullscreen? gnome;

    internal async void ShowWithFocusPolicy()
    {
        if (DesktopCapture.UsesPortal && PinInput.IsGnomeWayland(this))
        {
            gnome=await GnomeFullscreen.TryOpen(this,true,_=>foreground?.Prepare());
            if (closed) { gnome?.Dispose(); return; }
        }
        PrepareForeground();
        Show();
    }
    private readonly List<(ChatImage Data, Bitmap Preview)> pending = [];
    private ChatConnection? connection;
    private CancellationTokenSource? running;
    private bool closed, selecting, configuring;
    private CancellationTokenSource? captureRequest;

    private readonly MenuItem Add = new() { Header = "添加原图" };
    private readonly MenuItem PasteImage = new() { Header = "粘贴图片",
        InputGesture = new KeyGesture(Key.V,DesktopKeys.Primary | KeyModifiers.Shift) };

    public QuestionWindow()
    {
        InitializeComponent();
        ClassicCaptureFields.Apply(this);
        Add.Click += AddCurrent;
        PasteImage.Click += PasteAttachment;
        var images = new ContextMenu();
        images.Items.Add(Add);
        images.Items.Add(PasteImage);
        AttachmentRow.ContextMenu = images;
        Attachments.Children.CollectionChanged += (_,_) => RemovePasted.IsEnabled = Attachments.Children.Count != 0;
    }

    private void RemoveLastAttachment(object? sender,RoutedEventArgs e)
    {
        if (!selecting && !configuring && Attachments.Children.LastOrDefault() is Button last)
            last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void AddImageCommands()
    {
        // The draft retains the normal text editing menu. The image commands
        // use the very same handlers and availability as the attachment row.
        if (Draft.ContextMenu is not { } menu) return;
        menu.Items.Add(new Separator());
        foreach (var original in new[] { Add,PasteImage })
        {
            var item = new MenuItem { Header = original.Header, InputGesture = original.InputGesture };
            item.Bind(MenuItem.IsEnabledProperty,original.GetObservable(MenuItem.IsEnabledProperty));
            item.Click += (_,_) => original.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Items.Add(item);
        }
    }

    internal QuestionWindow(SaveWindow owner, SKBitmap? selection = null) : this()
    {
        editor = owner;
        if (OperatingSystem.IsLinux() && DesktopCapture.UsesPortal)
            WaylandProperties.SetAppId(this, "org.flypin.question");
        SaveWindow.ConfigureEditor(Draft);
        AddImageCommands();
        Draft.PastingFromClipboard += (_, e) =>
        {
            // The classic PasteBox also accepts an image from the normal
            // context-menu Paste command. Preserve a supplied primary selection.
            e.Handled = true;
            PasteIntoQuestion(PasteRoute.Draft,(e as PastingFromClipboardEventArgs)?.Clipboard);
        };
        SaveWindow.ConfigureEditor(SharedRules);
        PositionChat();
        foreground = new FullscreenFocus(this,SetPassive,BlockEditorActivation,
            () => gnome?.Passive ?? ForegroundFullscreen.KeepFocus());
        if (OperatingSystem.IsMacOS())
            AddHandler(InputElement.PointerPressedEvent, (_,e) =>
            {
                if (foreground.Passive && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
                    BlockEditorActivation()) e.Handled = true;
            }, RoutingStrategies.Tunnel);
        ToolTip.SetTip(Connect,"设置模型连接，连接后问答截图会自动发送。");
        LoadInstructions();
        SharedRules.Text = instructions;
        SharedRules.TextChanging += (_, _) =>
        {
            if (SharedRules.Text?.Trim() == instructions) return;
            instructions = SharedRules.Text?.Trim() ?? "";
            rulesEdited = true;
            RefreshInstructions();
        };
        if (LanguageService.Vision is { } configured)
        {
            connection = configured;
            Destination.Text = configured.Model + " · " + configured.Address.Host;
            Status.Text = "问答截图会发送至 " + configured.Address.Host + "。";
        }
        if (selection == null) AddCurrent(null, new RoutedEventArgs());
        else AttachSelection(selection);
        Opened += async (_, _) => { FocusDraft(); await RestoreRememberedQuestion(); DrainCaptures(); };
        bool leaving = false, askingToClose = false;
        Closing += async (_, e) =>
        {
            if (leaving || !rulesEdited || TrySaveEditedRules()) return;
            e.Cancel = true;
            if (askingToClose) return;
            askingToClose = true;
            try
            {
                leaving = await Confirm(this, "统一要求保存失败", "未能保存统一要求。放弃本次修改并关闭问答？", "放弃修改");
                if (leaving && !closed) Close();
            }
            catch (Exception) { Status.Text = "未能关闭，请检查统一要求的保存设置。"; }
            finally { askingToClose = false; }
        };
        Closed += (_, _) =>
        {
            closed = true;
            captureRequest?.Cancel();
            running?.Cancel();
            ClearImages();
            ClearQueue();
            Draft.Clear();
            ResetTranscript();
            ClearInterruptedReply();
            history.Clear();
            connection = null;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (SaveWindow.IsCompositionKey(e)) return;
            if (Draft.IsFocused && IsSendKey(e.Key, e.KeyModifiers))
            {
                e.Handled = true;
                // ScreenshotChat.Submit ignores Enter during a reply. Repeated
                // keystrokes must neither stop it nor queue the next draft.
                if (running != null || selecting || configuring || closed) return;
                bool draft = pending.Count != 0 || !string.IsNullOrWhiteSpace(Draft.Text);
                if (queue.Count > 0 && draft) QueueDraft(null, new RoutedEventArgs());
                else if (queue.Count > 0 || draft) Submit(null, new RoutedEventArgs());
            }
            else if (e.Key == Key.V && (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
                OperatingSystem.IsMacOS() && e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift)))
            {
                e.Handled = true;
                if (PasteImage.IsEnabled) PasteAttachment(PasteImage,e);
            }
            else if (!SharedRules.IsKeyboardFocusWithin && IsPasteKey(e.Key, e.KeyModifiers))
            {
                e.Handled = true;
                PasteIntoQuestion(Draft.IsKeyboardFocusWithin ? PasteRoute.Draft : PasteRoute.Window);
            }
            else if (e.Key == Key.F1) { e.Handled = true; CaptureNext(); }
        }, RoutingStrategies.Tunnel);
    }

    private static bool IsSendKey(Key key, KeyModifiers modifiers) => key == Key.Enter &&
        (modifiers is KeyModifiers.None or KeyModifiers.Control || OperatingSystem.IsMacOS() && modifiers == KeyModifiers.Meta);
    private static bool IsPasteKey(Key key, KeyModifiers modifiers) =>
        key == Key.Insert && modifiers == KeyModifiers.Shift ||
        key == Key.V && (modifiers == KeyModifiers.Control || OperatingSystem.IsMacOS() && modifiers == KeyModifiers.Meta);

    private int pictureSequence;

    private void SetCapturePreview(Bitmap? image, string? caption = null)
    {
        // The attachment row is also the last-shot indicator. It has a
        // separate bitmap because a completed turn releases its images.
        var old = LastImage.Source as Bitmap;
        LastImage.Source = image;
        old?.Dispose();
        CaptureCaption.Text = caption;
        CapturePreview.IsVisible = image != null;
        DraftPictures.IsVisible = RemovePasted.IsVisible = image == null;
    }

    private void ClearImages()
    {
        SetCapturePreview(null);
        pictureSequence = 0;
        Attachments.Children.Clear();
        foreach (var image in pending) image.Preview.Dispose();
        pending.Clear();
    }

    private void AddCurrent(object? sender, RoutedEventArgs e)
    {
        try
        {
            using var image = editor?.CurrentPixels();
            if (image == null)
            {
                if (sender != null) Status.Text = "可以按 F1 截图，或直接输入问题。";
                return;
            }
            Attach(image);
        }
        catch (Exception) { Status.Text = "图片处理失败，请缩小选区再试。"; }
    }

    private enum PasteRoute { Draft, Window, Picture, Append }
    private static readonly object PastedPicture = new();
#if CLASSIC_NATIVE
    private (Func<Task<string?>> Text, Func<Task<Bitmap?>> Image)? pasteFixture;
#endif

    private void PasteAttachment(object? sender, RoutedEventArgs e) => PasteIntoQuestion(PasteRoute.Picture);

    private async void PasteIntoQuestion(PasteRoute route, IClipboard? source = null)
    {
        if (selecting || configuring || closed) return;
        selecting = true;
        RefreshActions();
        bool focus = Draft.IsFocused;
        async Task<string?> ReadText()
        {
#if CLASSIC_NATIVE
            if (pasteFixture is { } fixture) return await fixture.Text();
#endif
            return await (source ?? Clipboard ?? throw new IOException("剪贴板不可用。")).TryGetTextAsync();
        }
        async Task<Bitmap?> ReadImage()
        {
#if CLASSIC_NATIVE
            if (pasteFixture is { } fixture) return await fixture.Image();
#endif
            return await (source ?? Clipboard ?? throw new IOException("剪贴板不可用。")).TryGetBitmapAsync();
        }
        try
        {
            // The passive Paste button appends text even when the clipboard
            // includes both formats. The focused composer tries pictures first.
            if (route == PasteRoute.Append)
            {
                var append = await ReadText();
                if (closed) return;
                if (!string.IsNullOrEmpty(append))
                {
                    Draft.SelectionStart = Draft.SelectionEnd = Draft.CaretIndex = Draft.Text?.Length ?? 0;
                    Draft.SelectedText = append;
                    return;
                }
            }
            using var bitmap = await ReadImage();
            if (closed) return;
            if (bitmap == null)
            {
                if (route == PasteRoute.Draft)
                {
                    var text = await ReadText();
                    if (!closed && !string.IsNullOrEmpty(text)) Draft.SelectedText = text;
                }
                else if (route == PasteRoute.Append) Status.Text = "剪贴板没有文字或图片";
                else if (route == PasteRoute.Picture) Status.Text = "剪贴板中没有可用图片。";
                return;
            }
            DesktopCapture.CheckImageSize(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, new PngBitmapEncoderOptions());
            buffer.Position = 0;
            using var image = SKBitmap.Decode(buffer) ?? throw new IOException("无法读取图片。");
            focus = Attach(image, pasted: true);
        }
        catch (IOException error) { if (!closed) Status.Text = error.Message; }
        catch (Exception) { if (!closed) Status.Text = "无法粘贴该图片，请重新复制。"; }
        finally
        {
            selecting = false;
            if (!closed)
            {
                RefreshActions();
                if (focus) FocusDraft();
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
        if (!QueueCapture(source)) return;
        PrepareForeground();
        FocusDraft();
        DrainCaptures();
    }

    private bool Attach(SKBitmap source, bool capture = false, bool pasted = false)
    {
        // The original composer has one replaceable pasted picture. Explicit
        // attachments and queued screenshots keep their own lifetimes.
        var previous = pasted ? Attachments.Children.OfType<Button>().FirstOrDefault(b => b.Tag == PastedPicture) : null;
        int replace = previous == null ? -1 : Attachments.Children.IndexOf(previous);
        if (closed || !FitsDraft(0, true, capture, replace)) return false;
        ChatImage image;
        try { image = ChatImage.Encode(source); }
        catch (OutOfMemoryException)
        {
            Status.Text = "可用内存不足，请缩小选区或减少待发图片后重试。";
            return false;
        }
        if (!FitsDraft(image.EncodedLength, true, capture, replace)) return false;
        using var thumbnail = HistoryThumbnail(source);
        using var stream = thumbnail.AsStream();
        var preview = new Bitmap(stream);
        var entry = (image, preview);
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new Image { Source = preview, Width = Math.Clamp(preview.PixelSize.Width, 22, 64),
            Height = 34, Stretch = Avalonia.Media.Stretch.Uniform });
        string caption = image.Tiles.Count > 1
            ? (image.Vertical ? "竖长图" : "横长图") + $" · {image.Tiles.Count} 段" : "待发图片";
        panel.Children.Add(new TextBlock { Text = caption + $" · {source.Width} × {source.Height}",
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        var button = new Button { Content = panel, Height = 40, Padding = new Thickness(4,2),
            Background = Avalonia.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = ShowActivated };
        ToolTip.SetTip(button, $"原图 {source.Width} × {source.Height}，点击移除");
        button.Click += (_, _) =>
        {
            if (!pending.Remove(entry)) return;
            Attachments.Children.Remove(button);
            preview.Dispose();
            Status.Text = $"待发图片 {pending.Count} 张。";
            FocusDraft();
        };
        if (pasted) button.Tag = PastedPicture;
        if (replace >= 0)
        {
            var prior = pending[replace];
            pending.RemoveAt(replace);
            Attachments.Children.RemoveAt(replace);
            prior.Preview.Dispose();
        }
        if (!capture) SetCapturePreview(null);
        pending.Add(entry);
        Attachments.Children.Add(button);
        if (IsVisible) Status.Text = $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        return true;
    }

    private void ContinueCapture(object? sender, RoutedEventArgs e) => CaptureNext();

    internal async void CaptureNext() => await CollectScreenshot(asQuestion: true);

    private async Task CollectScreenshot(Func<PixelSize, PixelRect?>? select = null, bool asQuestion = false)
    {
        if (editor == null || closed || selecting || configuring) return;
        using var request = new CancellationTokenSource();
        captureRequest = request;
        // Remember focus before disabling the controls. Cancelling F1 from
        // the rules field must not move the insertion point into the draft.
        bool keepVisible = asQuestion && IsVisible;
        bool wasActive = IsActive;
        var previous = keepVisible && wasActive ? FocusManager?.GetFocusedElement() : null;
        selecting = true;
        RefreshActions();
        if (!keepVisible) Hide();
        bool added = false;
        RegionAction? completed = null;
        try
        {
            bool rejected = false;
            await editor.Capture(select: select, attachment: image =>
            {
                added = asQuestion ? QueueCapture(image) : Attach(image);
                rejected = !added;
            }, cancel: request.Token, completed: action => completed = action);
            if (closed || rejected) return;
            // Copy and other explicit toolbar choices complete the selection
            // without attaching anything to a question.
            if (!added)
                Status.Text = completed switch
                {
                    RegionAction.Scroll or RegionAction.ScrollHorizontal or RegionAction.Record =>
                        "已返回问答，草稿已保留。",
                    RegionAction.Copy => "已复制截图，草稿已保留。",
                    not null => "已处理截图，草稿已保留。",
                    null when DesktopCapture.UsesPortal => "未添加截图，草稿已保留。按 F1 重试。",
                    _ => "已取消截图，草稿保留。"
                };
            else if (!asQuestion) Status.Text = $"待发图片 {pending.Count} 张，点击缩略图可移除。";
        }
        catch (Exception)
        {
            if (closed) return;
            // Some Wayland portals report an escaped region picker as a backend error.
            Status.Text = DesktopCapture.UsesPortal
                ? "截图未完成，草稿已保留。按 F1 重试。"
                : "截图未完成，请检查屏幕权限后重试。";
        }
        finally
        {
            captureRequest = null;
            selecting = false;
            if (!closed)
            {
                RefreshActions();
                PrepareForeground();
                if (!keepVisible) Show();
                if (!keepVisible || added || wasActive)
                {
                    RestoreForeground();
                    if (ShowActivated && !added && completed == null && previous != null)
                    {
                        if (!previous.Focus()) FocusDraft();
                    }
                    else FocusDraft();
                }
                if (asQuestion && added) DrainCaptures();
            }
        }
    }

    private bool FullscreenFront() => gnome?.Passive == true || ForegroundFullscreen.KeepFocus();

    internal void PrepareForeground()
    {
        if (IsVisible) PositionChat();
        foreground?.Prepare();
    }

    // 1.0.1 crops only the thumbnail of an extreme strip. The complete
    // attachment has already been encoded independently by ChatImage.
    internal static SKData HistoryThumbnail(SKBitmap source) => QuestionThumbnail(source,256);

    private static SKData QuestionThumbnail(SKBitmap source,int limit)
    {
        int w=source.Width, h=source.Height;
        using var crop=new SKBitmap();
        if (Math.Max(w,h)>=Math.Min(w,h)*5d)
        {
            w=Math.Min(w,h*4/3);
            h=Math.Min(h,w);
            if (!source.ExtractSubset(crop,new SKRectI(0,0,w,h))) throw new IOException("无法生成缩略图。");
            source=crop;
        }
        double scale=Math.Min(1,(double)limit/Math.Max(w,h));
        return ChatImage.EncodePng(source,Math.Max(1,(int)Math.Round(w*scale)),Math.Max(1,(int)Math.Round(h*scale)));
    }

    private void SetPassive(bool passive)
    {
        PasteDraft.IsVisible = passive;
        Draft.Focusable = SharedRules.Focusable = !passive;
        foreach (var button in new[] { Latest,Connect,Send,Again,Reset,PasteDraft,RemovePasted,
            Rules,Skip,Enqueue,InterruptedReply,Earlier,Later,CopyAll }.Concat(Attachments.Children.OfType<Button>()))
            button.Focusable = !passive;
    }

    internal void RestoreForeground()
    {
        PrepareForeground();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (ShowActivated) Activate();
    }

    private void FocusDraft()
    {
        if (ShowActivated && IsVisible) Draft.Focus();
    }

    private bool BlockEditorActivation()
    {
        if (!Draft.IsPointerOver && !SharedRules.IsPointerOver) return false;
        Status.Text = "全屏中可粘贴追问，退出全屏后可直接输入。";
        return true;
    }

    private void PasteFollowup(object? sender, RoutedEventArgs e) => PasteIntoQuestion(PasteRoute.Append);

    internal static PixelRect? ChatPlacement(PixelRect current, int captionHeight, bool visible,
        IEnumerable<PixelRect> workspaces, PixelRect target)
    {
        // A partially reachable title on any screen preserves the user's
        // placement, even when the pointer is over a different monitor.
        var title=new PixelRect(current.X,current.Y,current.Width,Math.Max(1,captionHeight));
        if (visible && workspaces.Any(area=>area.Intersects(title))) return null;
        int w=Math.Min(target.Width,current.Width),h=Math.Min(target.Height,current.Height);
        return new PixelRect(target.Right-w,target.Y,w,h);
    }

    private void PositionChat()
    {
        try
        {
            DesktopCapture.Displays(Screens, out var pointer);
            var screen = (pointer is { } p ? Screens.ScreenFromPoint(p) : null) ?? Screens.Primary;
            if (screen == null) { WindowStartupLocation = WindowStartupLocation.CenterScreen; return; }
            var scale=MacPointer.DesktopScale(screen.Scaling);
            var current=new PixelRect(Position.X,Position.Y,(int)Math.Round(Width*scale),(int)Math.Round(Height*scale));
            if (ChatPlacement(current,(int)Math.Round(24*scale),IsVisible,Screens.All.Select(s=>s.WorkingArea),
                screen.WorkingArea) is not { } place) return;
            Width=Math.Min(Width,place.Width/scale);
            Height=Math.Min(Height,place.Height/scale);
            Position=place.Position;
        }
        catch (Exception) { WindowStartupLocation = WindowStartupLocation.CenterScreen; }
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

    private long confirmClearUntil;

    private async void StartOver(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || running != null) return;
        if (queue.Count == 0 && history.Count == 0 && interruptedReply == null &&
            pending.Count == 0 && string.IsNullOrEmpty(Draft.Text))
        {
            ClearConversation();
            return;
        }
        configuring = true;
        try
        {
            bool passive = FullscreenFront();
            if (passive && Environment.TickCount64 > confirmClearUntil)
            {
                confirmClearUntil = Environment.TickCount64 + 3000;
                Status.Text = "3 秒内再点一次新对话，确认清空。";
                return;
            }
            if ((passive || await Confirm(this, "新对话", "清空对话、未完成回答、草稿、排队内容和图片？统一要求会保留。", "清空")) && !closed)
                ClearConversation();
        }
        finally { configuring = false; if (!closed) FocusDraft(); }
    }

    private void ClearConversation()
    {
        confirmClearUntil = 0;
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
