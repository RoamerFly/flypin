using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed class WaylandLiveInk : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (args is not ["record-gnome-ink-live"] || !OperatingSystem.IsLinux() ||
            Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("HOME") is not { } home || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || home!=Env("XDG_RUNTIME_DIR") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Env("WAYLAND_DISPLAY")!="flypin-test" || Env("DISPLAY")!=null ||
            !DesktopCapture.UsesPortal || File.Exists(Path.Combine(home,"monitor.mp4"))) return 2;
        return AppBuilder.Configure<WaylandLiveInk>().UsePlatformDetect().UseWayland()
            .StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()=>Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host=new SaveWindow();
                app.MainWindow=host;
                RuntimeHelpers.RunClassConstructor(typeof(RegionPicker).TypeHandle);
                var movie=Path.Combine(Environment.GetEnvironmentVariable("HOME")!,"monitor.mp4");
                Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
                    if (w is RecordingOptions options)
                        options.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
                },RoutingStrategies.Direct|RoutingStrategies.Bubble);
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(75));
                await host.LiveSecondaryRecording(app,movie,limit.Token);
                if (!File.Exists(movie) || host.PauseSharedScreen!=null) throw new IOException("Missing output or stale controller");
                app.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task LiveSecondaryRecording(IClassicDesktopStyleApplicationLifetime app,string movie,CancellationToken token)
    {
        if (Screens.All.Count!=2 || Screens.All.Any(s=>s.Scaling!=1) ||
            !Screens.All.Any(s=>s.Bounds==new PixelRect(1600,0,1280,720))) throw new IOException("Expected secondary output");
        // No tray or global shortcut registration. Exercise the real recording
        // pipeline, supplying the crop and invoking the pause entry point.
        canReactivate=true;
        int grants=0;
        var capture=Capture(record:true,select:size=>{
            if (++grants!=1 || size!=new PixelSize(1280,720))
                throw new IOException("Wrong grant "+size);
            return new PixelRect(320,180,420,165);
        },cancel:token);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_SECONDARY_MIC")=="1")
        {
            await SecondaryMic(app,capture,movie,token);
            await capture;
            if (grants!=1) throw new IOException($"Repeated grant {grants}");
            return;
        }
        int paused=0;
        while (!capture.IsCompleted)
        {
            if (paused<2 && File.Exists($"pause-{paused+1}"))
            {
                var pause=PauseSharedScreen ?? throw new IOException("Pause callback unavailable");
                paused++;
                pause();
            }
            await Task.Delay(35,token);
        }
        await capture;
        if (grants!=1 || paused!=2) throw new IOException($"Incomplete live capture {grants}/{paused} {Message.Text}");
    }

    private async Task SecondaryMic(IClassicDesktopStyleApplicationLifetime app,Task capture,string movie,CancellationToken token)
    {
        async Task Wait(string step,Func<bool> ready)
        {
            Console.WriteLine("Secondary microphone "+step);
            while (!ready())
            {
                if (capture.IsCompleted) throw new IOException($"Unexpected end at {step} {Message.Text}");
                await Task.Delay(35,token);
            }
        }
        await Wait("choose named input",()=>File.Exists("choose-mic"));
        var options=app.Windows.OfType<RecordingOptions>().Single(w=>w.IsVisible);
        T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        var inputs=Field<ComboBox>("microphoneDevice");
        Field<CheckBox>("microphone").IsChecked=true;
        await Wait("enumerate both inputs",()=>inputs.IsEffectivelyEnabled && inputs.ItemCount==3);
        inputs.SelectedIndex=inputs.Items.Cast<object>().Select((entry,i)=>(entry,i))
            .Single(x=>x.entry.ToString()=="FlyPin-Z1200").i;
        if (options.Source!=2 || inputs.SelectedIndex<=0 || Field<CheckBox>("quick").IsChecked!=false)
            throw new IOException("Not a named microphone in regular mode");
        File.WriteAllText("mic-ready","");
        await Wait("start",()=>!options.IsVisible && PauseSharedScreen!=null);
        if (options.Audio.Mic!="flypin_selected") throw new IOException("Wrong microphone");
        await Wait("pause request",()=>File.Exists("pause-1"));
        (PauseSharedScreen ?? throw new IOException("Missing pause command"))();
        Window? Controller()=>app.Windows.SingleOrDefault(w=>w.Title=="FlyPin · 录屏" && w.IsVisible);
        await Wait("controller",()=>Controller()!=null);
        var bar=Controller()!;
        var panel=(Control)bar.Content!;
        var controls=bar.GetVisualDescendants().OfType<Control>().ToArray();
        var status=controls.OfType<TextBlock>().Single(t=>t.Name=="recordingStatus");
        var resume=controls.OfType<Button>().Single(b=>b.Name=="pause");
        var stop=controls.OfType<Button>().Single(b=>b.Name=="stop");
        int mappings=0;
        double mappedOpacity=-1;
        bar.PropertyChanged+=(_,e)=>{
            if (e.Property==Window.IsVisibleProperty && bar.IsVisible)
            {
                mappings++;
                mappedOpacity=panel.Opacity;
                Console.WriteLine($"Controller remapped {mappings} opacity={mappedOpacity}");
            }
        };
        async Task Snapshot(string name,Func<bool> state)
        {
            await Wait(name,()=>Controller()==bar && PauseSharedScreen==null && state() &&
                panel.Opacity==1 && resume.IsEffectivelyEnabled && stop.IsEffectivelyEnabled);
            await Task.Delay(180,token);
            if (!state() || !bar.Topmost || bar.ClientSize!=new Size(446,192) ||
                resume.Content as string!="继续" || stop.Content as string!="停止并剪辑" ||
                !resume.IsEffectivelyVisible || !stop.IsEffectivelyVisible)
                throw new IOException($"Wrong controls at {name} {status.Text}");
            string Center(Button b)
            {
                var p=b.TranslatePoint(new Point(b.Bounds.Width/2,b.Bounds.Height/2),bar)!.Value;
                return $"{Math.Round(p.X)} {Math.Round(p.Y)}";
            }
            using var bitmap=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
            bitmap.Render(bar);
            bitmap.Save(name+".png",new PngBitmapEncoderOptions());
            Console.WriteLine($"{name} {status.Text}");
            File.WriteAllText(name+".txt",$"{Center(resume)} {Center(stop)} {mappings} {mappedOpacity}");
        }
        await Snapshot("ink-paused",()=>status.Text?.StartsWith("已暂停")==true);
        await Snapshot("ink-offline",()=>status.Text=="所选音源不可用 · 重连后点继续，也可停止并剪辑");
        await Wait("editor",()=>app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible));
        await Task.Delay(420,token);
        var editor=app.Windows.OfType<VideoExportDialog>().Single(w=>w.IsVisible);
        if (bar.IsVisible || editor.Title!="剪辑录屏") throw new IOException("Missing clip editor");
        File.WriteAllText("editor-ready","");
        await Wait("export",()=>File.Exists("export-now"));
        await editor.Export(movie);
    }
}
