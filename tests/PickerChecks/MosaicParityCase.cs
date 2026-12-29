#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Reference geometry and composition from 5aa87bb ScreenCapture.Crop and
    // AnnotationMagnification.DrawRedaction. Use Skia as the rasterizer here:
    // the old brush samples the full source, then paints source-over inside
    // the shape. This is a reference rendering, not a launch of the old app.
    private static SKBitmap Mosaic101(SKBitmap raw,PixelRect mask,int step,CaptureShape? shape)
    {
        using var image=raw.Copy();
        using (var canvas=new SKCanvas(image))
        using (var brush=new SKPaint { BlendMode=SKBlendMode.SrcOver,IsAntialias=false })
        {
            for (int y=mask.Y;y<mask.Bottom;y+=step)
            for (int x=mask.X;x<mask.Right;x+=step)
            {
                int w=Math.Min(step,mask.Right-x),h=Math.Min(step,mask.Bottom-y);
                brush.Color=raw.GetPixel(x+w/2,y+h/2);
                canvas.DrawRect(x,y,w,h,brush);
            }
        }
        return shape?.Apply(image) ?? image.Copy();
    }

    internal Task CheckMosaicParity(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || canReactivate || IsVisible || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Detached mosaic profile required");
        string[] all=["diagonal","alpha"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_MOSAIC_PARITY")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unknown mosaic comparison");

        var size=new PixelSize(263,196);
        var box=new PixelRect(size);
        var mask=new PixelRect(23,41,213,131);
        const int step=17;
        foreach (var route in routes)
        {
            CaptureShape? cut=route=="diagonal" ? new(CaptureShapeMode.Polygon,size,
                [new(0,0),new(size.Width,0),new(0,size.Height)]) : null;
            var model=new RegionInk(size) { Tool=PinTool.Mosaic,Width=step };
            model.Begin(new(mask.Right,mask.Bottom));
            model.End(new(mask.X,mask.Y));
            if (model.Marks.Single().Width!=step) throw new IOException("Lost hand-selected mosaic size");
            using var raw=new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            for (int y=0;y<size.Height;y++)
            for (int x=0;x<size.Width;x++)
                raw.SetPixel(x,y,new SKColor((byte)(x%251),(byte)(255-y),(byte)(x>y?60:200)));
            if (cut==null)
            {
                // Neither centre nor the source underneath it is opaque by
                // assumption. Include a partial block in both dimensions.
                raw.SetPixel(mask.X+8,mask.Y+8,new SKColor(0,0,0,0));
                raw.SetPixel(mask.X+25,mask.Y+8,new SKColor(0,0,255,128));
                raw.SetPixel(mask.Right-5,mask.Bottom-6,new SKColor(0,255,0,128));
            }

            using var old=Mosaic101(raw,mask,step,cut);
            using var original=cut?.Apply(raw) ?? raw.Copy();
            using var frame=CopyInkBase(raw);
            using var shown=RegionPicker.MosaicScene(frame,model,cut,box);
            using var delivered=RenderSelectedPixels(raw,cut,model.InRegion(box));
            string prefix=Path.Combine(Root,"mosaic-"+route);
            File.WriteAllBytes(prefix+"-101-reference.png",EditorInkRenderer.Png(old));
            File.WriteAllBytes(prefix+"-preview.png",EditorInkRenderer.Png(shown));
            File.WriteAllBytes(prefix+"-output.png",EditorInkRenderer.Png(delivered));
            using var png=SKBitmap.Decode(prefix+"-output.png");
            int kept=0, partial=0, clear=0, half=0, protectedPixels=0, previews=0;
            for (int y=0;y<size.Height;y++)
            for (int x=0;x<size.Width;x++)
            {
                var prior=old.GetPixel(x,y);
                var actual=png.GetPixel(x,y);
                var visible=original.GetPixel(x,y);
                // PixelRect.Contains includes Right/Bottom, while raster block
                // fills use the half-open interval of Rectangle.FromLTRB.
                bool inside=x>=mask.X && x<mask.Right && y>=mask.Y && y<mask.Bottom &&
                    (cut==null || visible.Alpha!=0);
                if (!inside)
                {
                    if (actual!=visible || actual!=prior)
                        throw new IOException($"{route} leaked beyond mask at {x},{y}");
                    continue;
                }
                // Work backwards from each delivered pixel. Independent of
                // PinMark.Pixelate and of the old block traversal above.
                int col=(x-mask.X)/step, row=(y-mask.Y)/step;
                int left=mask.X+col*step, top=mask.Y+row*step;
                int w=Math.Min(step,mask.Right-left),h=Math.Min(step,mask.Bottom-top);
                var sample=original.GetPixel(left+w/2,top+h/2);
                if (actual!=sample) throw new IOException($"{route} sample ({x},{y}) {actual}, expected {sample}");
                if (sample.Alpha==255)
                {
                    if (prior!=actual) throw new IOException($"{route} opaque reference mismatch at {x},{y}");
                    kept++;
                    if (w!=step || h!=step) partial++;
                }
                else
                {
                    if (sample.Alpha==0) clear++;
                    if (sample.Alpha==128) half++;
                    if (prior!=actual) protectedPixels++;
                }
                // The vector preview clips with antialiasing. Compare the full
                // exported mask above, and preview pixels clear of that fringe.
                if (cut!=null && (x+.5)/size.Width+(y+.5)/size.Height>1-3d/size.Height) continue;
                var preview=shown.GetPixel(x,y);
                byte Matte(byte c)=>(byte)Math.Round(c*sample.Alpha/255d);
                var expected=new SKColor(Matte(sample.Red),Matte(sample.Green),Matte(sample.Blue));
                if (preview!=expected)
                    throw new IOException($"{route} composited preview ({x},{y}) {preview}, expected {expected}");
                if (sample.Alpha<255) previews++;
            }
            Check(kept>0 && partial>0 && clear>0 && (cut!=null || half==step*step+9*12) && protectedPixels>0 && previews>0,
                $"F02-12 {route}: 1.0.1 opaque matches {kept} including {partial} partial-block pixels; "+
                $"clear {clear}, half {half}, intentionally protected differences {protectedPixels}, matte preview checks {previews}");
        }
        return Task.CompletedTask;
    }
}

internal sealed partial class RegionPicker
{
    internal static SKBitmap MosaicScene(Bitmap frame,RegionInk model,CaptureShape? cut,PixelRect box)
    {
        var picker=new RegionPicker(frame,_=>{}) { ink=model,shape=cut,recalled=box };
        try
        {
            var bounds=new Rect(0,0,box.Width,box.Height);
            picker.Measure(bounds.Size);
            picker.Arrange(bounds);
            var outline=cut?.Preview(bounds) ?? new RectangleGeometry(bounds);
            using var view=new RenderTargetBitmap(box.Size,new Vector(96,96));
            using (var dc=view.CreateDrawingContext())
            {
                dc.FillRectangle(Brushes.Black,bounds);
                dc.DrawImage(frame,bounds);
                dc.FillRectangle(picker.shade,bounds);
                picker.Reveal(dc,bounds,outline);
                picker.DrawSelection(dc,box,bounds,outline,true);
            }
            using var stream=new MemoryStream();
            view.Save(stream,new PngBitmapEncoderOptions());
            return SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("Unreadable selection preview");
        }
        finally { picker.ReleasePreview(); }
    }
}
#endif
