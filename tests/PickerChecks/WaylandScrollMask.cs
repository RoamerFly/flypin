using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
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
        if (!OperatingSystem.IsLinux() || args is not ["mask" or "unknown" or "detach" or "settings" or "top" or "bottom" or "left" or "right" or "secondary" or "secondary-confirm" or "secondary-direct" or "secondary-compact" or "secondary-unplug" or "wrong-origin" or "wrong-size"] || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            home!=Env("XDG_RUNTIME_DIR") || Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Env("WAYLAND_DISPLAY")!="flypin-test" || Env("DISPLAY")!=null || args[0]!="settings" && !File.Exists("crop") ||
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

internal sealed partial class RegionPicker
{
    internal PixelRect CheckSharedMonitorPreview()
    {
        if (selectionSize!=new PixelSize(1280,720) || snapPixels is not { Width:1280,Height:720 } ||
            mediaPrompt!="请核对本次授权的实际画面和选区   ·   1280 × 720 px" ||
            regionAction!=null || recalled is not PixelRect box)
            throw new IOException($"No editable monitor confirmation: {mediaPrompt} {selectionSize} {recalled}");
        if (!File.Exists("authorized.png"))
        {
            using var png=snapPixels.Encode(SKEncodedImageFormat.Png,100);
            File.WriteAllBytes("authorized.png",png.ToArray());
        }
        return box;
    }
}

public partial class SaveWindow
{
    private async Task CheckShadeSettings(CancellationToken token)
    {
        var initial=LongCaptureSettings.Read(Portable.Data);
        Show();
        while (!IsActive || ClientSize.Width<=0) await Task.Delay(35,token);
        await Task.Delay(300,token);
        foreach (var phase in new[]{"cancel","enable","disable"})
        {
            bool old=phase=="disable",apply=phase!="cancel";
            var view=new ClassicPreferences();
            new PreferenceEditor(this,view).Open("截图");
            var accepted=ShowSettingsDialog(view,this);
            while (!view.IsActive || view.ApplyButton.Bounds.Width<=0)
                await Task.Delay(40,token);
            var content=(Control)view.Content!;
            var toggle=view.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(t=>
                AutomationProperties.GetName(t)=="共享显示器并显示长图遮罩（本次运行）");
            if (view.Heading.Text!="截图" || view.RenderScaling!=1 || toggle.IsChecked!=old ||
                !toggle.IsEffectivelyEnabled || !toggle.IsEffectivelyVisible || allowScrollMask!=old)
                throw new IOException("Unexpected shade preference "+phase);
            toggle.BringIntoView();
            await Task.Delay(660,token);
            var finish=apply ? view.ApplyButton : view.DismissButton;
            int changed=0,closedBy=0;
            toggle.AddHandler(Button.ClickEvent,(_,_)=>changed++,RoutingStrategies.Bubble,true);
            finish.AddHandler(Button.ClickEvent,(_,_)=>closedBy++,RoutingStrategies.Bubble,true);
            string Center(Button button)
            {
                var p=button.TranslatePoint(new(button.Bounds.Width/2,button.Bounds.Height/2),content)!.Value;
                return $"{Math.Round(p.X)} {Math.Round(p.Y)}";
            }
            using var pixels=new RenderTargetBitmap(PixelSize.FromSize(content.Bounds.Size,1),new Vector(96,96));
            pixels.Render(content);
            pixels.Save(phase+".png",new PngBitmapEncoderOptions());
            File.WriteAllText(phase+"-ready",$"{Center(toggle)} {Center(finish)}");
            while (changed==0) await Task.Delay(35,token);
            if (toggle.IsChecked==old || allowScrollMask!=old || accepted.IsCompleted)
                throw new IOException("Unsaved toggle applied "+phase);
            File.WriteAllText(phase+"-draft","ready");
            if (await accepted.WaitAsync(token)!=apply || changed!=1 || closedBy!=1 || allowScrollMask!=(phase=="enable") ||
                allowSharedWheel || allowStillPointer || WindowSharing.IsChecked==true || LongCaptureSettings.Read(Portable.Data)!=initial)
                throw new IOException("Unexpected settings change "+phase);
            await Task.Delay(180,token);
        }
    }

    internal async Task VerifyScrollShade(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        if (allowScrollMask || !PinInput.IsGnomeWayland(this) || WindowSharing.IsChecked==true ||
            allowSharedWheel || source!=null || IsVisible) throw new IOException("Unexpected default sharing");
        if (app.Args![0]=="settings") { await CheckShadeSettings(token); return; }
        // Fixture supplies only the session opt-in and crop. Input to the
        // page and the toolbar is delivered by the private Mutter seat.
        allowScrollMask=true;
        var p=File.ReadAllText("crop").Split(' ').Select(int.Parse).ToArray();
        bool confirm=app.Args[0]=="secondary-confirm";
        bool unplug=app.Args[0]=="secondary-unplug";
        bool direct=app.Args[0]=="secondary-direct";
        bool compact=app.Args[0]=="secondary-compact";
        bool grow=compact && Environment.GetEnvironmentVariable("FLYPIN_SCROLL_GROW")=="1";
        int frameHeight=grow ? 450 : compact ? 520 : 200;
        bool secondary=confirm || direct || unplug || compact || app.Args[0]=="secondary";
        if (secondary && (Screens.All.Count!=2 || Screens.All.Any(s=>s.Scaling!=1) ||
            !Screens.All.Any(s=>s.Bounds==new PixelRect(0,0,1600,1000)) ||
            !Screens.All.Any(s=>s.Bounds==new PixelRect(1600,0,1280,720))))
            throw new IOException("Unexpected outputs "+string.Join(",",Screens.All.Select(s=>s.Bounds)));
        int selections=0, clicks=0, wheels=0;
        async Task FromOrdinarySelection()
        {
            // Inject only the prior primary screenshot and the selected media
            // action. The new source, editable confirmation and result are live.
            using var previous=SKBitmap.Decode("primary.png");
            var primary=new PixelRect(0,0,1600,1000);
            if (previous.Width!=primary.Width || previous.Height!=primary.Height)
                throw new IOException("Unexpected original frame");
            var displays=Screens.All.Select(s=>s.Bounds).ToArray();
            await CaptureMediaSelection(RegionAction.Scroll,previous,primary,new PixelRect(1199,306,400,277),
                primary,displays,new RegionSpace(primary,primary.Size,displays,"portal"),token);
        }
        var capture=confirm ? FromOrdinarySelection() : direct ? Capture(horizontal:false,cancel:token) : Capture(horizontal:false,select:size=>
        {
            if (++selections!=1 || size!=(secondary ? new PixelSize(1280,720) : new PixelSize(1600,1000)))
                throw new IOException("Unexpected monitor "+size);
            return new PixelRect(p[0],p[1],compact?820:320,frameHeight);
        },cancel:token);
        Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图");
        if (app.Args![0] is "wrong-origin" or "wrong-size")
        {
            try { await capture; }
            catch (IOException e) when (e.Message.Contains("无法核实所共享显示器") && selections==0 &&
                Bar()==null && source==null && scrollController==null) { return; }
            throw new IOException("Inexact monitor geometry accepted");
        }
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
        if (direct)
        {
            await Wait(()=>app.Windows.Any(w=>w.IsVisible && w.IsActive && w.Title=="选择截图区域" &&
                w.Content is RegionPicker { Bounds.Width:1280,Bounds.Height:720 }));
            File.WriteAllText("drag-ready","1280 720");
            selections++;
        }
        if (confirm)
        {
            Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.IsActive &&
                w.Title=="选择截图区域" && w.Content is RegionPicker { Bounds.Width:>300 });
            await Wait(()=>Picker()!=null);
            var host=Picker()!;
            var picker=(RegionPicker)host.Content!;
            var initial=picker.CheckSharedMonitorPreview();
            if (initial!=new PixelRect(959,220,320,200) || Bar()!=null || source!=null)
                throw new IOException("Unexpected initial confirmation "+initial);
            File.WriteAllText("mapped",initial.ToString());
            await Wait(()=>Picker()==host && picker.CheckSharedMonitorPreview()==new PixelRect(960,220,320,200));
            if (Bar()!=null || source!=null || !host.IsActive)
                throw new IOException("Premature scroll before accepting the new region");
            File.WriteAllText("adjusted",picker.CheckSharedMonitorPreview().ToString());
            await Wait(()=>!host.IsVisible);
            selections++;
        }
        if (compact && !grow)
            await Wait(()=>Bar()?.GetVisualDescendants().OfType<TextBlock>()
                .Any(t=>t.Name=="dimensions" && t.Text=="820 × 520")==true);
        else
            await Wait(()=>Bar()?.GetVisualDescendants().OfType<Border>()
                .Any(c=>c.Name=="longPreviewDock" && c.IsEffectivelyVisible && c.Bounds.Width>0)==true);
        var bar=Bar()!;
        var dimensions=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="dimensions");
        bar.AddHandler(PointerWheelChangedEvent,(_,_)=>wheels++,RoutingStrategies.Tunnel,true);
        var done=bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name=="done");
        done.Click+=(_,_)=>clicks++;
        void Publish(string stage)
        {
            if (grow && stage=="ready")
            {
                var dock=bar.GetVisualDescendants().OfType<Border>().Single(c=>c.Name=="longPreviewDock");
                if (!dock.IsEffectivelyVisible || dimensions.Text!="820 × 450" || bar.ClientSize.Height!=164 ||
                    dock.Bounds.Size!=new Size(200,112))
                    throw new IOException($"Incorrect initial dock: {dock.Bounds} {bar.ClientSize} {dimensions.Text}");
            }
            else if (compact && (bar.ClientSize.Height!=44 ||
                bar.GetVisualDescendants().OfType<Border>().Single(c=>c.Name=="longPreviewDock").IsEffectivelyVisible))
                throw new IOException($"Dock must be collapsed at {stage}: {bar.ClientSize}");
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
        async Task ManualPreview(int expectedHeight,string stage)
        {
            var toggle=bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name=="toggleLongPreview");
            if (!toggle.IsEffectivelyVisible || !toggle.IsEffectivelyEnabled || toggle.Classes.Contains("preview-open"))
                throw new IOException("Expected a usable closed preview toggle");
            var point=toggle.TranslatePoint(new Point(toggle.Bounds.Width/2,toggle.Bounds.Height/2),bar)!.Value;
            File.WriteAllText("toggle",$"{Math.Round(point.X)} {Math.Round(point.Y)}");
            Publish(stage);
            Window? FullPreview()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 长截图预览");
            await Wait(()=>FullPreview() is {IsActive:true});
            var dialog=FullPreview()!;
            var preview=dialog.GetVisualDescendants().OfType<Image>().Where(i=>i.IsEffectivelyVisible &&
                i.Bounds.Width>0 && i.Bounds.Height>0).Select(i=>i.Source).OfType<Bitmap>()
                .FirstOrDefault(b=>b.PixelSize==new PixelSize(820,expectedHeight))
                ?? throw new IOException("Expected the full image in the manual preview");
            if (grow) preview.Save("preview-source.png",new PngBitmapEncoderOptions());
            File.WriteAllText("previewing",$"820 {expectedHeight}");
            await Wait(()=>FullPreview()==null && Bar()==bar && toggle.IsEffectivelyEnabled);
            if (dimensions.Text!=$"820 × {expectedHeight}" || source!=null) throw new IOException("Lost stitch on preview return");
            Publish("resumed");
        }
        if (compact && !grow) await ManualPreview(520,"ready");
        else Publish("ready");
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
            await Wait(()=>dimensions.Text==(compact?$"820 × {frameHeight+48}":"320 × 248"));
            if (grow) await ManualPreview(498,"appended");
            else if (!unplug) Publish("appended");
            else
            {
                bool removed=false;
                void Changed(object? sender,EventArgs args)=>removed|=Screens.All.Count==1;
                Screens.Changed+=Changed;
                try
                {
                    Publish("appended");
                    await Wait(()=>removed && Screens.All.Count==1 && bar.Title=="FlyPin · 长截图已停止");
                    var notice=bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="progress");
                    if (Screens.All[0].Bounds!=new PixelRect(0,0,1600,1000) || dimensions.Text!="320 × 248" ||
                        !notice.IsEffectivelyVisible || notice.Text is not ("共享已结束 · 已保留 248 px，可保存或完成" or
                            "取帧已停止 · 已保留 248 px，可保存或完成") || capture.IsCompleted || source!=null)
                        throw new IOException($"Lost appended image on removal: {dimensions.Text} {notice.Text}");
                    File.WriteAllText("retained",notice.Text);
                    Publish("stopped");
                }
                finally { Screens.Changed-=Changed; }
            }
        }
        await capture.WaitAsync(token);
        if (clicks!=1 || wheels!=0 || selections!=1 || scrollController!=null || bar.IsVisible ||
            app.Windows.Contains(bar) || !IsVisible || source==null || source.Width!=(compact?820:320) ||
            source.Height!=frameHeight+(detach ? 0 : 48))
            throw new IOException("Failed to release monitor and toolbar");
        using var result=source.Encode(SKEncodedImageFormat.Png,100);
        File.WriteAllBytes("result.png",result.ToArray());
        Hide();
        await Task.Delay(700,token);
    }
}
