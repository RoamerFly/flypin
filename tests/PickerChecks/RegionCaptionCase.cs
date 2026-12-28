using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckLanguageIcons()
    {
        var path = Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE");
        using Bitmap sample = !string.IsNullOrEmpty(path) ? new Bitmap(path) :
            new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        var p = new RegionPicker(sample,_=>throw new IOException("icon check dispatched output")) {
            Focusable=true,picked=_=>{},regionAction=_=>{},primary=RegionAction.Copy,
            recalled=new PixelRect(61,100,873,295)
        };
        var window = new Window { Content=p.Surface(),Width=1024,Height=544,WindowDecorations=WindowDecorations.None };
        window.Show();
        try
        {
            p.UpdateActionBar();
            await Snap(window,"language-icons");
            var ocr = (Avalonia.Controls.Shapes.Path)p.toolButtons[RegionAction.Ocr].Content!;
            var translate = (Avalonia.Controls.Shapes.Path)p.toolButtons[RegionAction.Translate].Content!;
            Check(ocr.Data!.Bounds == new Rect(2,2,18,18) && ocr.StrokeThickness == 1.5 &&
                  ocr.RenderTransform == null && ocr.StrokeLineCap == Avalonia.Media.PenLineCap.Flat,
                  "F01-21 original text scan brackets span 18 pixels without the standard icon scale");
            var pen = new Avalonia.Media.Pen(translate.Stroke,translate.StrokeThickness);
            bool OnLine(double x, double y) => translate.Data!.StrokeContains(pen,new Point(x,y));
            Check(OnLine(1,6) && OnLine(6,1) && OnLine(6,11) && OnLine(4,4) && OnLine(6,6) &&
                  !OnLine(13,5) && OnLine(5,13) && OnLine(5,18) && OnLine(15,11) && OnLine(15,17),
                  "F01-21 translate globe and two scripts share a single vector icon");
            Check(p.Child is Border b && b.CornerRadius == new CornerRadius(12),
                  "F01-21 runtime toolbar region retains 1.0.1 radius");
        }
        finally { window.Close(); }
    }

    internal static async Task CheckClassicCaptions()
    {
        var path = Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE");
        using Bitmap sample = !string.IsNullOrEmpty(path) ? new Bitmap(path) :
            new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        var p = new RegionPicker(sample,_=>throw new IOException("hover dispatched output")) {
            Focusable=true,picked=_=>{},regionAction=_=>{},primary=RegionAction.Copy,
            recalled=new PixelRect(61,100,873,295)
        };
        var window = new Window { Content=p.Surface(),Width=1024,Height=544,WindowDecorations=WindowDecorations.None };
        window.Show();
        try
        {
            p.UpdateActionBar();
            // Wait for the initial native layout and queued focus events. A
            // delayed first macOS render can otherwise cancel a simulated hover.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,
                Avalonia.Threading.DispatcherPriority.Background);
            await Snap(window,"before-hover");
            var bar = p.Child!;
            var a = p.toolButtons[RegionAction.Arrow];
            var s = p.toolButtons[RegionAction.Save];
            string mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
            Check(AutomationProperties.GetHelpText(a)=="箭头（再次点击可调整选区）" &&
                AutomationProperties.GetHelpText(p.toolButtons[RegionAction.Undo])==$"撤销标注（{mod}+Z）" &&
                AutomationProperties.GetHelpText(p.toolButtons[RegionAction.Ask])=="问答" &&
                AutomationProperties.GetHelpText(p.moreButton!)=="更多" &&
                AutomationProperties.GetHelpText(s)==$"保存（{mod}+S）","F01-21 legacy toolbar captions");
            p.BeginCaption(s);
            Check(p.hoverDelay?.Interval==TimeSpan.FromMilliseconds(280) && p.hoverCaption==null,
                "F01-21 captions deferred by 280ms");
            p.BeginCaption(a);
            // Preserve the exact product delay; wait for delivery rather than
            // assuming a new dispatcher can service its first timer within 100ms.
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (p.hoverCaption == null && p.hoverTarget == a && limit.ElapsedMilliseconds < 3000)
                await Task.Delay(30);
            var tip = p.hoverCaption ?? throw new IOException(
                $"F01-21 missing deferred caption, target={p.hoverTarget?.Tag}, timer={p.hoverDelay?.IsEnabled}, " +
                $"elapsed={limit.ElapsedMilliseconds}, enabled={a.IsEffectivelyEnabled}, visible={a.IsEffectivelyVisible}, " +
                $"strip={bar.Bounds}, screen={p.ContentRect()}");
            Check(p.hoverTarget==a && tip.Box.Y==bar.Bounds.Bottom+6 &&
                Math.Abs(tip.Box.Center.X-a.TranslatePoint(new Point(17,17),p)!.Value.X)<.1,
                "F01-21 recent hover wins, centered below strip with six pixel gap");
            await Snap(window,"hover");
            using var layers = new Layers(_=>{});
            RegionPicker? child=null;
            layers.Push(p,_=>{},v=>child=v);
            using var mem = new MemoryStream();
            child!.image.Save(mem,new PngBitmapEncoderOptions());
            using var still = SKBitmap.Decode(mem.ToArray());
            var area=p.ContentRect();
            int Raster(double value,double start) => (int)Math.Floor((value-start)*still.Width/area.Width);
            SKColor At(double x,double y) => still.GetPixel(Raster(x,area.X),Raster(y,area.Y));
            var background=At(tip.Box.X+7,tip.Box.Center.Y);
            var outside=At(tip.Box.X+7,tip.Box.Bottom+3);
            Check(background.Alpha>248 && background!=outside && Enumerable.Range((int)tip.Box.X+10,(int)tip.Box.Width-20)
                .Any(x=>At(x,tip.Box.Center.Y)!=background),
                "F01-33 nested snapshot includes caption background and lettering");
            p.ClearCaption(a);
            Check(p.hoverCaption==null && p.hoverDelay?.IsEnabled==false,"F01-21 pointer leaves without stale caption");
            var bounds=new Rect(200,100,500,350);
            Check(CaptionBounds(new Rect(204,390,490,40),new Rect(659,393,34,34),bounds,new Size(152,32))==
                new Rect(548,352,152,32) &&
                CaptionBounds(new Rect(204,280,490,40),new Rect(207,283,34,34),bounds,new Size(152,32))==
                new Rect(200,326,152,32) &&
                CaptionBounds(new Rect(204,280,490,40),a.Bounds,bounds,new Size(501,30))==default,
                "F01-22 clamp to active monitor, flip above, suppress oversized hint");
        }
        finally { window.Close(); }
    }
}
