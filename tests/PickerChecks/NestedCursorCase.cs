using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Exercise composition using an injected asymmetric cursor, never desktop
    // pixels, a global cursor query or a portal request. Device sampling is a
    // separate native acceptance step.
    internal static async Task CheckNestedCursor(IClassicDesktopStyleApplicationLifetime app)
    {
        var desktop = new PixelRect(-1024,54,1024,640);
        using var frame = new RenderTargetBitmap(desktop.Size,new Vector(96,96));
        using (var dc=frame.CreateDrawingContext()) dc.FillRectangle(Brushes.Teal,new Rect(frame.Size));
        var parent = new RegionPicker(frame,_=>throw new IOException("Unexpected delivery"))
        {
            Focusable=true, physicalBounds=desktop, regionAction=_=>{}, picked=_=>{}, primary=RegionAction.Copy,
            guides=new CaptureGuideSettings(GuideMode:1,GuideEdges:false,GuideCursor:false,GuideMagnifier:false),
            recalled=new PixelRect(112,112,800,288)
        };
        var host = new Window { Width=900,Height=600,WindowDecorations=WindowDecorations.None,Content=parent.Surface() };
        host.Show();
        try
        {
            parent.UseTool(PinTool.Arrow);
            var ink=parent.ink!;
            ink.Color=0xffff00ff;
            ink.Width=6;
            if (!ink.Begin(new(232,208)) || !ink.End(new(480,208))) throw new IOException("Missing arrow");
            parent.RefreshInk();
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout,DispatcherPriority.Background);
            var pin=parent.toolButtons[RegionAction.Pin];
            var button=pin.TranslatePoint(new Point(pin.Bounds.Width/2,pin.Bounds.Height/2),parent)
                ?? throw new IOException("Missing pin button");
            parent.hasPointer=true;
            parent.cursor=button;
            parent.BeginCaption(pin);
            parent.ShowCaption();
            var tip=parent.hoverCaption ?? throw new IOException("Missing hover caption");
            var hotspot=parent.Pixel(button);
            var caption=parent.Pixel(new Point(tip.Box.Left+7,tip.Box.Center.Y));
            var bar=parent.Child!.Bounds;
            var strip=parent.Pixel(new Point(bar.Center.X,bar.Top+2));
            var area=parent.ContentRect();
            Check(app.Windows.Contains(host) && bar.Contains(button) &&
                (area.Width!=desktop.Width || area.Height!=desktop.Height),
                "F01-33 fixture toolbar hover in a scaled selector");

            int calls=0;
            DesktopCapture.LayerPointer? Sprite(PixelRect authorized,PixelSize size)
            {
                if (authorized!=desktop || size!=desktop.Size) throw new IOException("Unexpected sampling area");
                calls++;
                var sprite = new SKBitmap(12,11,SKColorType.Bgra8888,SKAlphaType.Premul);
                sprite.Erase(SKColors.Transparent);
                sprite.SetPixel(3,2,SKColors.Yellow);
                sprite.SetPixel(9,9,SKColors.Red);
                return new DesktopCapture.LayerPointer(new PixelPoint(hotspot.X-3,hotspot.Y-2),sprite);
            }
            SKBitmap Take(Func<PixelRect,PixelSize,DesktopCapture.LayerPointer?> sample)
            {
                using var layers=new Layers(_=>{},null,()=>false,readPointer:sample);
                RegionPicker? child=null;
                layers.Push(parent,_=>{},value=>child=value);
                if (child?.depth!=1) throw new IOException("No nested image: "+parent.layerWarning);
                layers.AcceptLayer();
                return layers.Selected!.Copy();
            }
            Check(parent.guides.NestedCaptureCursor,"F01-33 nested cursor defaults on");
            parent.guides=parent.guides with { NestedCaptureCursor=false };
            using var clean=Take(Sprite);
            Check(calls==0 && clean.GetPixel(360,208)==SKColors.Magenta &&
                clean.GetPixel(360,145)==SKColors.Teal && clean.GetPixel(42,110)!=SKColors.Teal,
                "F01-33 disabled avoids sampler, retains arrow, selected frame and outside shade");
            var background=((ISolidColorBrush)parent.BarBackground).Color;
            var expected=new SKColor(background.R,background.G,background.B);
            Check(clean.GetPixel(strip.X,strip.Y)==expected && clean.GetPixel(caption.X,caption.Y)==expected,
                "F01-33 parent toolbar and visible hover caption survive together in second layer");
            Check(Enumerable.Range(150,70).Any(y=>clean.GetPixel(511,y)!=SKColors.Teal || clean.GetPixel(512,y)!=SKColors.Teal),
                "F01-33 visible center guide retained in nested image");
            parent.guides=parent.guides with { NestedCaptureCursor=true };
            using var stamped=Take(Sprite);
            Check(calls==1 && stamped.GetPixel(hotspot.X,hotspot.Y)==SKColors.Yellow &&
                stamped.GetPixel(hotspot.X+6,hotspot.Y+7)==SKColors.Red &&
                stamped.GetPixel(hotspot.X-1,hotspot.Y)==clean.GetPixel(hotspot.X-1,hotspot.Y),
                "F01-33 injected cursor hotspot, asymmetric pixels and transparency over toolbar");
            Check(stamped.GetPixel(caption.X,caption.Y)==clean.GetPixel(caption.X,caption.Y) &&
                stamped.GetPixel(360,208)==SKColors.Magenta &&
                clean.GetPixel(hotspot.X,hotspot.Y)!=stamped.GetPixel(hotspot.X,hotspot.Y),
                "F01-33 toolbar cursor does not replace the arrow, caption or parent pixels");
            bool NoCursorChange(SKBitmap other) =>
                Enumerable.Range(-11,23).All(dx=>Enumerable.Range(-11,23).All(dy=>
                    clean.GetPixel(hotspot.X+dx,hotspot.Y+dy)==other.GetPixel(hotspot.X+dx,hotspot.Y+dy)));
            using var unavailable=Take((_,_)=>null);
            Check(NoCursorChange(unavailable),"F01-33 no substitute crosshair when the platform has no cursor image");
            if (OperatingSystem.IsWindows())
            {
                // Load the stock arrow resource, not the user's live cursor.
                var stock=LoadCursorW(0,32512);
                using var native=Take((_,_)=>new DesktopCapture.LayerPointer(hotspot,null,stock));
                Check(stock!=0 && !NoCursorChange(native) && native.GetPixel(360,208)==SKColors.Magenta,
                    "F01-33 Windows stock arrow composited over the rendered fixture, no desktop read");
            }
            hotspot=default;
            using var edge=Take(Sprite);
            Check(edge.GetPixel(0,0)==SKColors.Yellow && edge.GetPixel(6,7)==SKColors.Red,
                "F01-33 partially visible cursor clipped at source origin");
            parent.physicalBounds=null;
            using var unbound=Take(Sprite);
            Check(calls==2 && unbound.GetPixel(0,0)==clean.GetPixel(0,0),
                "F01-33 no desktop bounds means no cursor query");
        }
        finally { parent.ClearCaption(); parent.ReleasePreview(); host.Close(); }
    }
}
