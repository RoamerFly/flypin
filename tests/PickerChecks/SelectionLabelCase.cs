using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // S3 already covers the usual oval, eight grip centres and both palettes.
    // Here we keep the full source in memory and exercise the missing cases
    // without an OS capture, pointer movement, monitor switch or desktop write.
    internal static Task CheckSelectionLabel(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["layout","frame","corners","draft"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_SELECTION_LABEL")?.Split(',') ?? all;
        if (cases.Length==0 || cases.Except(all).Any()) throw new IOException("Unknown selection label case");
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || app.Windows.Any(w=>w.IsVisible))
            throw new IOException("Require private label checks");
        var size=new PixelSize(640,176);
        using var raw=new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        var light=new SKColor(233,245,193);
        var dark=new SKColor(38,55,84);
        raw.Erase(light);
        using(var canvas=new SKCanvas(raw))
        using(var fill=new SKPaint {Color=dark}) canvas.DrawRect(360,0,280,176,fill);
        using var source=new Bitmap(new MemoryStream(EditorInkRenderer.Png(raw)));
        var p=new RegionPicker(source,_=>throw new IOException("Unexpected selection dispatch")) {
            regionAction=_=>throw new IOException("Unexpected output"),toolbarHidden=true,origin=new(-1280,-300) };
        p.Measure(new Size(size.Width,size.Height));
        p.Arrange(new Rect(0,0,size.Width,size.Height));
        static bool Near(double a,double b)=>Math.Abs(a-b)<.001;
        // Native frame geometry is in pixels. The 9pt font is 12 logical
        // units; in the 125% 1.0.1 capture-python-example the label is 24px
        // high, its origin at (365,94) and the selection starts at (365,120).
        if (cases.Contains("layout"))
        {
            p.origin=default;
            var sample=p.SelectionLabel(new(365,120,822,399),new Rect(292,96,657.6,319.2),1.25);
            Check(sample.Value=="365, 120   ·   822 × 399 px" && Near(sample.Box.X*1.25,365) &&
                Near(sample.Box.Y*1.25,94) && Near(sample.Box.Height*1.25,24) &&
                Near(sample.At.X+sample.Text.Width/2,sample.Box.Center.X) &&
                Near(sample.At.Y+sample.Text.Height/2,sample.Box.Center.Y),
                $"F01-07 1.0.1 125% reference coords and centred label {sample.Value}, bounds={sample.Box}");
            p.origin=new(-1280,-300);
            foreach(var (scale,line) in new[]{(1d,16),(1.25d,20),(1.5d,24),(2d,32)})
            {
                int edge=(int)(640*scale);
                foreach(int top in new[]{0,line+5,line+6,100})
                {
                    var selection=new PixelRect(edge-2,top,2,37);
                    var label=p.SelectionLabel(selection,new Rect(selection.X/scale,top/scale,2/scale,37/scale),scale);
                    int expected=top==line+6 || top==100 ? top-line-6 : top+5;
                    Check(Near(label.Box.Right*scale,edge) && Near(label.Box.Y*scale,expected) &&
                        Near(label.Box.Height*scale,line+4) && label.Box.Left>=0 &&
                        label.Value==$"{edge-1282}, {top-300}   ·   2 × 37 px",
                        $"F01-07 {scale}x upper threshold / right clamp y={top}->{label.Box.Y*scale}, {label.Value}");
                }
            }
        }
        SKBitmap Read(string name)
        {
            using var rendered=new RenderTargetBitmap(size,new Vector(96,96));
            using (var dc=rendered.CreateDrawingContext()) p.DrawPicker(dc,false);
            string path=Path.Combine(Root,"selection-label-"+name+".png");
            rendered.Save(path,new PngBitmapEncoderOptions());
            return SKBitmap.Decode(path);
        }
        static int Delta(SKColor a,SKColor b)=>Math.Abs(a.Red-b.Red)+Math.Abs(a.Green-b.Green)+Math.Abs(a.Blue-b.Blue);
        static SKColor Dim(SKColor source)
        {
            static byte Over(int channel,int shade)=>(byte)((channel*165+shade*90+127)/255);
            return new(Over(source.Red,18),Over(source.Green,25),Over(source.Blue,30));
        }
        var paper=new SKColor(p.Dark?0xff071d20:0xfff3f8f6);
        var edgeColor=new SKColor(p.Dark?0xff7ceec0:0xff14684f);
        var grip=new SKColor(p.Dark?0xffeffaf2:0xff152f2a);
        var box=new PixelRect(304,73,117,53);
        if (cases.Contains("frame"))
        {
            p.recalled=box;
            using var image=Read("odd");
            var label=p.SelectionLabel(box,p.SelectionBounds(box),1);
            Check(label.Value=="-976, -227   ·   117 × 53 px" && label.Box is {X:304,Y:51,Height:20},
                "F01-07 absolute negative desktop coordinates, raw pixel dimensions and 2px gap");
            Check(image.GetPixel(329,94)==light && image.GetPixel(380,94)==dark &&
                Delta(image.GetPixel(329,148),Dim(light))<=3 && Delta(image.GetPixel(380,148),Dim(dark))<=3,
                "F01-07 unmodified light and dark interior plus exact 90/255 RGB(18,25,30) mask");
            Check(image.GetPixel(325,72)==edgeColor && image.GetPixel(325,73)==edgeColor &&
                image.GetPixel(325,74)==light && image.GetPixel(359,73)==grip && image.GetPixel(304,96)==grip,
                $"F01-07 two-pixel stroke, odd-size grip centres at 362 and 99, samples={image.GetPixel(359,73)}/{image.GetPixel(304,96)}");
            // The 6px corner arc crosses between (1,1) and (2,1).
            bool Filled(int x,int y)=>Delta(image.GetPixel(304+x,51+y),paper)<Delta(image.GetPixel(304+x,51+y),Dim(light));
            Check(!Filled(0,0) && !Filled(1,1) && Filled(2,1) && Filled(6,1) &&
                !Filled(1,18) && Filled(2,18),"F01-07 badge radius 6 at both left corners");
            int textPixels=Enumerable.Range(312,(int)label.Box.Width-16).Sum(x=>
                Enumerable.Range(53,16).Count(y=>Delta(image.GetPixel(x,y),grip)<Delta(image.GetPixel(x,y),paper)));
            Check(textPixels>55,$"F01-07 centred coordinate text rendered, foreground pixels={textPixels}");
        }
        if (cases.Contains("corners"))
        {
            foreach(int x in new[]{0,638})
            foreach(int y in new[]{0,139})
            {
                var narrow=new PixelRect(x,y,2,37);
                p.recalled=narrow;
                using var shot=Read($"corner-{x}-{y}");
                var label=p.SelectionLabel(narrow,p.SelectionBounds(narrow),1);
                int bx=(int)label.Box.Left,by=y==0?5:117;
                int probe=x==0?bx+9:(int)label.Box.Right-10;
                Check(label.Box.Top==by && (x==0?bx==0:label.Box.Right==640) &&
                    shot.GetPixel(probe,by+1)==paper &&
                    shot.GetPixel(x+1,y+1)==grip && shot.GetPixel(x+1,y+36)==grip &&
                    shot.GetPixel(x+1,y+29)==edgeColor,
                    $"F01-07 narrow {narrow}, label={label.Box}, clipped corner grips remain visible, "+
                    $"pixels={shot.GetPixel(probe,by+1)}/{shot.GetPixel(x+1,y+1)}/{shot.GetPixel(x+1,y+36)}");
            }
        }
        if (cases.Contains("draft"))
        {
            p.recalled=null;
            p.anchor=new(304,73);
            p.cursor=new(421,126);
            using var drag=Read("drag");
            p.anchor=null;
            p.recalled=box;
            using var staged=Read("staged");
            Check(Delta(drag.GetPixel(316,52),Dim(light))<=3 && staged.GetPixel(316,52)==paper &&
                drag.GetPixel(330,90)==light && staged.GetPixel(330,90)==light,
                "F01-07 dimension badge appears only on the staged rectangle, source stays exposed during drag");
        }
        return Task.CompletedTask;
    }
}
