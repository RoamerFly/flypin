#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // On both supported Darwin architectures, ru_maxrss follows two 16-byte
    // timevals and is already in bytes. Process.PeakWorkingSet64 is not a
    // reliable source of the resident high-water mark on macOS.
    [StructLayout(LayoutKind.Explicit, Size=144)]
    private struct DarwinResourceUsage
    {
        [FieldOffset(32)] public long MaxRss;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint="getrusage", SetLastError=true)]
    private static extern int ReadDarwinUsage(int who, out DarwinResourceUsage usage);

    private static long ExportPeakBytes()
    {
        if (OperatingSystem.IsMacOS())
        {
            if (ReadDarwinUsage(0,out var usage)!=0)
                throw new IOException($"getrusage failed ({Marshal.GetLastPInvokeError()})");
            return usage.MaxRss;
        }
        using var process=Process.GetCurrentProcess();
        return process.PeakWorkingSet64;
    }

    internal async Task CheckLargeMemory()
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh directory and detached workbench");

        // A process peak cannot be reset. Run one size per native invocation.
        string? id=Environment.GetEnvironmentVariable("FLYPIN_LARGE_CASES");
        var (width,height)=id switch {
            "wide" => (40000,100),
            "area" => (8000,5000),
            _ => throw new IOException("Run wide and area in separate processes")
        };
        var folder=Directory.CreateDirectory(Path.Combine(Root,"大尺寸")).FullName;
        string path=Path.Combine(folder,id+".png");
        using var sample=new SKBitmap(120,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        SKColor Quadrant(int x,int y) => y==0 ? x==0 ? SKColors.Red : SKColors.Blue :
            x==0 ? SKColors.Green : SKColors.Gold;
        for(int y=0;y<sample.Height;y++)
            for(int x=0;x<sample.Width;x++)
                sample.SetPixel(x,y,Quadrant(x/60,y/40));

        var page=new SaveWindow { pinExport=true, ShowInTaskbar=false };
        try
        {
            page.ConfigureImageSave();
            page.LoadSelection(sample,null,[],null,null);
            page.Folder.Text=folder;
            page.Stem.Text=id;
            page.Format.SelectedIndex=0;
            page.Show();
            page.Locked.IsChecked=false;
            Check(page.PixelsWide.Maximum==100000 && page.PixelsHigh.Maximum==100000,
                "F03-13 save window accepts a 100000 px side");
            page.PixelsWide.Value=width;
            if (id=="area")
            {
                page.PixelsHigh.Value=12501;
                Check(!page.Save.IsEnabled && page.encoded==null && !Directory.EnumerateFiles(folder).Any(),
                    "F03-13 100008000 px blocked before allocating or writing");
            }
            long before=ExportPeakBytes();
            var timer=Stopwatch.StartNew();
            page.PixelsHigh.Value=height;
            Check(page.OutputSize()==(width,height) && page.Save.IsEffectivelyEnabled,
                $"F03-13 manual PNG save enabled at {width}x{height}");
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            page.Closed+=(_,_)=>done.TrySetResult();
            page.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try { await done.Task.WaitAsync(TimeSpan.FromSeconds(24)); }
            catch (TimeoutException)
            {
                throw new IOException($"No export at {width}x{height}: {page.Estimate.Text} / {page.Message.Text}");
            }
            timer.Stop();
            // Sample before decoding the result so validation cannot inflate the save peak.
            long peak=ExportPeakBytes();
            Check(before>0 && peak>=before && page.exportedPath==path && Directory.GetFiles(folder).Single()==path,
                $"F03-13 {id} pid={Environment.ProcessId} requested={width}x{height} before_peak_bytes={before} "+
                $"export_peak_bytes={peak} elapsed_ms={timer.ElapsedMilliseconds}");
            using var output=SKBitmap.Decode(path);
            Check(output!=null && output.Width==width && output.Height==height &&
                Enumerable.Range(0,4).All(i=>output.GetPixel(width*(1+2*(i%2))/4,height*(1+2*(i/2))/4)
                    ==Quadrant(i%2,i/2)),
                $"F03-13 decoded={output?.Width}x{output?.Height} png_bytes={new FileInfo(path).Length}, four quadrants intact");
        }
        finally { if (!page.closed) page.Close(); }
    }
}
#endif
