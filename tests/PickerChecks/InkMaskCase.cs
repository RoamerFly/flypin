using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckInkMask(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate ||
            tray!=null || IsVisible) throw new IOException("Fresh isolated profile required");
        string[] all=["grid","alpha","overlap","cover","watermark","editor","outside"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_INK_MASK")?.Split(',') ?? all;
        if (cases.Length==0 || cases.Except(all).Any()) throw new IOException("Unknown mask case");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(27));
        var token=limit.Token;
        var size=new PixelSize(244,162);
        static SKBitmap Sheet(PixelSize s)
        {
            var frame=new SKBitmap(s.Width,s.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            for(int y=0;y<s.Height;y++)
                for(int x=0;x<s.Width;x++)
                    frame.SetPixel(x,y,new SKColor((byte)x,(byte)y,x>y?(byte)50:(byte)222));
            return frame;
        }
        async Task Style(RegionInk model,string field,string before,string after,bool apply,string? snap=null)
        {
            var editing=EditAnnotationStyle(this,model,()=>true);
            Window? Dialog()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="编辑标注");
            await InkUndoCase.Until(()=>Dialog()!=null,"style window",token);
            var window=Dialog()!;
            window.UpdateLayout();
            var items=window.GetVisualDescendants().ToArray();
            var input=items.OfType<TextBox>().Single(c=>c.Name==field);
            Check(string.Equals(input.Text,before,StringComparison.OrdinalIgnoreCase),
                field+" reopened value "+input.Text+" expected "+before);
            if (model.Marks[model.Selected].Tool==PinTool.Cover)
                Check(!items.OfType<TextBox>().Any(c=>c.Name=="markWidth"),"F02-13 solid fill has no width control");
            if (model.Marks[model.Selected].Tool==PinTool.Mosaic)
                Check(!items.OfType<TextBox>().Any(c=>c.Name=="markColor"),"F02-12 block size without colour control");
            input.Text=after;
            if(snap!=null) await Snap(window,snap);
            items.OfType<Button>().Single(c=>c.Name==(apply?"applyMarkStyle":"cancelMarkStyle"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (await editing.WaitAsync(token)!=apply) throw new IOException("Style unexpectedly rejected or applied");
        }
        static PinMark Mosaic(int x,int y,int w,int h,int block) =>
            new(PinTool.Mosaic,0xff000000,block,[new(x,y),new(x+w,y+h)]);

        // Independent version of AnnotationMagnification.cs DrawRedaction's
        // grid. Use global coordinates and then clip the sample to the crop.
        static SKColor Expected(SKBitmap raw,PixelRect crop,int x,int y,PixelRect mask,int block)
        {
            if (x<mask.X || x>=mask.Right || y<mask.Y || y>=mask.Bottom) return raw.GetPixel(x,y);
            int Centre(int p,int start,int end,int left,int right)
            {
                int a=p-(p-start)%block;
                return Math.Clamp(a+Math.Min(block,end-a)/2,left,right-1);
            }
            return raw.GetPixel(Centre(x,mask.X,mask.Right,crop.X,crop.Right),
                Centre(y,mask.Y,mask.Bottom,crop.Y,crop.Bottom));
        }
        Show();
        try
        {
            foreach (var id in cases)
            {
                using var raw=Sheet(size);
                if (id=="grid")
                {
                    var model=new RegionInk(size) { Tool=PinTool.Mosaic };
                    model.Begin(new(216,139));
                    model.Move(new(21,32));
                    Check(model.ShapeGuide is { Tool:PinTool.Mosaic } && model.Marks.Length==0,
                        "F02-12 reverse drag is a guide until release");
                    model.End(new(21,32));
                    model.SelectMark(0);
                    await Style(model,"markWidth","28","13",true,"mosaic-style");
                    await Style(model,"markWidth","13","35",false);
                    var stored=LegacyReview.ConvertMark(LegacyReview.WriteMark(model.Marks.Single()),size);
                    Check(stored.Width==13,"F02-12 custom block size survives cancellation and XML restore");
                    var mask=new PixelRect(21,32,195,107);
                    using var frame=CopyInkBase(raw);
                    foreach(var crop in new[]{new PixelRect(0,0,244,162),new(32,42,164,86),new(25,36,6,4),new(222,19,13,12)})
                    {
                        using var part=new SKBitmap();
                        if(!raw.ExtractSubset(part,SKRectI.Create(crop.X,crop.Y,crop.Width,crop.Height)))
                            throw new IOException("Synthetic crop");
                        using var visible=RegionPicker.MaskView(frame,model,crop);
                        using var output=RegionPicker.RenderSelection(part,model.InRegion(crop));
                        int wrong=0;
                        for (int y=0;y<crop.Height;y++)
                            for (int x=0;x<crop.Width;x++)
                            {
                                var expected=Expected(raw,crop,x+crop.X,y+crop.Y,mask,13);
                                if (output.GetPixel(x,y)!=expected || visible.GetPixel(x,y)!=expected) wrong++;
                            }
                        Check(wrong==0,$"F02-12 grid {crop} diagonal, clipped sample and partial edge, preview/output errors {wrong}");
                    }
                }
                else if (id=="outside")
                {
                    PinMark[] offscreen=[Mosaic(-95,23,37,71,7),Mosaic(257,82,69,23,13),
                        Mosaic(17,206,88,23,7),Mosaic(53,-47,38,27,9)];
                    using var output=RegionPicker.RenderSelection(raw,offscreen);
                    Check(output.GetPixelSpan().SequenceEqual(raw.GetPixelSpan()),
                        "F02-12 masks beyond each crop edge neither sample nor write outside the pixels");
                }
                else if (id=="alpha")
                {
                    raw.Erase(SKColors.Red);
                    raw.SetPixel(14,14,SKColors.Transparent);
                    raw.SetPixel(26,14,new SKColor(0,0,255,128));
                    using var result=EditorInkRenderer.Render(raw,[Mosaic(8,8,24,12,12)]);
                    var path=Path.Combine(Root,"mosaic-alpha.png");
                    File.WriteAllBytes(path,EditorInkRenderer.Png(result));
                    using var png=SKBitmap.Decode(path);
                    for (int y=8;y<20;y++) for(int x=8;x<32;x++)
                    {
                        var expected=raw.GetPixel(x<20?14:26,14);
                        if (png.GetPixel(x,y)!=expected) throw new IOException("Transparent mosaic leaked original at "+x+","+y);
                    }
                    Check(png.GetPixel(32,12)==SKColors.Red && png.GetPixel(7,12)==SKColors.Red &&
                        raw.GetPixel(10,10)==SKColors.Red,"F02-12 full RGBA replacement, no clear or half-alpha leakage, unchanged original");
                }
                else if (id=="overlap")
                {
                    var under=new PinMark(PinTool.Pen,0xffc01234,7,[new(18,57),new(153,57)]);
                    var first=Mosaic(10,15,106,88,14);
                    var last=Mosaic(38,26,97,69,11);
                    using var output=EditorInkRenderer.Render(raw,[first,under,last]);
                    int wrong=0;
                    for (int y=26;y<95;y++) for(int x=38;x<135;x++)
                        if (output.GetPixel(x,y)!=Expected(raw,new(0,0,244,162),x,y,new(38,26,97,69),11)) wrong++;
                    Check(wrong==0 && output.GetPixel(31,57)==new SKColor(0xffc01234),
                        "F02-12 masks sample the same original and cover earlier strokes in order, mismatches="+wrong);
                }
                else if (id=="cover")
                {
                    var model=new RegionInk(size) { Tool=PinTool.Pen,Color=0xff1832af,Width=2 };
                    model.Begin(new(20,40)); model.End(new(210,40));
                    model.Tool=PinTool.Cover;
                    model.Begin(new(44,27)); model.Move(new(123,91));
                    Check(model.ShapeGuide is { Tool:PinTool.Cover } && model.Marks.Length==1,
                        "F02-13 guide before release");
                    model.End(new(123,91));
                    var original=model.Marks[0];
                    using (var black=EditorInkRenderer.Render(raw,model.Marks))
                        Check(model.Marks[1].Color==0xff000000 && black.GetPixel(60,40)==SKColors.Black,
                            "F02-13 first cover is opaque black after switching pen colour");
                    model.SelectMark(1);
                    await Style(model,"markColor","#000000","#109840",true,"cover-style");
                    await Style(model,"markColor","#109840","#ff00aa",false);
                    var xml=LegacyReview.WriteMark(model.Marks[1]);
                    var stored=LegacyReview.ConvertMark(xml,size);
                    xml.SetElementValue("CustomFill",false);
                    Check(stored.Color==0xff109840 && LegacyReview.ConvertMark(xml,size).Color==0xff000000 &&
                        model.Marks[0]==original,"F02-13 independent custom colour, legacy default and cancelled change");
                    raw.SetPixel(53,38,SKColors.Magenta);
                    using var result=EditorInkRenderer.Render(raw,[original,stored,Mosaic(43,28,110,84,20)]);
                    var path=Path.Combine(Root,"solid-mask.png");
                    File.WriteAllBytes(path,EditorInkRenderer.Png(result));
                    using var png=SKBitmap.Decode(path);
                    for(int y=27;y<91;y++) for(int x=44;x<123;x++)
                        if (png.GetPixel(x,y)!=new SKColor(0xff109840)) throw new IOException("Unmasked pixel at "+x+","+y);
                    Check(png.Pixels.All(c=>c!=SKColors.Magenta) && png.GetPixel(54,26)==raw.GetPixel(54,26),
                        "F02-13 saved opaque fill across old ink and mosaic, protected centre unavailable to other blocks");
                }
                else if (id=="watermark")
                {
                    var model=new RegionInk(size) { Tool=PinTool.Watermark };
                    model.AddText(new(24,30),"FlyPin");
                    model.SelectMark(0);
                    await Style(model,"markOpacity","45","37",true);
                    var serialized=LegacyReview.WriteMark(model.Marks.Single());
                    var restored=new RegionInk(size);
                    restored.Load([LegacyReview.ConvertMark(serialized,size)]);
                    restored.SelectMark(0);
                    await Style(restored,"markOpacity","37","100",false,"watermark-reopen");
                    var p=restored.Marks[0].Points[0];
                    restored.Begin(new(p.X+2,p.Y+2)); restored.End(new(p.X+32,p.Y+14));
                    raw.Erase(SKColors.Transparent);
                    using var result=EditorInkRenderer.Render(raw,restored.Marks);
                    var path=Path.Combine(Root,"watermark-37.png");
                    File.WriteAllBytes(path,EditorInkRenderer.Png(result));
                    using var png=SKBitmap.Decode(path);
                    Check(restored.Marks[0].Points[0]==new MarkPoint(54,42) && restored.Marks[0].Label!.Opacity==37 &&
                        png.Pixels.Max(c=>c.Alpha) is >=90 and <=96 &&
                        Enumerable.Range(0,54).All(x=>Enumerable.Range(0,162).All(y=>png.GetPixel(x,y).Alpha==0)),
                        "F02-15 reopened style and cancelled change, moved and exported actual PNG at 37%");
                    await Style(restored,"markOpacity","37","5",true);
                    await Style(restored,"markOpacity","5","100",true);
                    Check(restored.Marks[0].Label!.Opacity==100,"F02-15 exact minimum and maximum");
                }
                else
                {
                    var editor=new PinWindow(CopyInkBase(raw),Report);
                    var done=editor.EditForSave(this,[],default);
                    try
                    {
                        await InkUndoCase.Until(()=>editor.IsVisible,"image editor",token);
                        editor.UpdateLayout();
                        editor.MaskPalette();
                    }
                    finally { if (editor.IsVisible) editor.Close(); }
                    await done.WaitAsync(token);
                }
            }
        }
        finally { Hide(); }
    }
}

