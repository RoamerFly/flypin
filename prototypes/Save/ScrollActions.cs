using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal enum ScrollAction { Preview, Restart, Ocr, Pin, QuickSave, Save, Copy, Pdf, ChangeAxis, TogglePreview, Auto, Done, Cancel }

internal static class ScrollActions
{
    internal static ScrollAction? ToolbarCommand(Key key,KeyModifiers modifiers,bool enabled)
    {
        if (modifiers == KeyModifiers.None && key == Key.Escape) return ScrollAction.Cancel;
        if (!enabled) return null;
        if (modifiers == KeyModifiers.None && key == Key.A) return ScrollAction.Auto;
        if (modifiers == KeyModifiers.None && key == Key.E) return ScrollAction.Done;
        return Command(key,modifiers);
    }

    internal static ScrollAction? Command(Key key, KeyModifiers modifiers)
    {
        if (modifiers.HasFlag(KeyModifiers.Meta) && !OperatingSystem.IsMacOS()) return null;
        if (modifiers == KeyModifiers.None && key == Key.L) return ScrollAction.Restart;
        if (modifiers == KeyModifiers.Shift && key == Key.C) return ScrollAction.Ocr;
        if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
            modifiers == (KeyModifiers.Meta | KeyModifiers.Shift))
            return key == Key.S ? ScrollAction.QuickSave : null;
        if (modifiers is not (KeyModifiers.Control or KeyModifiers.Meta)) return null;
        return key switch
        {
            Key.S => ScrollAction.Save,
            Key.C => ScrollAction.Copy,
            Key.T => ScrollAction.Pin,
            _ => null
        };
    }

    internal static MenuFlyout Menu(Action<ScrollAction> request, bool shortcuts, bool restart = true)
    {
        string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        var menu = new MenuFlyout();
        var items = new List<Control>();
        void Add(ScrollAction kind, string name, string key)
        {
            var item = new MenuItem { Header = shortcuts ? $"{name}    {key}" : name };
            item.Click += (_, _) => { menu.Hide(); request(kind); };
            items.Add(item);
        }
        Add(ScrollAction.Copy, "复制整图", mod + "+C");
        Add(ScrollAction.Pin, "贴出长图", mod + "+T");
        Add(ScrollAction.Ocr, "识别文字", "Shift+C");
        Add(ScrollAction.Save, "编辑并保存…", mod + "+S");
        Add(ScrollAction.QuickSave, "快速保存", mod + "+Shift+S");
        if (restart)
        {
            items.Add(new Separator());
            Add(ScrollAction.Restart, "从当前画面重新开始", "L");
        }
        menu.ItemsSource = items;
        return menu;
    }

    internal static string Message(ScrollAction action) => action switch
    {
        ScrollAction.Copy => "已复制整图",
        ScrollAction.Pin => "已贴出长图",
        ScrollAction.Pdf => "已保存分片 PDF",
        ScrollAction.Save or ScrollAction.QuickSave => "已保存长图",
        _ => "已继续拼接"
    };
}

public partial class SaveWindow
{
    private async void StartLongCapture(bool horizontal)
    {
        if (closed || capturing || !IsEnabled || savingImage || editingInk) return;
        if (CurrentReviewAnchor() is not { Shape:null } anchor || DesktopCapture.UsesPortal)
        {
            ActivateEditor(true,horizontal);
            return;
        }
        try
        {
            var displays = DesktopCapture.Displays(Screens,false).Areas;
            var display = anchor.Resolve(displays);
            if (!displays.Contains(display) && display.Size == anchor.Frame)
            {
                var box = SelectionBounds(display,anchor.Frame,anchor.Selection);
                var single = displays.FirstOrDefault(d => d.Intersect(box) == box);
                if (single.Width <= 0) throw new IOException("请在单个屏幕上重新框选长截图区域。");
                anchor = new ReviewAnchor(single,single.Size,new(box.X-single.X,box.Y-single.Y,box.Width,box.Height),
                    ReviewAnchor.CurrentBackend);
                display = single;
            }
            // Read the current desktop, not the workbench pixels. The saved
            // frame size prevents a DPI change from silently moving the crop.
            await Capture(fixture:display,select:size => anchor.Region(size),horizontal:horizontal);
        }
        catch (OperationCanceledException) { if (!closed) Report("已取消长截图。"); }
        catch (Exception error) { if (!closed) Report("无法沿用原选区。" + error.Message); }
    }

    // The caller owns the immutable stitched bitmap until this task completes.
    // A pin, OCR window or editor must retain its own pixels independently.
    internal async Task<bool> RunScrollAction(ScrollAction action, Window owner, SKBitmap pixels,
        bool horizontal, CancellationToken token, ArchiveTicket? archive)
    {
        token.ThrowIfCancellationRequested();
        if (closed || !owner.IsVisible) return false;
        switch (action)
        {
            case ScrollAction.Pdf:
                string? path = await ChooseScrollFile(owner,".pdf",token);
                if (path == null) return false;
                if (!Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请使用 .pdf 文件扩展名。");
                await Task.Run(() =>
                {
                    var existing = InspectExisting(path);
                    var data = ImagePages.Encode(pixels,horizontal,token);
                    token.ThrowIfCancellationRequested();
                    WriteFile(new ImageExport(Path.GetDirectoryName(path)!,path,".pdf",data),existing);
                },token);
                return true;
            case ScrollAction.Copy:
                var bytes = await Task.Run(() => {
                    using var png = ChatImage.EncodePng(pixels, pixels.Width, pixels.Height);
                    return png.ToArray();
                }, token);
                token.ThrowIfCancellationRequested();
                await PinWindow.PublishBitmap(owner, bytes);
                archive?.Save(ArchiveTrigger.Copy, pixels);
                return true;
            case ScrollAction.Pin:
                var bitmap = CopyPreview(pixels);
                PinWindow pin;
                try { pin = new PinWindow(bitmap, Report) { Archive = archive }; }
                catch { bitmap.Dispose(); throw; }
                AddPin(pin);
                archive?.Save(ArchiveTrigger.Pin, pixels);
                return true;
            case ScrollAction.Ocr:
                var image = SKImage.FromBitmap(pixels) ?? throw new IOException("无法读取长图。");
                OcrWindow dialog;
                try { dialog = new OcrWindow(image, 0) { Archive = archive, Topmost = owner.Topmost }; }
                catch { image.Dispose(); throw; }
                using (token.Register(() => Dispatcher.UIThread.Post(() => {
                    if (dialog.IsVisible) dialog.Close();
                })))
                {
                    // The capture control already owns focus. No second OCR pass
                    // or write to the main editor's current image is required.
                    await dialog.ShowDialog(owner);
                }
                return !token.IsCancellationRequested;
            case ScrollAction.Save:
                return await EditScrollCopy(owner, pixels, horizontal, token, archive);
            case ScrollAction.QuickSave:
                if (!await QuickWrite(owner, pixels, new(pixels.Width,pixels.Height,0,"",92,false,true)))
                    return false;
                archive?.Save(ArchiveTrigger.Save, pixels);
                return true;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }
}
