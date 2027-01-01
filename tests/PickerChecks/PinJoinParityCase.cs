using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckPinJoinParity(string directory, CancellationToken stop)
    {
        string previous = Portable.Data;
        string output = Directory.CreateDirectory(Path.Combine(directory, Guid.NewGuid().ToString("N"))).FullName;
        Portable.Data = Directory.CreateDirectory(Path.Combine(output, "env", "data")).FullName;
        SaveWindow? parent = null;
        Window? join = null;
        try
        {
            parent = new SaveWindow();
            parent.Show();
            var original = new SKBitmap(820, 40, SKColorType.Bgra8888, SKAlphaType.Premul);
            original.Erase(SKColors.Teal);
            parent.SetSource(original);
            parent.Stem.Text = "原图未保存";
            parent.JoinImages(parent, new RoutedEventArgs());
            join = parent.OwnedWindows.OfType<Window>().Single(w => w.Title == "多图拼接");
            var content = (Grid)join.Content!;
            var toolbar = content.Children.OfType<StackPanel>().Single();
            var axis = toolbar.Children.OfType<ComboBox>().First();
            var add = toolbar.Children.OfType<Button>().Single(b => Equals(b.Content, "加入当前图片"));
            var pdf = content.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())
                .Single(b => Equals(b.Content, "分页 PDF…"));
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(add);
            Click(add);
            foreach (bool horizontal in new[] { false, true })
            {
                axis.SelectedIndex = horizontal ? 1 : 0;
                if (!pdf.IsEnabled) throw new IOException("PDF unavailable after adding both images");
                Click(pdf);
                while (parent.pinEditor is not { IsVisible: true }) await Task.Delay(10, stop);
                var export = parent.pinEditor;
                await export.pendingPreview.WaitAsync(stop);
                int pages = horizontal ? 2 : 1;
                if (export.scrollAxis != horizontal || export.source?.Width != (horizontal ? 1640 : 820) ||
                    export.source?.Height != (horizontal ? 40 : 80) || export.source.GetPixel(0, 0) != SKColors.Teal ||
                    export.Estimate.Text?.Contains($"PDF · {pages} 页") != true)
                    throw new IOException("Mismatched joined PDF size, direction or page count");
                if (!horizontal) Click(export.CancelExport);
                else
                {
                    export.Folder.Text = output;
                    export.Stem.Text = "横向拼图";
                    await export.SaveImageAsync().WaitAsync(stop);
                    if (export.exportedPath != Path.Combine(output, "横向拼图.pdf") ||
                        !File.ReadAllBytes(export.exportedPath).AsSpan().StartsWith("%PDF-"u8) ||
                        ImageSaveHistory.Load().LastFormat != ".pdf")
                        throw new IOException("Joined PDF was not saved in the selected folder");
                }
                while (parent.pinEditor != null || !pdf.IsEnabled) await Task.Delay(10, stop);
                if (parent.source != original || parent.Stem.Text != "原图未保存" || !join.IsVisible)
                    throw new IOException("Saving or cancelling replaced the source or discarded the join list");
            }
            join.Close();
            while (parent.CaptureDialog != null) await Task.Delay(10, stop);
            return "joined PDF: cancel vertical, export two horizontal pages, keep inputs and original editor";
        }
        finally
        {
            parent?.pinEditor?.Close();
            if (join?.IsVisible == true) join.Close();
            parent?.Close();
            Portable.Data = previous;
        }
    }
}
