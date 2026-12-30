#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private Func<string,Task>? sampleReceiver;

    internal static async Task CheckSampleColor(IClassicDesktopStyleApplicationLifetime app)
    {
        string name=Environment.GetEnvironmentVariable("FLYPIN_SAMPLE_COLOR") ?? "";
        if (name is not ("hex" or "rgb" or "nudge" or "guide" or "boundary") || app.Windows.Any(w=>w.IsVisible) ||
            Portable.Data!=Path.Combine(Root,"env","data")) throw new IOException("Require isolated sample case");
        using var frame=new SKBitmap(1200,800,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(new SKColor(40,61,117));
        if (name=="boundary")
        {
            using var image=new Bitmap(new MemoryStream(EditorInkRenderer.Png(frame)));
            var picker=new RegionPicker(image,_=>throw new IOException("Unexpected capture"));
            var size=new PixelSize(1600,1000);
            foreach (double scale in new[]{1.25,1.5,1.75,2.0})
            {
                var boundsForScale=new Rect(0,0,size.Width/scale,size.Height/scale);
                for (int x=0;x<size.Width;x++)
                {
                    int y=x%size.Height;
                    picker.cursor=new Point(x/scale,y/scale);
                    if (picker.SamplePoint(boundsForScale,size)!=new PixelPoint(x,y))
                        throw new IOException($"Pixel boundary {x},{y} at {scale}");
                    picker.cursor=new Point((x+.999999)/scale,(y+.999999)/scale);
                    if (picker.SamplePoint(boundsForScale,size)!=new PixelPoint(x,y))
                        throw new IOException($"Fraction rounded up at {x},{y} at {scale}");
                }
                Check(true,$"F01-14 {scale} exact and just-inside positions on both axes");
            }
            return;
        }
        for(int x=194;x<=206;x++)
        for(int y=134;y<=146;y++) frame.SetPixel(x,y,new SKColor((byte)(x-185),(byte)(y+41),227));
        if (name=="nudge")
        {
            using var image=new Bitmap(new MemoryStream(EditorInkRenderer.Png(frame)));
            foreach (double scale in new[]{1.25,2.0})
            {
                var panel=new RegionPicker(image,_=>throw new IOException("unexpected action"))
                    {snapPixels=frame,hasPointer=true};
                var size=new Size(frame.Width/scale,frame.Height/scale);
                panel.Measure(size);
                panel.Arrange(new Rect(size));
                panel.cursor=new(200.9/scale,140.8/scale);
                int x=200,y=140;
                foreach (var (key,dx,dy) in new[]{(Key.W,0,-1),(Key.A,-1,0),(Key.S,0,1),(Key.D,1,0)})
                {
                    panel.NudgeCursor(key);
                    x+=dx; y+=dy;
                    Check(panel.CursorColor()==$"#{x-185:X2}{y+41:X2}E3" &&
                        Math.Abs(panel.cursor.X*scale-x-.5)<.001 && Math.Abs(panel.cursor.Y*scale-y-.5)<.001,
                        $"F01-14 {scale}x virtual {key} moves one source pixel ({x},{y}) and samples {panel.CursorColor()}");
                }
            }
            return;
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var area=new PixelRect(0,0,1200,800);
        RegionAction? action=null;
        var result=Select(frame,area,action:a=>action=a,revoked:timeout.Token);
        Window? Current()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        RegionPicker? Panel()=>Current()?.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
        await InkUndoCase.Until(()=>Panel()?.Bounds.Width>300 || result.IsCompleted,"color picker",timeout.Token);
        var host=Current() ?? throw new IOException("No selector");
        try
        {
            host.UpdateLayout();
            var p=Panel()!;
            var map=p.ContentRect();
            p.cursor=new(map.X+map.Width*200.91/1200,map.Y+map.Height*140.89/800);
            p.hasPointer=true;
            var copied=new List<string>();
            p.sampleReceiver=s=>{copied.Add(s);return Task.CompletedTask;};
            void KeyStroke(Key key,KeyModifiers mods=KeyModifiers.None,bool up=false) =>
                p.RaiseEvent(new KeyEventArgs{RoutedEvent=up?KeyUpEvent:KeyDownEvent,Key=key,KeyModifiers=mods});
            if (name!="guide")
            {
                string expected=name=="hex"?"#0FB5E3":"rgb(15, 181, 227)";
                KeyStroke(Key.C,name=="hex"?KeyModifiers.None:KeyModifiers.Shift);
                Check(await result.WaitAsync(timeout.Token)==null && !host.IsVisible && action==null &&
                    copied.SequenceEqual(new[]{expected}), $"F01-13 {name} copies {expected} once and closes without an image");
                return;
            }
            SKBitmap RenderGuides(string id)
            {
                using var output=new RenderTargetBitmap(new PixelSize((int)p.Bounds.Width,(int)p.Bounds.Height),new Vector(96,96));
                using(var canvas=output.CreateDrawingContext()) p.DrawGuides(canvas,map);
                using var stream=new MemoryStream();
                output.Save(stream,new PngBitmapEncoderOptions());
                if(id!="") File.WriteAllBytes(Path.Combine(Root,id+".png"),stream.ToArray());
                return SKBitmap.Decode(stream.ToArray());
            }
            bool Empty() {using var rendered=RenderGuides(""); return rendered.Bytes.All(n=>n==0);}
            Check(Empty() && p.guides.MagnifierZoom==11,"F01-15 no initial overlay, 11x default");
            KeyStroke(Key.LeftAlt,KeyModifiers.Alt);
            using(var lens=RenderGuides("cursor"))
            {
                var midpoint=p.LensBounds(p.MonitorBounds(map,byPointer:true).Intersect(map)).Center;
                var color=lens.GetPixel((int)midpoint.X,(int)midpoint.Y);
                Check(color==frame.GetPixel(200,140) && p.CursorColor()=="#0FB5E3",
                    $"F01-15 Alt lens center matches pixel and sampled colour {color}");
            }
            KeyStroke(Key.LeftAlt,up:true);
            Check(Empty(),"F01-15 releasing left Alt removes cursor overlay");
            var box=new PixelRect(300,190,660,405);
            p.recalled=box;
            KeyStroke(Key.RightAlt,KeyModifiers.Alt);
            using(var lines=RenderGuides("center"))
            {
                var drawn=p.GuideSelection(map);
                int Count(SKBitmap bmp,double x)=>Enumerable.Range(0,bmp.Height).Count(y=>
                    Enumerable.Range((int)x-1,3).Any(ix=>bmp.GetPixel(ix,y).Alpha>0));
                Check(Count(lines,drawn.Center.X)>drawn.Height/2 && Count(lines,drawn.Right)>10 &&
                    Count(lines,p.cursor.X)>10,"F01-15 center, edge extension and crosshair");
                p.guides=p.guides with { GuideThirds=true };
                using var thirds=RenderGuides("thirds");
                double x=drawn.Left+drawn.Width/3;
                Check(Count(thirds,x)-Count(lines,x)>drawn.Height*.3,"F01-15 additional third line when enabled");
            }
            KeyStroke(Key.RightAlt,up:true);
            Check(Empty(),"F01-15 releasing right Alt removes all guides");
            KeyStroke(Key.LeftAlt,KeyModifiers.Alt);
            p.LoseSelectionFocus();
            Check(Empty(),"F01-15 focus-loss handler clears the overlay");
            KeyStroke(Key.LeftAlt,KeyModifiers.Alt);
            KeyStroke(Key.C,KeyModifiers.Control);
            Check(await result.WaitAsync(timeout.Token)==box && action==RegionAction.Copy && copied.Count==0,
                "F01-15 normal copy keeps the selected rectangle and bypasses color receiver");
            await ((SaveWindow)app.MainWindow!).VerifyGuideOutput(frame,area,box);
        }
        finally { if(host.IsVisible) host.Close(); }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyGuideOutput(SKBitmap frame,PixelRect area,PixelRect box)
    {
        SelectionDelivery? item=null;
        await UseSelection(frame,area,box,null,false,null,nested:true,directAction:RegionAction.Copy,deliver:x=>item=x);
        using var result=item ?? throw new IOException("Missing rectangle");
        var image=result.Image;
        Check(image.Width==box.Width && image.Height==box.Height && image.Pixels.All(c=>c==new SKColor(40,61,117)),
            "F01-15 all 267300 pixels of the export are unmarked");
    }
}
#endif
