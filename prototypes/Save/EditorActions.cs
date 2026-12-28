using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool pastingImage;

    private bool HandleOutputShortcut(KeyEventArgs e)
    {
        if (workbench && e.Key == Key.Q && (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) ||
            OperatingSystem.IsMacOS() && e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift)))
        {
            e.Handled = true;
            if (!capturing && !editingInk && !loadingImage && !savingImage) AskImage(this,e);
            return true;
        }
        if (e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta)) return false;
        if (workbenchNote?.IsKeyboardFocusWithin == true && e.Key is Key.C or Key.V) return false;
        if (e.Key is Key.C or Key.V && (e.Source is TextBox || Folder.IsKeyboardFocusWithin ||
            Stem.IsKeyboardFocusWithin || PixelsWide.IsKeyboardFocusWithin ||
            PixelsHigh.IsKeyboardFocusWithin || JpegQuality.IsKeyboardFocusWithin)) return false;
        switch (e.Key)
        {
            case Key.S:
                if (Save.IsEnabled && !editingInk && !pastingImage) SaveImage(this, e);
                break;
            case Key.C when editableBytes == null && source != null:
                CopyImageOutput(this, e);
                break;
            case Key.B when !pinExport:
                SaveEditorBaseline(this, e);
                break;
            case Key.T when !pinExport:
                if (!editingInk && !pastingImage) PinCurrent(this, e);
                break;
            case Key.V when !pinExport:
                PasteIntoEditor(this, e);
                break;
            case Key.O when !pinExport:
                if (!capturing && !savingImage && !pastingImage && !editingInk) ChooseImage(this, e);
                break;
            default: return false;
        }
        e.Handled = true;
        return true;
    }

    private async void PasteIntoEditor(object? sender, RoutedEventArgs e)
    {
        bool Busy() => closed || pinExport || capturing || CaptureDialog != null || !IsEnabled ||
            editingInk || loadingImage || savingImage || CropLayer.IsVisible;
        if (Busy() || pastingImage || pastingPins) return;
        pastingImage = true;
        try
        {
            var previous = source;
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (Busy() || previous != source) return;
            if (bitmap == null) { Report("剪贴板中没有图片。请先复制图片，再粘贴到编辑器。"); return; }
            SetSource(CopyBitmapPixels(bitmap));
            Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        }
        catch (Exception error) { if (!closed) Report("粘贴图片失败。" + error.Message); }
        finally { pastingImage = false; }
    }

    private static SKBitmap CopyBitmapPixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        DesktopCapture.CheckImageSize(size.Width, size.Height);
        var copy = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var buffer = new LockedFramebuffer(copy.GetPixels(), size, copy.RowBytes,
                new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul, () => { });
            bitmap.CopyPixels(buffer);
            copy.NotifyPixelsChanged();
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }
}