internal sealed partial class RegionPicker
{
    internal static SKBitmap MaskView(Bitmap image, RegionInk ink, PixelRect crop)
    {
        var picker=new RegionPicker(image,_=>{}) { ink=ink };
        try
        {
            using var stream=new MemoryStream();
            picker.RenderInk(crop,ink.Marks).Save(stream,new PngBitmapEncoderOptions());
            return SKBitmap.Decode(stream.ToArray());
        }
        finally { picker.ReleasePreview(); }
    }
}

internal sealed partial class PinWindow
{
    internal void MaskPalette()
    {
        void Choose(string label)=>this.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==label)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Choose("画笔");
        Choose("●");
        uint penColour=inkColor;
        Choose("遮挡");
        Check(tool==PinTool.Cover && inkColor==0xff000000 && penColour!=inkColor,
            "F02-13 independent initial black cover in the image editor");
        Choose("●");
        uint custom=inkColor;
        Choose("画笔");
        Check(inkColor==penColour,"F02-13 prior pen preserved");
        Choose("遮挡");
        Check(inkColor==custom && custom!=0xff000000,"F02-13 custom solid choice retained separately");
        Choose("水印");
        Check(inkColor==0xffffffff && watermarkOpacity==45 && fontSize>=20,"F02-15 separate white watermark defaults");
    }
}
