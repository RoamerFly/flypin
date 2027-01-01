using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// Host the production portal reader and crop socket. The Python side starts
// the same unmodified recording worker as the X11 selected-output measurement.
internal sealed class WaylandOutputClock : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (args.Length!=0 || !OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("pinned-") ||
            home!=Env("XDG_RUNTIME_DIR") || home!=Directory.GetCurrentDirectory() ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=home ||
            Env("PULSE_SERVER")!="unix:"+home+"/pulse/native" || Env("DISPLAY")!=null ||
            Env("WAYLAND_DISPLAY")!="flypin-clock" || !DesktopCapture.UsesPortal ||
            !RecordingHost.PortalAudio || RecordingHost.Fixture || !PortalMonitor.Available) return 2;
        return AppBuilder.Configure<WaylandOutputClock>().UsePlatformDetect().UseWayland()
            .StartWithClassicDesktopLifetime([]);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) throw new IOException();
        desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                await Run();
                desktop.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); desktop.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private static bool Opaque(SkiaSharp.SKBitmap bitmap)
    {
        var pixels=bitmap.GetPixelSpan();
        for (int i=3;i<pixels.Length;i+=4)
            if (pixels[i]!=255) return false;
        return true;
    }

    private static async Task Run()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(113));
        var cancel=timeout.Token;
        await using var cast=await WindowCast.Open(cancel,allowMonitor:true) ?? throw new IOException("Missing grant");
        using var initial=await cast.Read(true,cancel);
        var large=Environment.GetEnvironmentVariable("CLOCK_4K")=="1";
        if (!cast.CanPollMonitor || initial==null || initial.Width!=(large?3840:320) || initial.Height!=(large?2160:200) || !cast.HideRecordingControls)
            throw new IOException("Unexpected monitor geometry or polling unavailable");
        var fault=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var crop=Environment.GetEnvironmentVariable("CLOCK_SMALL_PIP")=="1"
            ? new PixelRect(120,80,60,44) : new PixelRect(0,36,320,128);
        await using var feed=new WindowRecording(cast,initial,crop,
            error=>fault.TrySetResult(error),()=>fault.TrySetResult("size changed"));
        await feed.PrepareClip(false);
        File.WriteAllText("socket.tmp",feed.Address);
        File.Move("socket.tmp","socket.ready");
        bool prepared=false;
        bool expectRevoke=Environment.GetEnvironmentVariable("CLOCK_CAMERA")=="1" &&
            Environment.GetEnvironmentVariable("CLOCK_CAMERA_REVOKE")=="1";
        while (!File.Exists("end") && !fault.Task.IsCompleted)
        {
            if (!prepared && File.Exists("prepare"))
            {
                await feed.PrepareClip(false);
                prepared=true;
                File.WriteAllText("prepared","");
            }
            if (expectRevoke && prepared && cast.Revoked.IsCancellationRequested && !File.Exists("revoked"))
                File.WriteAllText("revoked","");
            await Task.Delay(50,cancel);
        }
        using var preview=feed.Preview();
        if (preview.Width!=crop.Width || preview.Height!=crop.Height ||
            !Opaque(preview)) throw new IOException("Invalid recorded crop alpha");
        if (fault.Task.IsCompleted) throw new IOException(await fault.Task);
        if (cast.Revoked.IsCancellationRequested!=expectRevoke || expectRevoke && !File.Exists("revoked"))
            throw new IOException("Unexpected revocation state");
    }
}
