#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Show the changing six-bit test image on the actual desktop. No fake
// recording pipe or injected timeline is used for these native captures.
internal sealed partial class MacPauseScreen : IDisposable
{
    private readonly Window window;
    private readonly PixelRect desktop;
    private readonly Border[] bands;
    internal PixelRect Display { get; }
    internal PixelRect Crop { get; }
    internal SKBitmap Preview { get; }

    internal MacPauseScreen(SaveWindow host)
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_CI_MAC_PAUSE")!="native" ||
            Environment.GetEnvironmentVariable("FLYPIN_TEST_MIC")!="tone" ||
            !MacPointer.MacPauseAllowed() || host.Screens.All is not [var screen] ||
            MacPointer.ActiveDisplays() is not [var area] || screen.Bounds!=area ||
            area.Position!=default || screen.Scaling is not (1 or 2))
            throw new IOException("Native Mac recording needs a single pre-authorized display and isolated microphone");
        int scale=(int)screen.Scaling;
        Display=area;
        desktop=new PixelRect(screen.WorkingArea.X+40,screen.WorkingArea.Y+40,320/scale,180/scale);
        Crop=new PixelRect(desktop.X*scale,desktop.Y*scale,320,180);
        var pixels=new PixelSize(area.Width*scale,area.Height*scale);
        if (!screen.WorkingArea.Contains(desktop) || pixels.Width>8192 || pixels.Height>8192 ||
            RecordingToolbar.Layout(area,pixels,Crop,1) is not { Actual:var mapped,Placement:not null } ||
            mapped!=desktop) throw new IOException($"Unexpected Mac recording geometry {desktop}, crop={Crop}");
        var content=new Grid { ColumnDefinitions=new("*,*,*,*,*,*") };
        bands=Enumerable.Range(0,6).Select(i=>{
            var band=new Border { Background=Brushes.Black };
            Grid.SetColumn(band,i);
            content.Children.Add(band);
            return band;
        }).ToArray();
        window=new Window {
            Title="FlyPin pause source",Content=content,Width=desktop.Width,Height=desktop.Height,
            WindowDecorations=WindowDecorations.None,WindowStartupLocation=WindowStartupLocation.Manual,
            Position=desktop.Position,CanResize=false,ShowActivated=false,ShowInTaskbar=false,Topmost=true
        };
        // The toolbar only needs the preview dimensions and its selected
        // pixels. Nothing outside the owned window is read from the desktop.
        Preview=new SKBitmap(pixels.Width,pixels.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        Preview.Erase(SKColors.Black);
    }

    internal bool SystemRoute(ComboBox output) => !output.IsEnabled && output.ItemCount==1 &&
        output.SelectedItem?.ToString()=="由屏幕共享提供";

    internal static string CutMetrics(short[] samples)
    {
        int quiet=0,longest=0,first=0;
        for (int i=0;i<samples.Length;i++)
        {
            quiet=Math.Abs((int)samples[i])<400 ? quiet+1 : 0;
            if (quiet>longest) { longest=quiet; first=i+1-quiet; }
        }
        return longest<480 ? " no gap" : $" gap {first}+{longest}/{samples.Length}";
    }

    private bool Visible() => window.IsVisible && window.PointToScreen(default)==desktop.Position &&
        PixelSize.FromSize(window.ClientSize,1)==desktop.Size && MacPointer.MacPauseOwns(window,desktop);

    internal void CheckSource()
    {
        if (!Visible()) throw new IOException($"Mac recording source obscured or moved, expected {desktop}");
    }

    internal async Task Paint(int marker,CancellationToken stop)
    {
        for (int i=0;i<bands.Length;i++)
            bands[i].Background=Brush.Parse((marker & (1<<i))==0 ? "#181818" : "#e8e8e8");
        if (!window.IsVisible)
        {
            MacPointer.PrepareOverlay(window,picker:true);
            window.Show();
            window.Position=desktop.Position;
            MacPointer.PrepareOverlay(window,picker:true);
        }
        await InkUndoCase.Until(Visible,"Mac pause source did not appear",stop);
        for (int n=0;n<4;n++)
        {
            await Task.Delay(140,stop);
            CheckSource();
            using var image=await DesktopCapture.Grab(desktop,true,stop) ?? throw new IOException("No Mac source pixels");
            CheckSource();
            if (image.Width!=320 || image.Height!=180) throw new IOException("Mac screen and movie scale disagree");
            int observed=0;
            for (int bit=0;bit<6;bit++)
            {
                var gray=image.GetPixel((2*bit+1)*320/12,90).Green;
                if (gray>=180) observed|=1<<bit;
                else if (gray>70) { observed=-1; break; }
            }
            if (observed!=marker) continue;
            if (marker==42)
            {
                using var canvas=new SKCanvas(Preview);
                canvas.DrawBitmap(image,Crop.X,Crop.Y);
            }
            Check(true,$"Mac original window {desktop}, real 320x180 capture marker {marker}");
            return;
        }
        throw new IOException($"Mac pause image not visible: marker {marker}");
    }

    public void Dispose() => window.Close();
}

internal static partial class MacPointer
{
    internal static bool MacPauseAllowed()=>OperatingSystem.IsMacOS() && CGPreflightScreenCaptureAccess()!=0;

    internal static bool MacPauseOwns(Window host,PixelRect area,bool portrait=false,PixelRect? retinaDisplay=null)
    {
        var window=NativeWindow(host);
        var displays=ActiveDisplays();
        if (!MacPauseAllowed() || window==0 || displays.Length!=(portrait?2:1) ||
            !displays.Any(s=>s.Contains(area) && (!portrait || s.Position==default ||
                (retinaDisplay is { Width:800,Height:600 } exact ? s==exact : s is { Width:390,Height:840 }))))
            return false;
        var number=Send(window,sel_registerName("windowNumber"));
        if (number<=0) return false;
        foreach (int x in new[]{area.X+2,area.X+area.Width/2,area.Right-3})
        foreach (int y in new[]{area.Y+2,area.Y+area.Height/2,area.Bottom-3})
            if (ScrollWindowAt(new(x,y))!=number) return false;
        return true;
    }
}
#endif
