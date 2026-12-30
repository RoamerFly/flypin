#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Exercise the actual options, controls, encoder and editor on a small
// compositor. Only the pixel source is synthetic, with no portal request.
public partial class SaveWindow
{
    private sealed class BarStream : IRecordingCast
    {
        internal volatile int Phase;
        internal int Reads;
        public CastMonitor? Monitor => null;
        public bool HideRecordingControls => false;
        public CancellationToken Revoked => CancellationToken.None;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        internal SKBitmap Sample()
        {
            int phase = Phase;
            var bmp=new SKBitmap(phase==3 ? 720 : 800,phase==4 ? 450 : 500,
                SKColorType.Bgra8888,SKAlphaType.Opaque);
            bmp.Erase(phase switch { 0=>SKColors.Blue,2=>SKColors.Lime,_=>SKColors.Magenta });
            return bmp;
        }
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Reads);
            return Task.FromResult<SKBitmap?>(Phase==5 ? null : Sample());
        }
    }

    internal async Task CheckSharedBar(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var mode=Env("FLYPIN_PORTAL_BAR");
        bool narrow=mode=="narrow", resize=mode=="resize";
        if (mode is not ("standard" or "narrow" or "resize") || !OperatingSystem.IsLinux() || !HasWaylandWindow ||
            !DesktopCapture.UsesPortal || Env("WAYLAND_DISPLAY")!="flypin-check" || Env("DISPLAY")!=null ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("GITHUB_WORKSPACE") is not { } workspace ||
            Root!=Path.Combine(workspace,"artifacts","parity","wayland","capture-shared-"+mode) ||
            app.MainWindow!=this || IsVisible || source!=null || capturing || tray!=null || canReactivate ||
            registered.Count!=0 || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || Screens.All is not [var screen] ||
            screen.Bounds.Width!=(narrow?390:1600) || screen.Scaling!=1)
            throw new IOException("Expected an isolated Weston recorder, "+Screens.Primary?.Bounds);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        var movie=Path.Combine(Root,"shared.mp4");
        var crop=new PixelRect(40,40,320,128);
        await using var sourceStream=new BarStream();
        using var preview=sourceStream.Sample();
        var run=RecordingToolbar.Run(this,new(0,0,800,500),crop,1,Root,sourceStream,preview,false);
        async Task Until(Func<bool> ready,string step)
        {
            while (!ready())
            {
                if (run.IsCompleted) throw new IOException(step+" early finish "+await run);
                if (token.IsCancellationRequested) throw new IOException(step+" "+Message.Text);
                await Task.Delay(45);
            }
        }
        T? Visible<T>() where T:Window=>app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
        bool Fits(Window window,Control c)
        {
            if (!c.IsEffectivelyVisible || c.Bounds.Width<=0 || c.Bounds.Height<=0 ||
                c.TranslatePoint(default,window) is not { } a ||
                c.TranslatePoint(new Point(c.Bounds.Width,c.Bounds.Height),window) is not { } b) return false;
            return a.X>=0 && a.Y>=0 && b.X<=window.ClientSize.Width+0.1 && b.Y<=window.ClientSize.Height+0.1;
        }
        await Until(()=>Visible<RecordingOptions>()?.ClientSize.Width>0,"dialog");
        await Task.Delay(250,token);
        var dialog=Visible<RecordingOptions>()!;
        T Field<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        var start=Field<Button>("start");
        Check(start.IsEffectivelyEnabled && dialog.Camera==null && dialog.Source==0 && !dialog.Clicks &&
            Field<CheckBox>("quick").IsChecked==false && Fits(dialog,start) && Fits(dialog,Field<Button>("cancel")) &&
            dialog.ClientSize.Width==(narrow?390:455) && dialog.ClientSize.Height<=screen.WorkingArea.Height,
            $"F09-09 Weston {mode} usable options {dialog.ClientSize} on {screen.Bounds}");
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window? Controller()=>app.Windows.SingleOrDefault(w=>w.Title=="FlyPin · 录屏" && w.IsVisible);
        await Until(()=>Controller()!=null,"bar");
        var bar=Controller()!;
        string State()=>bar.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t=>t.Name=="recordingStatus")?.Text?.Replace(" ","") ?? "";
        Button? Command(string caption)=>bar.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>
            b.Content as string==caption && b.IsEffectivelyEnabled && Fits(bar,b));
        void Press(string caption) => (Command(caption) ?? throw new IOException("Unreachable "+caption))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool PausedForSize()=>bar==Controller() && State().StartsWith("共享尺寸已改变") &&
            Command("继续")!=null && Command("停止并剪辑")!=null && Command("重录")==null;
        void Sealed(int count)
        {
            var entry=RecordingRecovery.FindAvailable(Root).Single();
            if (entry.Complete!=count || entry.Pending!=0 || !PausedForSize())
                throw new IOException($"Resize failed at {count}: {entry}, {State()}");
        }
        for (int i=0;i<2;i++)
        {
            await Until(()=>State().StartsWith("录制中") && Command("暂停")!=null,"visible controls");
            await Task.Delay(1280,token);
            if (resize)
            {
                // The old crop fits both smaller frames. Never silently use it.
                sourceStream.Phase=i==0 ? 3 : 4;
                await Until(PausedForSize,"same toolbar after source resized "+State());
                Sealed(i+1);
                if (i==1) break;
                foreach (var phase in new[] { 3,5 })
                {
                    sourceStream.Phase=phase;
                    int reads=Volatile.Read(ref sourceStream.Reads);
                    Press("继续");
                    await Until(()=>Volatile.Read(ref sourceStream.Reads)>reads && PausedForSize(),"retry rejected");
                    Sealed(1);
                }
                sourceStream.Phase=2;
                await Task.Delay(550,token);
                Sealed(1);
                Check(PausedForSize(),"F09-15 same bar, width mismatch and missing frame refused, restored size stayed paused");
                Press("继续");
                continue;
            }
            Check(bar==Controller() && bar.ClientSize==(narrow?new Size(390,167):new Size(446,192)) &&
                State().Contains("320×128") && State().Contains(':') && Command("标注")!=null &&
                Command("重录")!=null && Command("停止并剪辑")!=null,
                $"F09-09 {mode} {State()} {bar.ClientSize} restart, draw, pause, stop fit");
            Press("暂停");
            await Until(()=>State().StartsWith("已暂停") && Command("继续")!=null,"sealed");
            if (i==1) break;
            sourceStream.Phase=1;
            await Task.Delay(420,token);
            sourceStream.Phase=2;
            await Task.Delay(250,token);
            Press("继续");
        }
        Press("停止并剪辑");
        await Until(()=>Visible<VideoExportDialog>()!=null,"editor");
        await Task.Delay(420,token);
        await Visible<VideoExportDialog>()!.Export(movie);
        Check(await run.WaitAsync(token)==movie && File.Exists(movie),resize
            ? "F09-15 explicit resume, height changed, two sealed clips open in editor and export" : "F09-09 export from editor");
        await VerifyBarPixels(movie,"Weston "+mode,crop,token);
    }
}
#endif
