using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Marks and the crop are always in full-resolution source coordinates.
    // 'uncropped' keeps the unmarked original through every destructive view change.
    private PinMark[] editorMarks = [];
    private PinCrop? rawCrop;
    private bool editingInk;

    private void ResetEditorInk()
    {
        editorMarks = [];
        rawCrop = null;
    }

    private PinTransform InkView(SKBitmap original)
    {
        var size = new PixelSize(original.Width, original.Height);
        var view = new PinTransform { Crop = rawCrop };
        for (int i = 0; i < rotation; i++) view = view.Apply(1, size);
        if (flipX) view = view.Apply(3, size);
        if (flipY) view = view.Apply(4, size);
        return view;
    }

    private bool HandleInkShortcut(KeyEventArgs e)
    {
        if (e.Key != Key.E || editableBytes != null || source == null) return false;
        var command = e.KeyModifiers & ~KeyModifiers.Alt;
        if (command is not (KeyModifiers.Control or KeyModifiers.Meta)) return false;
        e.Handled = true;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) ExportImageInk(this, e);
        else EditImageInk(this, e);
        return true;
    }

    private bool CanEditInk()
    {
        if (editingInk || pastingImage || closed || capturing || preparingPin || savingImage || loadingImage ||
            editableBytes != null || !IsEnabled) return false;
        if (source == null) { Report("请先打开图片或截图。"); return false; }
        if (suspended != null) { Report("请先切换到当前视图。"); return false; }
        if (CropLayer.IsVisible) { Report("请先完成裁剪，或按 Esc 取消。"); return false; }
        return true;
    }

    private static SKBitmap HoldPixels(SKBitmap original, PinCrop? area = null)
    {
        var rect = area is { } c ? SKRectI.Create(c.X, c.Y, c.Width, c.Height)
            : SKRectI.Create(0, 0, original.Width, original.Height);
        var held = new SKBitmap();
        if (original.ExtractSubset(held, rect)) return held;
        held.Dispose();
        throw new IOException("无法读取标注区域。");
    }

    private static Bitmap CopyInkBase(SKBitmap original)
    {
        if (original.ColorType == SKColorType.Bgra8888 &&
            original.AlphaType is SKAlphaType.Premul or SKAlphaType.Opaque)
            return CopyPreview(original);
        using var converted = EditorInkRenderer.Render(original, []);
        return CopyPreview(converted);
    }

    private async void EditImageInk(object? sender, RoutedEventArgs e)
    {
        if (!CanEditInk()) return;
        editingInk = true;
        try
        {
            var previous = source!;
            var original = uncropped ?? previous;
            var view = InkView(original);
            var image = CopyInkBase(original);
            PinWindow editor;
            try { editor = new PinWindow(image, Report); }
            catch { image.Dispose(); throw; }
            var marks = await editor.EditForSave(this, editorMarks, view);
            if (closed || marks == null || previous != source || marks.SequenceEqual(editorMarks)) return;
            await ApplyEditorInk(marks);
        }
        catch (Exception error) { if (!closed) Report("无法编辑标注。" + error.Message); }
        finally { editingInk = false; }
    }

    private async Task ApplyEditorInk(PinMark[] next)
    {
        var previous = source!;
        var original = uncropped ?? previous;
        var crop = rawCrop;
        using var held = HoldPixels(original);
        // Rasterize off the UI thread. Hold the original pixels while the editor
        // may be closed or receive a new image from another capture.
        using var composite = next.Length > 0
            ? await Task.Run(() => EditorInkRenderer.Render(held, next)) : null;
        if (closed || previous != source || suspended != null || loadingImage) return;
        composite?.SetImmutable();
        var result = composite == null && crop == null ? original : HoldPixels(composite ?? held, crop);
        if (previous != original) previous.Dispose();
        uncropped = result == original ? null : original;
        source = result;
        editorMarks = next;
        Info.Text = $"{(crop == null ? "原图" : "裁剪")}   {OriginalWidth} × {OriginalHeight} px" +
            (next.Length == 0 ? "" : $"   ·   {next.Length} 个标注");
        RefreshViewTools();
        UpdatePreview();
    }

    private async void ExportImageInk(object? sender, RoutedEventArgs e)
    {
        if (!CanEditInk()) return;
        editingInk = true;
        try
        {
            var previous = source!;
            var original = uncropped ?? previous;
            var marks = editorMarks;
            var view = InkView(original);
            using var raw = HoldPixels(original);
            using var current = CurrentPixels() ?? throw new IOException("无法读取当前视图。");
            var (full, preview) = await Task.Run(() =>
                (EditorInkRenderer.Png(raw), EditorInkRenderer.Png(current)));
            if (!closed && previous == source && view == InkView(original) && suspended == null)
                await SaveInkCopy(full, marks, preview, view);
        }
        catch (Exception error) { if (!closed) Report("无法保存可编辑副本。" + error.Message); }
        finally { editingInk = false; }
    }
}
