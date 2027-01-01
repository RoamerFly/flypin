using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Text;
using System.Text.RegularExpressions;

namespace FlyPin.Desktop;

internal sealed class ClassicSaveChecks : Application
{
    public override void Initialize() { Styles.Add(new FluentTheme()); DesktopTheme.Initialize(this); }

    [STAThread]
    public static int Main()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-ClassicSave-");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            Portable.Data = temp.FullName;
            AppBuilder.Configure<ClassicSaveChecks>().UsePlatformDetect().SetupWithoutStarting();
            var run = SaveWindow.CheckClassicSave(limit.Token);
            _ = run.ContinueWith(_ => limit.Cancel(),TaskScheduler.Default);
            Dispatcher.UIThread.MainLoop(limit.Token);
            run.GetAwaiter().GetResult();
            Console.WriteLine("PASS F03 classic crop, transforms, mask-safe reset, dimensions, six formats, quality, PDF, large output and Enter");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { temp.Delete(true); }
    }
}

public partial class SaveWindow
{
    internal static async Task CheckClassicSave(CancellationToken token)
    {
        static void Check(bool ok,string detail)
        {
            if (!ok) throw new IOException(detail);
        }
        using var raw = new SKBitmap(101,65,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.White);
        raw.SetPixel(0,0,SKColors.Red);
        raw.SetPixel(100,64,SKColors.Blue);
        PinMark[] marks = [new(PinTool.Cover,0xff000000,4,[new(13,15),new(39,43)])];
        using var visible = RegionPicker.RenderSelection(raw,marks);
        var window = new SaveWindow { pinExport = true, ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        window.ConfigureImageSave();
        window.LoadSelection(visible,raw,marks,null,null);
        var e = new RoutedEventArgs();
        async Task Ready()
        {
            await window.pendingPreview.WaitAsync(token);
            if (window.encoded == null || !window.Save.IsEnabled)
                throw new IOException("No valid export: "+window.Message.Text);
        }
        try
        {
            window.Show();
            await Ready();
            window.UpdateLayout();
            Check(window.Info.Text!.Contains("101 × 65") && window.JpegQuality.IsVisible && !window.JpegQuality.IsEnabled,
                "initial information and quality");
            window.PixelsWide.Value = 51;
            Check(window.OutputSize() == (51,33),"lock by width");
            window.PixelsHigh.Value = 26;
            Check(window.OutputSize() == (40,26),"lock by height");
            window.Units.SelectedIndex = 1;
            Check(window.PixelsWide.Value == 100 && window.PixelsHigh.Value == 100,"reset when changing units");
            window.PixelsWide.Value = 50;
            Check(window.PixelsHigh.Value == 50 && window.OutputSize() == (50,32),"percentage rounding");
            window.Locked.IsChecked = false;
            window.PixelsHigh.Value = 75;
            Check(window.PixelsWide.Value == 50 && window.OutputSize() == (50,49),"unlocked dimensions");
            window.Units.SelectedIndex = 0;
            Check(window.OutputSize() == (101,65),"reset to original pixels");
            window.PixelsHigh.Value = 56;
            window.Rotate(null,e);
            Check(window.OutputSize() == (65,101),"right turn resets output");
            using (var rotated = window.CurrentPixels())
                Check(rotated!.GetPixel(64,0) == SKColors.Red && rotated.GetPixel(0,100) == SKColors.Blue,"clockwise 90");
            window.Flip(true);
            using (var flipped = window.CurrentPixels())
                Check(flipped!.GetPixel(0,0) == SKColors.Red && flipped.GetPixel(64,100) == SKColors.Blue,"flip after rotate");
            await Ready();
            window.ToggleCrop(null,e);
            window.saveCrop!.Select(new(8,9),new(58,72));
            Check(window.source!.Width == 101 && window.CropLayer.IsVisible && !window.Save.IsEnabled,"crop must wait for confirmation");
            window.saveCrop.Select(new(43,39),new(15,13));
            window.ToggleCrop(null,e);
            await Ready();
            using (var cropped = window.CurrentPixels())
                Check(cropped!.Width == 28 && cropped.Height == 26 && cropped.GetPixel(3,3) == SKColors.Black,
                    "reselect in transformed image then apply");
            window.ToggleCrop(null,e);
            window.ToggleCrop(null,e);
            Check(!window.CropLayer.IsVisible && window.OutputSize() == (28,26),"empty crop cancels");
            window.ResetSize(null,e);
            await Ready();
            Check(window.source!.Width == 101 && window.source.GetPixel(22,22) == SKColors.Black &&
                raw.GetPixel(22,22) == SKColors.White,"reset must retain opaque annotation");
            window.Format.SelectedIndex = 1;
            window.JpegQuality.Value = 100;
            await Ready();
            window.UpdateLayout();
            var quality = window.JpegQuality.GetVisualDescendants().OfType<TextBox>().First();
            Check(window.JpegQuality.IsEnabled && quality.Text == "100" && quality.Bounds.Width >= 40,
                "JPEG 100 must remain readable");
            foreach (var format in new[] { 0,1,2,3,4,5 })
            {
                var spec = new PreviewSpec(101,65,0,Extensions[format],90,false,true) { Classic = true, SinglePage = true };
                var (preview,bytes) = RenderImage(visible,spec,token);
                using (preview)
                {
                    if (format == 5) Check(Encoding.ASCII.GetString(bytes,0,4) == "%PDF","PDF header");
                    else
                    {
                        using var data = new MemoryStream(bytes);
                        using var image = format == 3 ? RasterExport.ReadTiff(data) : SKBitmap.Decode(data);
                        Check(image?.Width == 101 && image.Height == 65,Extensions[format]+" dimensions");
                    }
                }
            }
            foreach (bool single in new[] { true,false })
            {
                var spec = new PreviewSpec(90,1610,0,".pdf",100,false,false) { Classic = true, SinglePage = single };
                var (preview,bytes) = RenderImage(visible,spec,token);
                using (preview)
                    Check(Regex.Matches(Encoding.ASCII.GetString(bytes),@"/Type\s*/Page\b").Count == (single ? 1 : 2),
                        "single vs paginated PDF");
            }
            CheckSaveSize(100000,1000,".png");
            bool rejected = false;
            try { CheckSaveSize(100000,1001,".png"); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected,"reject >100 million pixels");
            foreach (var (w,h) in new[] { (40000,100), (8000,5000) })
            {
                CheckSaveSize(w,h,".png");
                var spec = new PreviewSpec(w,h,0,".png",100,false,false) { Classic = true };
                var (preview,bytes) = await Task.Run(() => RenderImage(visible,spec,token),token);
                using (preview)
                using (var codec = SKCodec.Create(new MemoryStream(bytes)))
                    Check(codec != null && codec.Info.Width == w && codec.Info.Height == h &&
                        preview.PixelSize == new PixelSize(101,65),"large output must not stretch preview");
            }
            window.Folder.Text = Portable.Data;
            window.Stem.Text = "按回车保存.jpg";
            window.Format.SelectedIndex = 0;
            window.Folder.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
            while (!window.closed && window.IsVisible) await Task.Delay(10,token);
            var path = Path.Combine(Portable.Data,"按回车保存.png");
            using var result = SKBitmap.Decode(path);
            Check(result != null && result.GetPixel(22,22) == SKColors.Black,"Enter accepts pending render and saves visible pixels");
        }
        finally { if (!window.closed) window.Close(); }
    }
}
