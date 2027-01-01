using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckLongRecovery(string directory, CancellationToken stop)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("An isolated desktop is required");
        const int width = 128, height = 160, shift = 48;
        using var source = new SKBitmap(width, height + shift, SKColorType.Bgra8888, SKAlphaType.Premul);
        var random = new Random(419);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                source.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)y, (byte)x));
        using var first = new SKBitmap();
        using var second = new SKBitmap();
        if (!source.ExtractSubset(first, new SKRectI(0, 0, width, height)) ||
            !source.ExtractSubset(second, new SKRectI(0, shift, width, height + shift)))
            throw new IOException("Cannot prepare overlapping synthetic frames");
        var session = new ScrollSession(first, false);
        if (session.Append(second) != shift) throw new IOException("Synthetic frame alignment failed");

        using var revoked = new CancellationTokenSource();
        int reads = 0;
        Task<SKBitmap?> Interrupted(CancellationToken token)
        {
            reads++;
            revoked.Cancel();
            return Task.FromCanceled<SKBitmap?>(token);
        }
        var area = new PixelRect(0, 0, 1024, 768);
        var run = ScrollToolbar.RunSession(session, area, new PixelRect(24, 24, width, height),
            area.Size, 1, false, null, null, revoked.Token, Interrupted);
        var bar = desktop.Windows.Single(w => w.Title == "FlyPin 滚动截图");
        static Button ButtonNamed(Window window, string name) =>
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == name);
        static void Click(Button button)
        {
            if (!button.IsVisible || !button.IsEnabled) throw new IOException("Unavailable " + button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            var next = ButtonNamed(bar, "下一帧");
            if (next.IsVisible) Click(next);
            while (bar.Title != "FlyPin · 长截图已停止" && !run.IsCompleted) await Task.Delay(20, stop);
            if (run.IsCompleted || reads != 1 || next.IsVisible ||
                bar.GetVisualDescendants().OfType<CheckBox>().Any(box => box.IsVisible))
                throw new IOException("Interrupted session did not switch to output-only mode");
            bar.RaiseEvent(new KeyEventArgs { Key = Key.L, RoutedEvent = InputElement.KeyDownEvent });
            var preview = ButtonNamed(bar, "预览");
            Click(preview);
            Window? dialog;
            while ((dialog = bar.OwnedWindows.OfType<Window>().SingleOrDefault(
                w => w.Title == "FlyPin · 长截图预览" && w.IsVisible)) == null) await Task.Delay(20, stop);
            Click(ButtonNamed(dialog, "返回长图"));
            while (!preview.IsEnabled || !bar.IsEnabled) await Task.Delay(20, stop);
            Click(ButtonNamed(bar, "完成"));
            using var result = await run.WaitAsync(stop);
            if (reads != 1 || result == null || result.Width != width || result.Height != height + shift ||
                !result.GetPixelSpan().SequenceEqual(source.GetPixelSpan()))
                throw new IOException("Interrupted session lost pixels or requested another capture");
            return "interrupted scroll retained 128x208 exact pixels, restart disabled, preview and finish without recapture";
        }
        finally
        {
            if (!run.IsCompleted) bar.Close();
        }
    }
}
