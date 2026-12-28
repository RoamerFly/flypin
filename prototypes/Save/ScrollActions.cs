using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal enum ScrollAction { Preview, Restart, Ocr, Pin, QuickSave, Save, Copy }

internal static class ScrollActions
{
    internal static ScrollAction? Command(Key key, KeyModifiers modifiers)
    {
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
        ScrollAction.Pin => "已贴出长图，请移开遮挡",
        ScrollAction.Save or ScrollAction.QuickSave => "已保存长图",
        _ => "已继续拼接"
    };
}

public partial class SaveWindow
{
    // The caller owns the immutable stitched bitmap until this task completes.
    // A pin, OCR window or editor must retain its own pixels independently.
    internal async Task<bool> RunScrollAction(ScrollAction action, Window owner, SKBitmap pixels,
        bool horizontal, CancellationToken token, ArchiveTicket? archive)
    {
        token.ThrowIfCancellationRequested();
        if (closed || !owner.IsVisible) return false;
        switch (action)
        {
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
