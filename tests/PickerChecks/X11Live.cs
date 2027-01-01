using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed class X11Live : Application
{
    // Hold only the second request until the source has been replaced,
    // forcing a stale click without racing the 80 ms polling interval.
    private sealed class Gate(TextReader input) : TextReader
    {
        public override string? ReadLine()
        {
            var line=input.ReadLine();
            if(line=="focus")
            {
                File.WriteAllText("focus.received","1");
                if(File.Exists("focus.hold"))
                {
                    long end=Environment.TickCount64+4500;
                    while(File.Exists("focus.hold") && Environment.TickCount64<end) Thread.Sleep(12);
                    if(File.Exists("focus.hold")) throw new IOException("GTK replacement timeout");
                }
            }
            return line;
        }
    }
    public static int Main(string[] args)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || Env("XAUTHORITY")?.Contains("xvfb-run.")!=true ||
            Environment.CurrentDirectory!=Path.Combine(home,"FlyPin")) return 2;
        if (args is ["--snap-boxes"]) return DesktopCapture.RunSnapWorker();
        if (args is ["--snap-controls"]) return DesktopCapture.RunControlWorker();
        if (args is ["--live-window-worker"])
        {
            File.WriteAllText("reader.pid",Environment.ProcessId.ToString());
            if (Env("FLYPIN_LIVE_FOCUS")=="1") Console.SetIn(new Gate(Console.In));
            return DesktopCapture.RunWindowWorker();
        }
        if (args.Length!=0) return 2;
        return AppBuilder.Configure<X11Live>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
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
                host.ConfigureWorkbench();
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(65));
                await host.VerifyX11Live(stop.Token);
                app.Shutdown();
            }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task VerifyX11Live(CancellationToken token)
    {
        var screen=new PixelRect(1024,0,1024,768);
        var crop=new PixelRect(216,240,190,80);
        static MenuItem Item(ContextMenu menu,string label)=>menu.Items.OfType<MenuItem>().Single(i=>i.Header as string==label);
        string[] routes=Environment.GetEnvironmentVariable("FLYPIN_LIVE_FOCUS")=="1"
            ? ["focus"] : ["key","menu","minimize","replace"];
        foreach(var route in routes)
        {
            string phase="start";
            void Require(bool ok,string why)
            {
                if (!ok) throw new IOException($"{route}/{phase} {why} pins={pins.Count} capturing={capturing} status={Message.Text}");
            }
            async Task Wait(Func<bool> ready,string why)
            {
                long end=Environment.TickCount64+6500;
                while (!ready())
                {
                    Require(Environment.TickCount64<end,why);
                    await Task.Delay(35,token);
                }
            }
            async Task<(int Pid,long Id)> Step(string command)
            {
                phase=command;
                File.WriteAllText("request.tmp",command);
                File.Move("request.tmp","request");
                await Wait(()=>File.Exists("reply"),"GTK response");
                var reply=File.ReadAllText("reply").Split(' ');
                File.Delete("reply");
                return (int.Parse(reply[0]),long.Parse(reply[1]));
            }
            var gtk=await Step("ready");
            var scene=await SnapTargets.Read(screen,screen.Size,token,true);
            var target=scene.LiveTarget(crop.Position,crop) ?? throw new IOException("missing GTK client");
            Require(target.Window.Handle==gtk.Id && target.Window.Process==gtk.Pid,"wrong GTK client");
            var anchor=new ReviewAnchor(screen,screen.Size,crop,"x11") { ActiveWindow=target };
            using var initial=await DesktopCapture.Grab(new PixelRect(1240,240,190,80),true,token)
                ?? throw new IOException("X11 screen capture");
            SetSource(initial.Copy(),anchor:anchor);
            if(!IsVisible) Show();
            Activate();
            await pendingPreview.WaitAsync(token);
            var button=workbenchCommands["长截图 / 录屏…"];
            await Wait(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"workbench");
            button.BringIntoView();
            var menu=BuildMediaMenu();
            var live=Item(menu,"实时窗口贴图");
            menu.Open(button);
            try
            {
                await Wait(()=>live.IsEffectivelyVisible && live.IsEffectivelyEnabled && live.Bounds.Width>0,"live action");
                live.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally { if(menu.IsOpen) menu.Close(); }
            await Wait(()=>pins.Count==1 && pins.Single().IsLive,"missing live frame");
            var pin=pins.Single();
            using var reader=Process.GetProcessById(int.Parse(File.ReadAllText("reader.pid")));
            var popup=((Border)pin.Content!).ContextMenu!;
            var freeze=Item(popup,"转为图片贴图");
            Require(pin.IsVisible && freeze.IsVisible && !reader.HasExited && CurrentReviewAnchor()==anchor &&
                Message.Text=="正在共享所选窗口 · 按 F 定格，关闭贴图停止共享。","missing live state");
            SKColor[] Check(bool moved)
            {
                using var image=SKBitmap.Decode(pin.LivePng());
                Require(image.Width==190 && image.Height==80,$"crop {image.Width}x{image.Height}");
                var pixels=image.Pixels;
                for(int i=0;i<pixels.Length;i++)
                {
                    var expected=i%190 is >=48 and <72 ? SKColors.Lime :
                        moved ? new SKColor(19,111,213) : new SKColor(255,119,51);
                    if(pixels[i]!=expected) Require(false,$"pixel {i%190},{i/190}={pixels[i]} expected={expected}");
                }
                return pixels;
            }
            Check(false);
            Require(await Step("move")==gtk,"identity changed");
            await Wait(()=>pin.LiveReplacements>0,"no frame after move");
            var saved=Check(true);
            bool manual=route is "key" or "menu";
            if (route=="focus")
            {
                var more=Item(popup,"更多操作");
                var focus=more.Items.OfType<MenuItem>().Single(x=>x.Header as string=="切回源窗口");
                async Task ClickSource()
                {
                    popup.Open((Border)pin.Content!);
                    try
                    {
                        await Wait(()=>more.IsEffectivelyVisible && more.Bounds.Width>0,"more menu");
                        more.IsSubMenuOpen=true;
                        await Wait(()=>focus.IsEffectivelyVisible && focus.IsEffectivelyEnabled && focus.Bounds.Width>0,"focus action");
                        focus.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    finally { if(popup.IsOpen) popup.Close(); }
                    await Wait(()=>File.Exists("focus.received"),"missing focus request");
                    File.Delete("focus.received");
                }
                await Step("cover");
                await ClickSource();
                Require(await Step("active")==gtk,"source changed");
                Require(pin.IsLive && !reader.HasExited && focus.IsVisible &&
                    Message.Text=="正在共享所选窗口 · 按 F 定格，关闭贴图停止共享。","focus stopped capture or was refused");
                Console.WriteLine($"::notice title=X11 F04-34::returned to exact GTK {gtk} behind same-name sibling, received F7, still live");
                File.WriteAllText("focus.hold","1");
                await ClickSource();
                var next=await Step("stale");
                Require(next.Pid==gtk.Pid && next.Id!=gtk.Id,"replacement mismatch");
                File.Delete("focus.hold");
                await Wait(()=>!pin.IsLive && reader.HasExited,"stale activation still live");
                Require(!focus.IsVisible && saved.SequenceEqual(Check(true)),"stale action or changed frame");
                await Step("guard");
                Console.WriteLine($"::notice title=X11 F04-34::stale focus refused, sibling retained F8, replacement={next}, action removed");
            }
            else if (manual)
            {
                await Step("cover");
                int count=pin.LiveReplacements;
                await Step("repaint");
                using var visible=await DesktopCapture.Grab(new PixelRect(1430,370,12,12),true,token)
                    ?? throw new IOException("missing cover");
                Require(visible.GetPixel(6,6)==SKColors.Magenta,"source is not covered "+visible.GetPixel(6,6));
                await Wait(()=>pin.LiveReplacements>count,"missing repaint behind cover");
                saved=Check(false);
                if(route=="key") await Step("key "+pin.TryGetPlatformHandle()!.Handle);
                else
                {
                    popup.Open((Border)pin.Content!);
                    try
                    {
                        await Wait(()=>freeze.IsEffectivelyVisible && freeze.IsEffectivelyEnabled && freeze.Bounds.Width>0,"freeze action");
                        freeze.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    finally { if(popup.IsOpen) popup.Close(); }
                }
            }
            else
            {
                var next=await Step(route);
                Require(next.Pid==gtk.Pid && (next.Id!=gtk.Id)==(route=="replace"),"GTK lifecycle mismatch");
            }
            await Wait(()=>!pin.IsLive && reader.HasExited,"reader still active");
            if(manual) await Step("after");
            await Task.Delay(220,token);
            Require(pin.IsVisible && !freeze.IsVisible && pin.Title?.Contains(" · 实时")==false &&
                saved.SequenceEqual(Check(!manual)),"last frame changed");
            Require(manual ? Message.Text=="已停止窗口共享，保留最后一帧。" :
                Message.Text?.StartsWith("已保留最后一帧。")==true && Message.Text.Contains("重新选择"),"end message");
            Console.WriteLine($"::notice title=X11 F04-34::{route} GTK {gtk}, reader={reader.Id} exited, 15200 pixels retained, {Message.Text}");
            pin.ExitSession(false);
            await Wait(()=>pins.Count==0,"pin cleanup");
        }
        Console.WriteLine("X11 LIVE PASS");
    }
}
