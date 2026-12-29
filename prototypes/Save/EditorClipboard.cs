using Avalonia.Interactivity;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool copyingImageOutput;

    private void CheckCopyContext()
    {
        if (closed || closeAfterWrite || closeAfterArchives)
            throw new InvalidOperationException("窗口正在关闭，无法复制图片。");
        if (editableBytes != null || LayerNotice.IsVisible)
            throw new InvalidOperationException("这里保存的是可编辑的 .flypin 副本，请返回图片窗口复制成品图。");
        if (savingImage || quickBusy)
            throw new InvalidOperationException("图片正在保存，请稍后复制。");
        if (loadingImage || pastingImage || capturing || editingInk || preparingPin || !IsEnabled)
            throw new InvalidOperationException("请先完成当前操作，再复制图片。");
        if (source == null) throw new InvalidOperationException("请先打开图片或截图。");
        if (CropLayer.IsVisible)
            throw new InvalidOperationException("请先完成裁剪，或按 Esc 取消裁剪。");
    }

    private Bitmap ReadyCopyPreview()
    {
        CheckCopyContext();
        if (rendering != null || !pendingPreview.IsCompletedSuccessfully)
            throw new InvalidOperationException("请等待图片预览生成后再复制。");
        if (!Save.IsEnabled || encoded == null || preview == null || Preview.Source != preview ||
            Format.SelectedIndex < 0 || Format.SelectedIndex >= Extensions.Length ||
            invalidAspect || PixelsWide.Value == null || PixelsHigh.Value == null ||
            OutputSize() != (preview.PixelSize.Width, preview.PixelSize.Height))
            throw new InvalidOperationException("当前预览不可用，请检查图片尺寸和输出格式。");
        return preview;
    }

    // Keep PDF as one continuous image. In every format, copy what the user
    // sees after scaling, rotation, flips and ink, never the editable source.
    private async Task<byte[]> ImageOutputPng()
    {
        var shown = ReadyCopyPreview();
        if (Format.SelectedIndex == 0) return encoded!.ToArray();

        // Snapshot on the UI thread before yielding. A later edit can dispose
        // the Avalonia bitmap while PNG compression runs in the background.
        var size = shown.PixelSize;
        using var pixels = CopyBitmapPixels(shown);
        pixels.SetImmutable();
        var bytes = await Task.Run(() =>
        {
            using var png = ChatImage.EncodePng(pixels, size.Width, size.Height);
            return png.ToArray();
        });
        if (shown != ReadyCopyPreview()) throw new InvalidOperationException("预览已变化，请重新复制。");
        return bytes;
    }

    private async void CopyImageOutput(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (copyingImageOutput || closed || !IsVisible) return;
        copyingImageOutput = true;
        try
        {
            CheckCopyContext();
            var request = pendingPreview;
            if (!request.IsCompleted)
            {
                Report("正在等待当前图片预览…");
                await request;
                if (closed || !IsVisible || request != pendingPreview) return;
            }
            var shown = ReadyCopyPreview();
            var ticket = currentArchive;
            bool pdf = Extensions[Format.SelectedIndex] == ".pdf";
            var size = shown.PixelSize;
            byte[] bytes;
            if (workbench && workbenchAfter != null)
                bytes = (await BuildFeedback(1,latestOnly:true)).Image ?? throw new IOException("无法读取复拍图。");
            else bytes = await ImageOutputPng();
            if (closed || !IsVisible || shown != ReadyCopyPreview()) return;
            await PublishSelection(bytes);
            if (!closed && shown == preview && !savingImage && !loadingImage)
                Report((pdf ? "已将 PDF 预览复制为整张图片" : "已复制图片") + $"   {size.Width} × {size.Height} px");
            ticket?.SavePng(ArchiveTrigger.Copy, bytes);
        }
        catch (Exception error) { if (!closed && IsVisible) Report(error.Message); }
        finally { copyingImageOutput = false; }
    }
}
