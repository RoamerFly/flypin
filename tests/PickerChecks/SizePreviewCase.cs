#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckSizePreview(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a new detached data directory");
        var folder=Directory.CreateDirectory(Path.Combine(Root,"size-preview")).FullName;
        using var raw=new SKBitmap(103,69,SKColorType.Bgra8888,SKAlphaType.Premul);
        for(int y=0;y<raw.Height;y++)
            for(int x=0;x<raw.Width;x++)
                raw.SetPixel(x,y,new SKColor((byte)(2*x),(byte)(3*y),(byte)((x+y)%9*27)));
        var page=new SaveWindow { pinExport=true, ShowInTaskbar=false };
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token=stop.Token;
        void ClickSave()=>page.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Until(Func<bool> ready,string stage)
        {
            for (int i=0;i<320 && !ready();i++) await Task.Delay(15,token);
            if (!ready()) throw new IOException(stage+" / "+page.Message.Text+" / "+page.Estimate.Text);
        }
        async Task CheckDestinationChanged()
        {
            var pane=new SaveWindow { pinExport=true, ShowInTaskbar=false };
            try
            {
                pane.ConfigureImageSave();
                pane.LoadSelection(raw,null,[],null,null);
                pane.Folder.Text=folder;
                pane.Stem.Text="原文件名";
                pane.Show();
                await pane.pendingPreview.WaitAsync(token);
                foreach(bool changePath in new[]{false,true})
                {
                    using var release=new ManualResetEventSlim();
                    var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var pending=pane.SaveImageAsync(path=>
                    {
                        started.TrySetResult();
                        release.Wait(token);
                        return path==folder && Directory.Exists(path);
                    });
                    try
                    {
                        await started.Task.WaitAsync(token);
                        if(changePath) pane.Folder.Text=Directory.CreateDirectory(Path.Combine(Root,"second")).FullName;
                        else pane.Stem.Text="新文件名";
                    }
                    finally { release.Set(); }
                    await pending.WaitAsync(token);
                    Check(pane.IsVisible && pane.Save.IsEnabled && pane.exportedPath==null &&
                        pane.Message.Text?.Contains("请确认后重新保存")==true && !Directory.EnumerateFiles(folder).Any() &&
                        !Directory.EnumerateFiles(pane.CurrentFolder).Any(),
                        "F03-16 do not write to a stale "+(changePath?"directory":"filename"));
                }
            }
            finally { if (!pane.closed) pane.Close(); }
        }
        async Task CheckLateChanges()
        {
            var late=new SaveWindow { pinExport=true, ShowInTaskbar=false };
            try
            {
                late.ConfigureImageSave();
                late.LoadSelection(raw,null,[],null,null);
                late.Folder.Text=folder;
                late.Stem.Text="保存途中更改";
                late.Show();
                await late.pendingPreview.WaitAsync(token);

                // Hold a real save after its bytes are prepared. The probe
                // represents a slow folder, confined to this fresh directory.
                using var releaseProbe=new ManualResetEventSlim();
                var probing=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var save=late.SaveImageAsync(path=>
                {
                    probing.TrySetResult();
                    releaseProbe.Wait(token);
                    return path==folder && Directory.Exists(path);
                });
                try
                {
                    await probing.Task.WaitAsync(token);
                    late.PixelsHigh.Value=51;
                }
                finally { releaseProbe.Set(); }
                await save.WaitAsync(token);
                Check(late.IsVisible && !late.savingImage && late.exportedPath==null &&
                    late.Message.Text?.Contains("请确认后重新保存")==true && !Directory.EnumerateFiles(folder).Any(),
                    "F03-16 changed output during folder check discards stale write");

                late.PixelsHigh.Value=55;
                late.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!late.waitingToSave || late.savingImage) throw new IOException("No queued button action");
                late.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(()=>late.closed && !late.waitingToSave,"cancel pending save");
                await late.pendingPreview.WaitAsync(token);
                Check(late.exportedPath==null && !late.savingImage && !Directory.EnumerateFiles(folder).Any(),
                    "F03-16 cancel while waiting for encoding leaves no output or temporary file");
            }
            finally { if (!late.closed) late.Close(); }
        }
        try
        {
            var part=Environment.GetEnvironmentVariable("FLYPIN_SIZE_PART");
            if (part==null || part=="destination") await CheckDestinationChanged();
            if (part=="destination") return;
            await CheckLateChanges();
            if (Environment.GetEnvironmentVariable("FLYPIN_SIZE_PART")=="late") return;
            page.ConfigureImageSave();
            page.LoadSelection(raw,null,[],null,null);
            page.Folder.Text=folder;
            page.Stem.Text="末次尺寸";
            page.Show();
            if (!app.Windows.Contains(page)) throw new IOException("Missing save UI");
            page.Locked.IsChecked=false;
            page.PixelsWide.Value=74;
            page.PixelsHigh.Value=13;
            page.Locked.IsChecked=true;
            Check(page.OutputSize()==(74,50),"F03-12 pixels relock from width after independent edits");
            page.PixelsHigh.Value=61;
            Check(page.OutputSize()==(91,61),"F03-12 height linked after relock");
            page.Units.SelectedIndex=1;
            page.PixelsHigh.Value=50;
            Check(page.PixelsWide.Value==50 && page.OutputSize()==(52,34),
                "F03-12 height controls percent, 51.5 rounds up and 34.5 down");
            page.Locked.IsChecked=false;
            page.PixelsWide.Value=37;
            page.PixelsHigh.Value=75;
            bool split=page.OutputSize()==(38,52);
            page.Locked.IsChecked=true;
            Check(split && page.PixelsHigh.Value==37 && page.OutputSize()==(38,26),
                "F03-12 independent percentage to linked width");
            page.Rotate(null,new RoutedEventArgs());
            page.PixelsHigh.Value=41;
            page.Units.SelectedIndex=0;
            bool rotated=page.PixelsWide.Value==69 && page.PixelsHigh.Value==103;
            page.PixelsHigh.Value=12;
            page.Units.SelectedIndex=1;
            page.PixelsHigh.Value=50;
            page.ResetSize(null,new RoutedEventArgs());
            Check(rotated && page.PixelsWide.Value==100 && page.PixelsHigh.Value==100 &&
                page.OutputSize()==(103,69) && page.Units.SelectedIndex==1,
                "F03-12 unit cycle on rotated image and reset to original at 100 percent");
            page.Format.SelectedIndex=5;
            page.PixelsHigh.Value=50;
            await page.pendingPreview.WaitAsync(token);
            Check(page.Estimate.Text=="PDF · 52 × 34" && page.Info.Text=="原始 103 × 69    编辑后 103 × 69",
                "F03-16 PDF shows output dimensions, source information preserved");

            page.Format.SelectedIndex=1;
            page.PixelsHigh.Value=60;
            ClickSave();
            page.PixelsHigh.Value=null;
            await Until(()=>!page.waitingToSave,"cancel invalid upper request");
            Check(page.IsVisible && !page.Save.IsEnabled && page.encoded==null &&
                !Directory.EnumerateFiles(folder).Any(),"F03-16 missing numeric value cancels pending click");
            page.PixelsHigh.Value=100;
            page.PixelsWide.Value=100000;
            ClickSave();
            Check(!page.Save.IsEnabled && !page.waitingToSave && !Directory.EnumerateFiles(folder).Any(),
                "F03-16 out-of-range conversion cannot commit stale PDF bytes");
            page.PixelsWide.Value=100;
            page.JpegQuality.Value=9;
            await page.pendingPreview.WaitAsync(token);

            // Let an actual old render finish encoding but delay UI handoff.
            // The new request must win even when it is changed after clicking.
            using var release=new ManualResetEventSlim();
            var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldSpec=new PreviewSpec(103,69,0,".jpg",9,true,true) { Classic=true, SinglePage=true };
            var old=page.pendingPreview=page.RenderLater(oldSpec,()=> { loaded.TrySetResult(); release.Wait(token); });
            string? estimate=null, info=null;
            byte[]? snapshot=null, displayed=null;
            int closing=0;
            page.Closing+=(_,_) =>
            {
                closing++;
                estimate=page.Estimate.Text;
                info=page.Info.Text;
                snapshot=page.encoded;
                if (page.Preview.Source is Bitmap bitmap)
                {
                    using var stream=new MemoryStream();
                    bitmap.Save(stream,new PngBitmapEncoderOptions());
                    displayed=stream.ToArray();
                }
            };
            try
            {
                await loaded.Task.WaitAsync(token);
                page.PixelsHigh.Value=73;
                page.JpegQuality.Value=17;
                Check(page.encoded==null && page.Save.IsEffectivelyEnabled &&
                    page.Estimate.Text=="正在计算文件大小…","F03-16 classic Save accepts pending estimate");
                ClickSave();
                ClickSave();
                page.Rotate(null,new RoutedEventArgs());
                page.Locked.IsChecked=false;
                page.PixelsWide.Value=50;
                page.PixelsHigh.Value=75;
                page.JpegQuality.Value=83;
                Check(page.waitingToSave && !page.savingImage && !Directory.EnumerateFiles(folder).Any(),
                    "F03-16 double click waits for replacement render");
            }
            finally { release.Set(); }
            await old.WaitAsync(token);
            await Until(()=>page.closed && !page.waitingToSave,"save latest preview");
            var output=Directory.EnumerateFiles(folder).Single();
            var data=await File.ReadAllBytesAsync(output,token);
            using var image=SKBitmap.Decode(data);
            using var previewed=SKBitmap.Decode(displayed ?? throw new IOException("No live preview"));
            var spec=new PreviewSpec(34,77,1,".jpg",83,false,false) { Classic=true, SinglePage=true };
            var (reference,bytes)=RenderImage(raw,spec,token);
            using (reference)
                Check(closing==1 && page.exportedPath==output && output.EndsWith(".jpg",StringComparison.Ordinal) &&
                    image is { Width:34,Height:77 } && data.SequenceEqual(bytes) && snapshot!=null &&
                    data.SequenceEqual(snapshot),"F03-12/16 single JPEG at final 34x77, orientation and quality 83");
            Check(estimate==$"预计大小 {data.Length/1024d:0.00} KB  ·  34 × 77" &&
                info=="原始 103 × 69    编辑后 69 × 103","F03-16 final estimate matches delivered byte count");
            Check(previewed is { Width:69,Height:103 } && Enumerable.Range(0,69*103).All(i=>
                previewed.GetPixel(i%69,i/69)==raw.GetPixel(i/69,68-i%69)),
                "F03-16 preview retains all rotated edit pixels independent of JPEG output aspect");
        }
        finally { if (!page.closed) page.Close(); }
    }
}
#endif
