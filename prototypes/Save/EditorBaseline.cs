using Avalonia.Interactivity;
using System.Xml.Linq;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ReviewAnchor? editorAnchor;
    private bool savingBaseline;
    private Action<LegacyReview>? baselineAdded;

    private async void SaveEditorBaseline(object? sender, RoutedEventArgs args)
    {
        if (closed || savingBaseline || capturing || pinExport || editingInk || pastingImage ||
            loadingImage || savingImage || !IsEnabled || CaptureDialog != null) return;
        if (source == null) { Report("请先截图或打开图片。"); return; }
        if (CropLayer.IsVisible) { Report("请先完成或取消裁剪。"); return; }
        savingBaseline = true;
        try
        {
            var previous = source;
            var anchor = CurrentReviewAnchor();
            var note = await AskBaselineNote(anchor != null, suspended == null && editorMarks.Length > 0);
            if (closed || note == null) return;
            if (source != previous || loadingImage || capturing)
            {
                Report("当前图片已变化，请重新选择保存为基准。");
                return;
            }

            // A comparison baseline contains only the visible pixels, never
            // the original hidden by a crop, mosaic or cover annotation.
            using var pixels = CurrentPixels() ?? throw new IOException("无法读取当前视图。");
            var taken = DateTime.Now;
            var home = Path.Combine(Portable.Data, "history");
            var info = new XElement("ReviewInfo", new XElement("Captured", taken),
                new XElement("Note", note), new XElement("Marks"));
            if (anchor != null) info.AddFirst(anchor.Xml());
            Report("正在保存对照基准…");
            pendingArchives++;
            try
            {
                var entry = await Task.Run(() => LegacyReview.Store(home, taken, info,
                    EditorInkRenderer.Png(pixels), null, CancellationToken.None));
                if (closed) return;
                Report(anchor == null ? "基准已保存。按 Ctrl+H 打开截图历史，选择“重新框选”复拍。"
                    : "基准已保存。按 Ctrl+H 打开截图历史，选择“原位复拍”进行对照。");
                baselineAdded?.Invoke(entry);
            }
            finally { FinishArchive(); }
        }
        catch (Exception error) { if (!closed) Report("无法保存对照基准。" + error.Message); }
        finally { savingBaseline = false; }
    }
}
