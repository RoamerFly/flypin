using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed class WaylandScrollMask : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsLinux() || args is not ["mask" or "unknown" or "detach"] || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            home!=Env("XDG_RUNTIME_DIR") || Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Env("WAYLAND_DISPLAY")!="flypin-test" || Env("DISPLAY")!=null || !File.Exists("crop") ||
            File.Exists("ready") || Directory.Exists("env") || !DesktopCapture.UsesPortal) return 2;
        return AppBuilder.Configure<WaylandScrollMask>().UsePlatformDetect().UseWayland()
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
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(44));
                await host.VerifyScrollShade(app,limit.Token);
                app.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task VerifyScrollShade(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        if (allowScrollMask || !PinInput.IsGnomeWayland(this) || WindowSharing.IsChecked==true ||
            allowSharedWheel || source!=null || IsVisible) throw new IOException("Unexpected default sharing");
        // Fixture supplies only the session opt-in and crop. Input to the
        // page and the toolbar is delivered by the private Mutter seat.
        allowScrollMask=true;
        var p=File.ReadAllText("crop").Split(' ').Select(int.Parse).ToArray();
        int selections=0, clicks=0, wheels=0;
        var capture=Capture(horizontal:false,select:size=>
        {
            if (++selections!=1 || size!=new PixelSize(1600,1000)) throw new IOException("Unexpected monitor "+size);
            return new PixelRect(p[0],p[1],320,200);
        },cancel:token);
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图");
        if (app.Args![0]=="unknown")
        {
            try { await capture; }
            catch (IOException e) when (e.Message.Contains("缺少显示器位置或尺寸") && selections==0 &&
                Bar()==null && source==null && scrollController==null) { return; }
            throw new IOException("Missing geometry accepted");
        }
        async Task Wait(Func<bool> ready)
        {
            while (!ready())
            {
                if (capture.IsCompleted) { await capture; throw new IOException("Toolbar ended early"); }
                await Task.Delay(45,token);
            }
            await Task.Delay(440,token);
        }
        await Wait(()=>Bar()?.GetVisualDescendants().OfType<Border>()
            .Any(c=>c.Name=="longPreviewDock" && c.IsEffectivelyVisible && c.Bounds.Width>0)==true);
        var bar=Bar()!;
        var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="dimensions");
        bar.AddHandler(PointerWheelChangedEvent,(_,_)=>wheels++,RoutingStrategies.Tunnel,true);
        var done=bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name=="done");
        done.Click+=(_,_)=>clicks++;
        void Publish(string stage)
        {
            if ((stage=="stopped" ? bar.Title!="FlyPin · 长截图已停止" : Bar()!=bar) ||
                !app.Windows.Where(w=>w.IsVisible).SequenceEqual([bar]) || !done.IsEffectivelyEnabled ||
                clicks+wheels!=0 || bar.ClientSize.Width!=694 || bar.GetVisualDescendants().OfType<CheckBox>()
                .Single(c=>c.Name=="auto").IsEffectivelyEnabled) throw new IOException("Invalid mask toolbar "+bar.Title);
            using var surface=new RenderTargetBitmap(PixelSize.FromSize(bar.ClientSize,1),new Vector(96,96));
            surface.Render(bar);
            surface.Save(stage+".png",new PngBitmapEncoderOptions());
            var at=done.TranslatePoint(new Point(18,17),bar)!.Value;
            File.WriteAllText(stage,$"{at.X} {at.Y}");
        }
        Publish("ready");
        bool detach=app.Args[0]=="detach";
        if (detach)
        {
            await Wait(()=>bar.Title=="FlyPin · 长截图已停止");
            if (dimensions.Text!="320 × 200" || capture.IsCompleted)
                throw new IOException("Lost the retained image on detachment");
            Publish("stopped");
        }
        else
        {
            await Wait(()=>dimensions.Text=="320 × 248");
            Publish("appended");
        }
        await capture.WaitAsync(token);
        if (clicks!=1 || wheels!=0 || selections!=1 || scrollController!=null || bar.IsVisible ||
            app.Windows.Contains(bar) || !IsVisible || source is not {Width:320} || source.Height!=(detach ? 200 : 248))
            throw new IOException("Failed to release monitor and toolbar");
        using var result=source.Encode(SKEncodedImageFormat.Png,100);
        File.WriteAllBytes("result.png",result.ToArray());
        Hide();
        await Task.Delay(700,token);
    }
}
