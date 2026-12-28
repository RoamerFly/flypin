using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task CheckPortalRetake()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Expected desktop");
        var prior = new ReviewAnchor(new(-1280,0,1280,720),new(48,24),new(5,3,18,10),"portal");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach (var key in new[] { Key.Escape,Key.Enter })
        {
            var shot = new ReviewCapture(null,prior);
            var task = Capture(review:shot,cancel:limit.Token);
            while (!task.IsCompleted && !desktop.Windows.Any(w => w.IsVisible && w.Content is RegionPicker))
                await Task.Delay(25,limit.Token);
            if (task.IsCompleted)
            {
                await task;
                throw new IOException("Portal retake skipped confirmation");
            }
            var host = desktop.Windows.Single(w => w.IsVisible && w.Content is RegionPicker);
            host.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key });
            await task.WaitAsync(limit.Token);
            if (key == Key.Escape)
            {
                if (shot.Png!=null || shot.Anchor!=null) throw new IOException("Cancelled retake captured pixels");
                continue;
            }
            if (shot.Png==null || shot.Anchor!=(prior with { Display=new PixelRect(prior.Frame) }))
                throw new IOException("Portal retake used the picker display");
            using var png = SKBitmap.Decode(shot.Png);
            if (png.Width!=18 || png.Height!=10) throw new IOException("Portal retake size changed");
            for (int y=0;y<png.Height;y++)
                for (int x=0;x<png.Width;x++)
                    if (png.GetPixel(x,y)!=new SKColor((byte)(x+5),(byte)(y+3),137))
                        throw new IOException("Retake did not use the confirmed frame");
        }
        var changed = new ReviewCapture(null,prior);
        try
        {
            await Capture(review:changed,cancel:limit.Token);
            throw new InvalidOperationException("Resized portal frame accepted");
        }
        catch (IOException error) when (error.Message.Contains("重新框选") && changed.Png==null) { }
        Console.WriteLine("PASS portal retake, cancel, same-sized replacement pixels and size mismatch");
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckPortalConfirmation(ReviewAnchor prior,string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Expected a desktop session");
        var display = desktop.Windows.First().Screens.All.First().Bounds;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pixels = new SKBitmap(prior.Frame.Width,prior.Frame.Height);
        foreach (bool cancel in new[]{ true,false })
        {
            pixels.Erase(cancel ? SKColors.Green : SKColors.Blue);
            var task = ConfirmPortal(pixels,display,prior,limit.Token);
            await Task.Delay(200,limit.Token);
            var host = desktop.Windows.Single(w => w.IsVisible && w.Content is RegionPicker);
            var picker = (RegionPicker)host.Content!;
            void KeyPress(Key key) => host.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=key });
            KeyPress(Key.Right);
            KeyPress(Key.D1);
            if (task.IsCompleted || picker.recalled!=prior.Selection || !picker.confirmPortal ||
                picker.shape?.Encode()!=prior.Shape || picker.Bounds.Width<=0)
                throw new IOException("Original portal selection was not preserved for confirmation");
            KeyPress(cancel ? Key.Escape : Key.Enter);
            var result = await task.WaitAsync(limit.Token);
            if (result!=(cancel ? (PixelRect?)null : prior.Selection))
                throw new IOException("Portal confirmation did not respect Enter or Escape");
        }
        using var changed = new SKBitmap(240,160);
        try
        {
            await ConfirmPortal(changed,display,prior,limit.Token);
            throw new InvalidOperationException("Different frame accepted");
        }
        catch (IOException) when (prior.Frame!=new PixelSize(240,160)) { }
        File.WriteAllText(Path.Combine(output,"portal-retake.txt"),
            "PASS image-local selection, shaped preview, Escape, Enter and changed-size rejection");
    }
}
