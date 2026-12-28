using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Decode these files separately with Pillow and a PDF renderer, never via
    // FlyPin's loaders. The four corners are different to expose orientation.
    internal async Task CheckFormatFiles(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || tray!=null || IsVisible)
            throw new IOException("Fresh isolated profile required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(27));
        var folder=Directory.CreateDirectory(Path.Combine(Root,"formats")).FullName;
        using var input=new SKBitmap(900,1610,SKColorType.Bgra8888,SKAlphaType.Premul);
        using (var canvas=new SKCanvas(input))
        using (var pen = new SKPaint { BlendMode=SKBlendMode.Src })
        {
            canvas.Clear(SKColors.Transparent);
            void Rect(int x,int y,int w,int h,SKColor color)
            {
                pen.Color=color;
                canvas.DrawRect(x,y,w,h,pen);
            }
            Rect(0,0,320,400,SKColors.Red);
            Rect(580,0,320,400,SKColors.Blue);
            Rect(0,1200,320,410,new SKColor(0,255,0));
            Rect(580,1200,320,410,SKColors.Yellow);
            Rect(250,700,320,160,new SKColor(255,0,0,128));
            Rect(0,1599,900,1,SKColors.Magenta);
            Rect(0,1600,900,1,SKColors.Cyan);
            for (int i=0;i<255;i++) Rect(600+i,650,1,200,new SKColor((byte)i,40,(byte)(255-i)));
        }
        (string name,int index,int quality)[] outputs=[
            ("alpha",0,90),("quality1",1,1),("quality90",1,90),("quality100",1,100),
            ("white",2,90),("rgba",3,90),("still",4,90),("one",5,90),("long",5,90)];
        var filter=Environment.GetEnvironmentVariable("FLYPIN_FORMAT_PARTS")?.Split(',');
        if(filter!=null && filter.Except(outputs.Select(v=>v.name)).Any()) throw new IOException("Unknown output");
        foreach (var (name,index,quality) in outputs)
        {
            if(filter!=null && !filter.Contains(name)) continue;
            var page=new SaveWindow { pinExport=true,ShowInTaskbar=false };
            try
            {
                page.ConfigureImageSave();
                page.LoadSelection(input,null,[],null,null);
                page.Show();
                page.Folder.Text=folder;
                page.Stem.Text=name;
                if(name=="long") page.scrollAxis=false;
                page.Format.SelectedIndex=index;
                if(index==1)
                {
                    if(page.JpegQuality.Value!=90) throw new IOException("Lost JPEG default");
                    page.JpegQuality.Value=quality;
                    page.Format.SelectedIndex=0;
                    if(page.JpegQuality.IsEnabled) throw new IOException("JPEG on PNG");
                    page.Format.SelectedIndex=1;
                }
                page.UpdatePreview();
                await page.pendingPreview.WaitAsync(deadline.Token);
                page.UpdateLayout();
                if(!app.Windows.Contains(page) || !page.JpegQuality.IsEffectivelyVisible ||
                    page.JpegQuality.IsEnabled!=(index==1) || page.JpegQuality.Value!=quality ||
                    page.Preview.Source is not Bitmap preview || page.encoded==null)
                    throw new IOException(name+" form "+page.Message.Text);
                if(index==1)
                {
                    using var png=new MemoryStream();
                    preview.Save(png,new PngBitmapEncoderOptions());
                    using var image=SKBitmap.Decode(png.ToArray());
                    Check(image.GetPixel(450,500).Alpha==0 && image.GetPixel(400,750).Alpha==128 &&
                        image.GetPixel(40,40)==SKColors.Red,"F03-15 "+name+" preview retains visible source");
                }
                var expected=page.encoded;
                await page.SaveImageAsync().WaitAsync(deadline.Token);
                string file=Path.Combine(folder,name+Extensions[index]);
                Check(!page.IsVisible && File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(expected),
                    "F03-14/15/17 "+name+" export "+Extensions[index]+" "+expected.Length);
            }
            finally { if(!page.closed) page.Close(); }
        }
    }
}
