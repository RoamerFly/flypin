using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    internal async Task<string> CheckRepair(SaveWindow owner, CancellationToken stop)
    {
        Show(owner);
        try
        {
            await Reading.WaitAsync(stop);
            if (!Notice.Contains("缺少文字识别组件") || !retryOcr.IsVisible || !repairOcr.IsVisible)
                throw new IOException("Missing component recovery controls " + Notice);
            repairOcr.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = OwnedWindows.OfType<Window>().Single(w => w.Title == "FlyPin 组件检查与修复");
            dialog.Close();
            await Task.Delay(40, stop);
            editor.Text = "保留校对文字";
            retryOcr.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Reading.WaitAsync(stop);
            if (rotation != 3 || Result != "保留校对文字" || !repairOcr.IsEnabled || !retryOcr.IsVisible)
                throw new IOException("OCR retry lost the edited text or original rotation");
            return "missing OCR, repair dialog, same-angle retry and edited text retained on failure";
        }
        finally { Close(); }
    }
}

public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        var summary = new List<string>();
        string? only = Environment.GetEnvironmentVariable("FLYPIN_ACTION_CASE");
        if (only is null or "places") summary.Add(await CheckSavePlaces(directory, stop));
        if (only is null or "ocr")
        {
            if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "env")))
                throw new IOException("Use an isolated editor build without a staged runtime");
            using var bitmap = new SKBitmap(40, 20);
            bitmap.Erase(SKColors.White);
            var window = new OcrWindow(SKImage.FromBitmap(bitmap), 3);
            summary.Add(await window.CheckRepair(this, stop));
        }
        if (only is null or "delay") summary.Add(await CheckDelayedError(directory, stop));
        if (summary.Count == 0) throw new IOException("Unknown desktop case");
        return string.Join(" / ", summary);
    }
}
