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
    // Isolated synthetic input. No desktop pixels, clipboard writes or remote
    // sharing are needed to test the long screenshot command loop.
    private async Task CheckClassicScroll(string output)
    {
        if (Portable.Data != Path.Combine(output,"env","data") || pins.Count != 0 ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("A fresh isolated desktop profile is required.");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(13));
        using var report = new StreamWriter(Path.Combine(output,"classic-scroll.txt")) { AutoFlush = true };
        void Check(bool ok,string label)
        {
            report.WriteLine((ok ? "PASS " : "FAIL ")+label);
            if (!ok) throw new IOException(label);
        }
        async Task Wait(Func<bool> condition,string label)
        {
            while (!condition())
            {
                if (stop.IsCancellationRequested) throw new IOException(label);
                await Task.Delay(25);
            }
        }
        using var strip = new SKBitmap(192,228,SKColorType.Bgra8888,SKAlphaType.Premul);
        var random = new Random(271);
        for (int y = 0; y < strip.Height; y++)
            for (int x = 0; x < strip.Width; x++) strip.SetPixel(x,y,new SKColor((byte)random.Next(256),(byte)x,(byte)y));
        using var first = HoldPixels(strip,new PinCrop(0,0,192,180));
        using var second = HoldPixels(strip,new PinCrop(0,48,192,180));
        var across = new ScrollSession(first,true);
        using (var mini = across.Thumbnail(192,180))
            Check(mini.GetPixelSpan().SequenceEqual(first.GetPixelSpan()),"horizontal live preview orientation");
        var monitor = Screens.Primary ?? Screens.All.FirstOrDefault()
            ?? throw new IOException("No connected output for long capture check.");
        var area = monitor.WorkingArea.Width > 0 ? monitor.WorkingArea : monitor.Bounds;
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        var region = new PixelRect(70,68,192,180);
        bool horizontal = false, advance = false;
        var longSession = new ScrollSession(first,false);
        Task<SKBitmap?> Read(CancellationToken token) =>
            Task.FromResult<SKBitmap?>((advance ? second : first).Copy());
        var operation = ScrollToolbar.RunSession(longSession,area,region,area.Size,monitor.Scaling,false,
            null,null,stop.Token,Read,changed => horizontal = changed);
        var toolbar = desktop.Windows.Single(w=>w.Title == "FlyPin 滚动截图");
        T Find<T>(string name) where T : Control => toolbar.GetVisualDescendants().OfType<T>().Single(b=>b.Name == name);
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Press(Key key) => toolbar.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        try
        {
            var axis = Find<ComboBox>("direction");
            var done = Find<Button>("done");
            Check(new[] { "restart","toggleLongPreview","splitPdf","quickLong","ocrLong","pinLong","saveLong",
                "done","copyLong","closeLong" }.All(id=>Find<Button>(id).IsEnabled),"one-row direct commands");
            if (!DesktopCapture.UsesPortal)
            {
                Check(desktop.Windows.Any(w=>w.Title == "长图预览" && w.IsVisible),"auto-docked live preview");
                Check(desktop.Windows.Any(w=>w.Title == "长截图选区外遮罩" && w.IsVisible),"non-overlapping shade");
            }
            axis.SelectedIndex = 1;
            await Wait(()=>horizontal && done.IsEnabled,"horizontal axis not applied");
            axis.SelectedIndex = 0;
            await Wait(()=>!horizontal && done.IsEnabled,"vertical axis not restored");
            Check(axis.IsEnabled,"direction change before first movement");
            advance = true;
            var next = toolbar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string == "下一帧");
            if (next.IsVisible) next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>Find<TextBlock>("dimensions").Text == "192 × 228","no stitched frame");
            Check(!axis.IsEnabled,"direction locked on first successful append");
            Press(Key.L);
            await Wait(()=>desktop.Windows.Any(w=>w.Title == "重新开始长截图"), "restart confirmation missing");
            desktop.Windows.Single(w=>w.Title == "重新开始长截图").Close(false);
            await Wait(()=>done.IsEnabled && toolbar.IsEnabled,"restart cancellation did not resume");
            Check(!axis.IsEnabled && !operation.IsCompleted,"cancelled restart keeps stitch");
            Click("pinLong");
            using var result = await operation.WaitAsync(stop.Token);
            Check(result == null && !toolbar.IsVisible && pins.Count == 1,"successful pin closes capture without opening workbench");
            var pin = pins.Single();
            using var saved = SKBitmap.Decode(pin.Png(true));
            Check(saved.Width == 192 && saved.Height == 228 && saved.GetPixel(7,210) == strip.GetPixel(7,210),
                "output preserves stitched pixels without preview borders");
            pin.Close();
        }
        finally
        {
            if (toolbar.IsVisible) toolbar.Close();
        }
    }
}
