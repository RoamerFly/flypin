using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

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
                await host.LiveSecondaryRecording(limit.Token);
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
    internal async Task LiveSecondaryRecording(CancellationToken token)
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
}
