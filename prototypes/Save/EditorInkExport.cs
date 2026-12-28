using Avalonia;
using Avalonia.Controls;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task SaveInkCopy(byte[] original, PinMark[] marks, byte[] flattened, PinTransform view)
    {
        if (pinEditor != null) { pinEditor.Activate(); return; }
        if (closed || preparingPin || editableBytes != null || savingImage || capturing || !IsEnabled) return;
        preparingPin = true;
        try
        {
            // Preserve the complete source and reversible transform separately
            // from the already rendered preview in baseline.png.
            var document = new PinDocument(original, marks.ToArray(), false, view, 1);
            var (archive, size) = await Task.Run(() =>
            {
                static PixelSize ReadSize(byte[] bytes)
                {
                    using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false));
                    if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png)
                        throw new IOException("无法读取标注图像。");
                    return new PixelSize(codec.Info.Width, codec.Info.Height);
                }
                var dimensions = view.Crop is { } crop
                    ? new PixelSize(crop.Width, crop.Height) : view.Oriented(ReadSize(original));
                if (dimensions != ReadSize(flattened)) throw new IOException("标注预览与当前视图尺寸不一致。");
                return (LegacyReview.EncodePin(flattened, document), dimensions);
            });
            if (closed || !IsVisible || !IsEnabled || savingImage || capturing) return;

            var editor = new SaveWindow
            {
                pinExport = true, editableBytes = archive, Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            pinEditor = editor;
            editor.PreparePinExport(PinOutput.Layers, flattened, size);
            editor.Title = "FlyPin · 保存可编辑标注副本";
            editor.EditorHeading.Text = "保存可编辑标注副本";
            editor.Stem.Text = "FlyPin_标注_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            editor.LayerNotice.Text = "此 .flypin 文件包含编辑前的完整原图。接收者可还原被裁剪、遮挡或打码的内容。分享前请另存为 PNG 等普通图片。";
            await ShowSaveDialog(editor, this);
            if (closed) return;
            history = editor.history;
            RefreshPlaces();
            UpdateFavorite();
            if (editor.exportedPath is string path) Report("已保存可编辑标注副本   " + path);
        }
        catch (Exception error)
        {
            if (!closed) Report("无法保存可编辑标注副本。" + error.Message);
        }
        finally
        {
            var editor = pinEditor;
            pinEditor = null;
            preparingPin = false;
            if (editor is { closed: false }) editor.Close();
        }
    }
}
