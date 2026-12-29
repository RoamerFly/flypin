using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal static async Task ShowScrollPreview(Window owner, SKBitmap pixels, bool horizontal, CancellationToken cancel,
        ArchiveTicket? archive = null, int position = -1, int span = 0, CancellationToken captureEnded = default)
    {
        cancel.ThrowIfCancellationRequested();
        var editor = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var token = stop.Token;
        using var bitmap = CopyPreview(pixels);
        var image = new Image { Source = bitmap, Stretch = Stretch.Fill };
        int length = horizontal ? pixels.Width : pixels.Height;
        bool markFrame = position >= 0 && span > 0 && position <= length - span;
        // The viewport belongs to the preview only. Output always reads the
        // unmodified snapshot, including when the pointer was requested.
        var outline = new Border { BorderBrush = Brush.Parse("#22D585"), BorderThickness = new Thickness(1.5),
            IsVisible = markFrame, IsHitTestVisible = false };
        var surface = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Children = { image, outline } };
        var viewer = new ScrollViewer { Content = surface, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new Window
        {
            Title = "FlyPin · 长截图预览", Width = 840, Height = 610, MinWidth = 390, MinHeight = 300,
            Topmost = owner.Topmost, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var fit = new Button { Content = "适合窗口" };
        var actual = new Button { Content = "原大 100%" };
        var smaller = new Button { Content = "−", MinWidth = 34 };
        var larger = new Button { Content = "+", MinWidth = 34 };
        var percent = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
            MinWidth = 58 };
        var copy = new Button { Content = "复制整图" };
        var recognize = new Button { Content = "识字", IsVisible = editor != null };
        var pin = new Button { Content = "贴图", IsVisible = editor != null };
        var quick = new Button { Content = "快速保存", IsVisible = editor != null };
        var save = new Button { Content = "编辑并保存…", IsVisible = editor != null };
        string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        ToolTip.SetTip(copy, "复制长图  " + mod + "+C");
        ToolTip.SetTip(recognize, "识别长图文字  Shift+C");
        ToolTip.SetTip(pin, "置顶长图  " + mod + "+T");
        ToolTip.SetTip(quick, "按快速保存设置写入长图  " + mod + "+Shift+S");
        ToolTip.SetTip(save, "打开图片保存窗口  " + mod + "+S");
        var png = new Button { Content = "保存 PNG…", IsVisible = editor != null };
        var pdf = new Button { Content = "分页 PDF…", IsVisible = editor != null };
        var resume = new Button { Content = "继续拼接", Classes = { "accent" } };
        var note = new TextBlock { Text = "拼接已暂停，关闭预览后继续。", TextWrapping = TextWrapping.Wrap };
        static WrapPanel Row(params Control[] items)
        {
            var row = new WrapPanel();
            foreach (var item in items)
            {
                item.Margin = new Thickness(0, 0, 6, 6);
                row.Children.Add(item);
            }
            return row;
        }
        var actions = Row(copy, recognize, pin, quick, save, png, pdf, resume);
        var bar = new StackPanel { Children = { Row(fit, actual, smaller, percent, larger), actions } };
        var stage = new Border { Background = Brush.Parse("#172A353B"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8), Child = viewer };
        var footer = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 16, Children = {
            new TextBlock { Text = $"{pixels.Width} × {pixels.Height} px" +
                (markFrame ? "\n绿框表示当前画面" : "") }, note
        } };
        Grid.SetColumn(note, 1);
        var panel = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(14),
            Children = { bar, stage, footer } };
        Grid.SetRow(stage, 1);
        Grid.SetRow(footer, 2);
        dialog.Content = panel;

        bool fitting = true;
        double zoom = 1;
        void Resize(double? value = null)
        {
            fitting = !value.HasValue;
            if (viewer.Bounds.Width < 2 || viewer.Bounds.Height < 2) return;
            double dpi = dialog.RenderScaling;
            double full = dpi * Math.Min((viewer.Bounds.Width - 1) / pixels.Width,
                (viewer.Bounds.Height - 1) / pixels.Height);
            double min = Math.Min(.05, full);
            zoom = Math.Clamp(value ?? full, min, 8);
            surface.Width = image.Width = pixels.Width * zoom / dpi;
            surface.Height = image.Height = pixels.Height * zoom / dpi;
            if (markFrame)
            {
                double before = position * zoom / dpi, after = (length - position - span) * zoom / dpi;
                outline.Margin = horizontal ? new Thickness(before, 0, after, 0) : new Thickness(0, before, 0, after);
            }
            percent.Text = $"{zoom * 100:0.#}%";
            smaller.IsEnabled = zoom > min;
            larger.IsEnabled = zoom < 8;
            if (fitting) viewer.Offset = default;
        }
        viewer.SizeChanged += (_, _) => { if (fitting) Resize(); };
        dialog.ScalingChanged += (_, _) => Resize(fitting ? null : zoom);
        fit.Click += (_, _) => Resize();
        actual.Click += (_, _) => Resize(1);
        smaller.Click += (_, _) => Resize(zoom / 1.25);
        larger.Click += (_, _) => Resize(zoom * 1.25);
        viewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y == 0) return;
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
                Resize(zoom * Math.Pow(1.25, e.Delta.Y));
            else if (horizontal && viewer.Extent.Width > viewer.Viewport.Width &&
                     viewer.Extent.Height <= viewer.Viewport.Height)
                viewer.Offset = new Vector(viewer.Offset.X - e.Delta.Y * 72, viewer.Offset.Y);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        byte[] Png()
        {
            using var encoded = ChatImage.EncodePng(pixels, pixels.Width, pixels.Height);
            return encoded.ToArray();
        }
        bool busy = false, closeRequested = false;
        Task pending = Task.CompletedTask;
        async Task Output(ScrollAction action, string? extension, Control? restoreFocus)
        {
            try
            {
                // Record pending before a picker or modal child can re-enter the UI.
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                if (action == ScrollAction.Copy)
                {
                    note.Text = "正在复制整图…";
                    var bytes = await Task.Run(Png, token);
                    token.ThrowIfCancellationRequested();
                    await PinWindow.PublishBitmap(dialog, bytes);
                    token.ThrowIfCancellationRequested();
                    archive?.Save(ArchiveTrigger.Copy, pixels);
                    note.Text = "已复制整图。";
                    return;
                }
                if (editor == null) return;
                if (extension == null)
                {
                    note.Text = action switch
                    {
                        ScrollAction.Ocr => "正在识别长图文字…",
                        ScrollAction.Pin => "正在创建贴图…",
                        ScrollAction.QuickSave => "正在快速保存…",
                        _ => "正在打开图片保存窗口…"
                    };
                    bool complete = await editor.RunScrollAction(action, dialog, pixels, horizontal, token, archive);
                    token.ThrowIfCancellationRequested();
                    note.Text = !complete ? "已取消，仍可预览或保存。" : action switch
                    {
                        ScrollAction.Ocr => "已返回长图预览。",
                        ScrollAction.Pin => captureEnded.IsCancellationRequested ? "已贴出长图。" : "已贴出长图，继续拼接前请移开贴图。",
                        _ => "已保存长图。"
                    };
                    return;
                }
                string? path = await editor.ChooseScrollFile(dialog, extension, token);
                token.ThrowIfCancellationRequested();
                if (path == null) return;
                if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"请使用 {extension} 文件扩展名。");
                note.Text = "正在保存整图…";
                await Task.Run(() => {
                    var existing = InspectExisting(path);
                    var bytes = extension == ".pdf" ? ImagePages.Encode(pixels, horizontal, token) : Png();
                    token.ThrowIfCancellationRequested();
                    editor.WriteFile(new ImageExport(Path.GetDirectoryName(path)!, path, extension, bytes), existing);
                }, token);
                token.ThrowIfCancellationRequested();
                archive?.Save(ArchiveTrigger.Save, pixels);
                note.Text = "已保存 " + Path.GetFileName(path);
            }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) note.Text = "已取消。"; }
            catch (Exception error) { if (!token.IsCancellationRequested) note.Text = error.Message; }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested)
                {
                    actions.IsEnabled = true;
                    if (!closeRequested && dialog.IsVisible && restoreFocus is { IsEffectivelyEnabled:true })
                        restoreFocus.Focus();
                }
                if (closeRequested) Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); });
            }
        }

        void Start(ScrollAction action, string? extension = null)
        {
            if (busy || !pending.IsCompleted || token.IsCancellationRequested ||
                !dialog.IsVisible || !dialog.IsEnabled || editor == null && action != ScrollAction.Copy) return;
            busy = true;
            // Disabling the command row clears the focus target. Preserve it
            // for the modal image editor without activating a passive owner.
            var restoreFocus = action==ScrollAction.Save && extension==null
                ? dialog.FocusManager?.GetFocusedElement() as Control : null;
            actions.IsEnabled = false;
            pending = Output(action, extension,restoreFocus);
        }
        copy.Click += (_, _) => Start(ScrollAction.Copy);
        recognize.Click += (_, _) => Start(ScrollAction.Ocr);
        pin.Click += (_, _) => Start(ScrollAction.Pin);
        quick.Click += (_, _) => Start(ScrollAction.QuickSave);
        save.Click += (_, _) => Start(ScrollAction.Save);
        png.Click += (_, _) => Start(ScrollAction.Save, ".png");
        pdf.Click += (_, _) => Start(ScrollAction.Save, ".pdf");
        resume.Click += (_, _) => dialog.Close();
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key == Key.Escape) dialog.Close();
            else if (ScrollActions.Command(e.Key, e.KeyModifiers) is ScrollAction action &&
                action is ScrollAction.Copy or ScrollAction.Ocr or ScrollAction.Pin or ScrollAction.QuickSave or ScrollAction.Save)
                Start(action);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        dialog.Closing += (_, e) => {
            if (!busy) return;
            e.Cancel = true;
            closeRequested = true;
            note.Text = "正在结束当前操作…";
            stop.Cancel();
        };
        dialog.Closed += (_, _) => stop.Cancel();
        dialog.Opened += (_, _) => Resize();
        void Review()
        {
            if (token.IsCancellationRequested) return;
            resume.Content = "返回长图";
            if (!busy) note.Text = "取帧已停止。可在这里保存，或返回控制窗完成长图。";
        }
        if (captureEnded.IsCancellationRequested) Review();
        using var ended = captureEnded.Register(() => Dispatcher.UIThread.Post(Review));
        using var revoked = cancel.Register(() => Dispatcher.UIThread.Post(() => {
            if (dialog.IsVisible) dialog.Close();
        }));
        try { await dialog.ShowDialog<bool>(owner); }
        finally
        {
            stop.Cancel();
            // The caller owns the snapshot and disposes it after we return.
            await pending;
            image.Source = null;
        }
    }

    private async Task<string?> ChooseScrollFile(Window owner, string extension, CancellationToken token)
    {
#if CLASSIC_NATIVE
        if (scrollFileFixture is { } pick) return pick(extension);
#endif
        string title = extension == ".pdf" ? "保存分页 PDF" : "保存长截图";
        string name = $"FlyPin_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}{extension}";
        string? initial = await FolderAvailable(CurrentFolder, 500, token) ? CurrentFolder : null;
        token.ThrowIfCancellationRequested();
        if (DesktopCapture.UsesPortal)
        {
            var result = await FolderPortal.Choose(owner, title, initial, token, name);
            if (result.Available) return result.Folder;
        }
        using var folder = initial == null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(initial);
        token.ThrowIfCancellationRequested();
        using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = title, SuggestedStartLocation = folder, SuggestedFileName = name,
            DefaultExtension = extension[1..], ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension[1..].ToUpperInvariant()) { Patterns = ["*" + extension] }]
        });
        return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。");
    }
}
