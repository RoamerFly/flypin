#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckBaselineRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        string data = Portable.Data;
        if (data!=Path.Combine(Root,"env","data") || canReactivate || tray!=null || IsVisible ||
            source!=null || testCaptureSource!=null || Directory.EnumerateFileSystemEntries(data).Any())
            throw new IOException("A fresh, detached workbench is required");
        string[] all=["slot","relocate","blocked","window"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_BASELINE_ROUTE")?.Split(',') ?? all;
        if (OperatingSystem.IsWindows() && routes is ["window-fixture"] && Path.GetFileName(Root)=="retake-fixture")
        {
            await BaselineWindowFixture();
            return;
        }
        bool relink=OperatingSystem.IsWindows() && routes is ["window-relink"];
        bool reader=routes is ["slot-reader"];
        bool guard=routes is ["window-guard"] && DesktopCapture.UsesPortal &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        bool unplug=routes is ["portal-unplug"] && DesktopCapture.UsesPortal &&
            Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="retake" &&
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")=="flypin-check" &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
            Root==Environment.GetEnvironmentVariable("FLYPIN_ORDER_ROOT");
        if (reader ? Path.GetFileName(Root)!="slot-reread" : !relink && !guard && !unplug && routes.Except(all).Any())
            throw new IOException("Invalid baseline route");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=deadline.Token;
        const int w=180,h=92;
        var size=new PixelSize(w,h);
        var location=new PixelRect(312,202,w,h);
        var frame=new PixelSize(1000,660);
        static SKBitmap Solid(PixelSize shape,SKColor color)
        {
            var pixels=new SKBitmap(shape.Width,shape.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(color);
            return pixels;
        }
        async Task Wait(Func<bool> condition,string detail)
        {
            for (int i=0;i<230 && !condition();i++) await Task.Delay(16,token);
            if (!condition()) throw new IOException(detail+" / "+Message.Text+" / "+
                string.Join(",",app.Windows.Where(x=>x.IsVisible).Select(x=>x.Title)));
        }
        async Task Click(string name)
        {
            // After Replace the sidebar's ScrollViewer may not have built
            // its visual tree yet. On cold start the 1.0.1 welcome button
            // contains an icon and caption, and the sidebar is hidden.
            bool welcome=source==null;
            Panel entries=welcome ? workbenchHero : workbenchActions.Content as StackPanel ??
                throw new IOException("Missing workbench action column");
            string? Caption(Button b)=>welcome ? AutomationProperties.GetName(b) : b.Content as string;
            var buttons=entries.Children.OfType<Button>().ToArray();
            var matches=buttons.Where(b=>Caption(b)==name).ToArray();
            string section=welcome ? "welcome" : "sidebar";
            if (matches.Length!=1)
                throw new IOException($"Expected one {section} action '{name}', found {matches.Length}: "+
                    string.Join(", ",buttons.Select(Caption)));
            var button=matches[0];
            UpdateLayout();
            await Wait(()=>button.IsEffectivelyVisible && button.Bounds.Width>0 && button.Bounds.Height>0 &&
                workbenchRoot.GetVisualDescendants().Contains(button),$"Attach {section} action '{name}'");
            if (!button.IsEffectivelyEnabled) throw new IOException($"Inactive {section} action '{name}'");
            button.BringIntoView();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Store()
        {
            await pendingPreview.WaitAsync(token);
            await Click("保存为基准");
            await Wait(()=>!savingBaseline && baselineStored && File.Exists(LegacyReview.BaselinePath),"save baseline slot");
        }
        Window? Picker()=>app.Windows.FirstOrDefault(x=>x.IsVisible && x.Title=="选择截图区域" &&
            x.Content is RegionPicker {Bounds.Width:>300});
        Show();
        try
        {
            await Wait(()=>IsVisible && Bounds.Width>300,"workbench visible");
            if (unplug)
            {
                var secondary=new PixelRect(1600,0,1280,720);
                var desktop=new PixelSize(2880,1000);
                var crop=new PixelRect(2520,230,w,h);
                Check(HasWaylandWindow && Screens.All.Count==2 && Screens.All.Any(s=>s.Bounds==secondary) &&
                    Screens.All.All(s=>s.Scaling==1),"F05-18 GNOME secondary output");
                // The initial image and the retake both go through the real portal.
                Hide();
                await Task.Delay(420,token);
                using var full=await CaptureFrame(new PixelRect(desktop),false,token)
                    ?? throw new IOException("No two-output Screenshot grant");
                Check(full.Width==desktop.Width && full.Height==desktop.Height,"F05-18 GNOME full grant");
                if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_SPAN_UNPLUG")=="1")
                {
                    using var nested=CreateSelectionLayers();
                    bool published=false;
                    var pick=RegionPicker.Select(full,new PixelRect(0,0,1600,1000),revoked:token,
                        layers:nested,action:_=>published=true,portalDesktop:new(PortalPinOrigin.Layout(Screens),desktop));
                    Window? Selector()=>app.Windows.FirstOrDefault(x=>x.IsVisible && x.Title=="选择截图区域");
                    await Wait(()=>Selector() is {IsActive:true,Content:not null,ClientSize.Width:2880},"span mapped");
                    await Task.Delay(250,token);
                    pushLayer!();
                    File.WriteAllText(Path.Combine(Root,"baseline"),Environment.ProcessId.ToString());
                    try { await pick.WaitAsync(token); throw new IOException("Missing layout warning"); }
                    catch(IOException e) when(e.Message=="屏幕布局已变化，请重新截图。") {}
                    await Wait(()=>File.Exists(Path.Combine(Root,"removed")) && Screens.All.Count==1,"unplug");
                    Check(!published && pushLayer==null && !app.Windows.Any(x=>x.IsVisible) && source==null,
                        "F01-03 GNOME unplug child and parent closed without action");
                    await Task.Delay(420,token);
                    using var fresh=await CaptureFrame(Screens.All[0].Bounds,false,token);
                    Check(fresh is {Width:1600,Height:1000} && ScreenshotPortal.Granted(fresh),"new primary grant");
                    Show();
                    Activate();
                    File.WriteAllText(Path.Combine(Root,"restored"),Environment.ProcessId.ToString());
                    await Wait(()=>File.Exists(Path.Combine(Root,"done")),"Shell focus after new grant");
                    return;
                }
                using var pixels=new SKBitmap(w,h);
                for(int y=0;y<h;y++) for(int x=0;x<w;x++) pixels.SetPixel(x,y,full.GetPixel(crop.X+x,crop.Y+y));
                var before=new ReviewAnchor(new(desktop),desktop,crop,"portal");
                Show();
                Activate();
                LoadSelection(pixels,null,[],null,before);
                workbenchNote!.Text="副屏基准";
                await Store();
                await baselineWrites.WaitAsync(token);
                var path=LegacyReview.BaselinePath;
                var bytes=File.ReadAllBytes(path);
                var modified=File.GetLastWriteTimeUtc(path);
                var priorImage=source;
                workbenchNote.Focus();
                await Wait(()=>IsActive && workbenchNote.IsKeyboardFocusWithin,"note before unplug");
                bool removed=false;
                void Changed(object? sender,EventArgs args)=>removed|=Screens.All.Count==1;
                Screens.Changed+=Changed;
                try
                {
                    File.WriteAllText(Path.Combine(Root,"baseline"),Environment.ProcessId.ToString());
                    await Wait(()=>removed && Screens.All.Count==1 && Screens.All[0].Bounds==new PixelRect(0,0,1600,1000) &&
                        File.Exists(Path.Combine(Root,"removed")),"single output after physical list change");
                }
                finally { Screens.Changed-=Changed; }
                Check(IsActive && workbenchNote.IsKeyboardFocusWithin && CurrentReviewAnchor()==before,
                    "F05-18 GNOME note and selection before retake");
                await Click("复拍原位置");
                while (savingBaseline || capturing)
                {
                    if (Picker()!=null) throw new IOException("Unexpected region picker on a changed frame");
                    await Task.Delay(32,token);
                }
                await Wait(()=>IsVisible && IsActive && workbenchNote.IsKeyboardFocusWithin,"note after retake");
                await baselineWrites.WaitAsync(token);
                Check(Message.IsEffectivelyVisible && Message.Bounds.Width>0 &&
                    Message.Text=="复拍失败。屏幕布局、缩放或截图来源已变化，请使用“重新定位复拍”。" &&
                    workbenchCommands["重新定位复拍"].IsEffectivelyEnabled && workbenchNote.Text=="副屏基准" &&
                    source==priorImage && source!.Pixels.SequenceEqual(pixels.Pixels) && CurrentReviewAnchor()==before &&
                    workbenchAfter==null && comparisonView==null && File.GetLastWriteTimeUtc(path)==modified &&
                    File.ReadAllBytes(path).SequenceEqual(bytes) &&
                    Directory.EnumerateFiles(Portable.Data,"*.flypin",SearchOption.AllDirectories).Single()==path,
                    $"F05-18 GNOME unplug original archive, 16560 pixels, anchor and focus preserved, prompt={Message.Text}");
                await Snap(this,"retake-refused");
                File.WriteAllText(Path.Combine(Root,"restored"),Environment.ProcessId.ToString());
                await Wait(()=>File.Exists(Path.Combine(Root,"done")),"Shell focus after refusal");
                return;
            }
            if (guard)
            {
                if (!HasWaylandWindow) throw new IOException("Expected native Wayland workbench");
                // Imported window coordinates can fit a new screenshot exactly.
                // Neither a dead native binding nor a former grant authorizes that crop.
                int reads=0;
                testCaptureSource=(_,_)=>{ reads++; throw new IOException("Unexpected screenshot"); };
                var shared=new ReviewAnchor(new(frame),frame,location,"window");
                var bound=shared with { Backend="win",NeedsWindow=true,
                    SavedWindow=new(new(360,280),new(30,15),144) };
                foreach (var (prior,hint) in new[] {
                    (shared,"该记录来自窗口共享，请使用“重新定位复拍”重新选择区域。"),
                    (bound,"原窗口信息不可用，请重新截图设为基准。")
                })
                {
                    Portable.Data=Directory.CreateDirectory(Path.Combine(Root,prior.Backend,"env","data")).FullName;
                    var color=prior==shared ? SKColors.Azure : SKColors.Olive;
                    using var layer=Solid(size,color);
                    var info=new XElement("ReviewInfo",prior.Xml(),new XElement("Captured",DateTime.Now),
                        new XElement("Note",prior.Backend),new XElement("Marks"));
                    await LegacyReview.SaveBaseline(new(info,EditorInkRenderer.Png(layer),size),null,token);
                    var path=LegacyReview.BaselinePath;
                    var original=File.ReadAllBytes(path);
                    var stamp=File.GetLastWriteTimeUtc(path);
                    await Click("打开上次基准");
                    await Wait(()=>baselineStored && CurrentReviewAnchor()==prior &&
                        workbenchNote?.Text==prior.Backend,"load window anchor "+prior.Backend);
                    await pendingPreview.WaitAsync(token);
                    workbenchNote!.Focus();
                    await Wait(()=>workbenchNote.IsKeyboardFocusWithin,"focus before "+prior.Backend);
                    await Click("复拍原位置");
                    await Wait(()=>!savingBaseline && IsVisible && workbenchNote.IsKeyboardFocusWithin,
                        "focus after "+prior.Backend);
                    await baselineWrites.WaitAsync(token);
                    Check(reads==0 && Picker()==null && Message.Text=="复拍失败。"+hint &&
                        CurrentReviewAnchor()==prior && workbenchNote.Text==prior.Backend &&
                        source?.GetPixel(0,0)==color && workbenchAfter==null && comparisonView==null &&
                        File.GetLastWriteTimeUtc(path)==stamp && File.ReadAllBytes(path).SequenceEqual(original) &&
                        Directory.EnumerateFiles(Portable.Data,"*.flypin",SearchOption.AllDirectories).Single()==path,
                        $"F05-18 {prior.Backend} zero reads, original archive + focus preserved, prompt={Message.Text}");
                    await Snap(this,"rejected-"+prior.Backend);
                }
                return;
            }
            if (relink)
            {
                await CheckBaselineWindow(Click,Picker,Wait,token);
                return;
            }
            if (reader)
            {
                string saved=Path.Combine(Directory.GetParent(Root)!.FullName,"slot","env","data","baseline.flypin");
                File.Copy(saved,LegacyReview.BaselinePath);
                await Click("打开上次基准");
                await Wait(()=>baselineStored && comparisonView!=null,"open the saved slot at startup");
                using var after=SKBitmap.Decode(workbenchAfter);
                Check(workbenchNote!.Text=="记录 B" && after.GetPixel(0,0)==SKColors.Olive &&
                    source!.GetPixel(54,39)==SKColors.Black && uncropped!.GetPixel(54,39)==SKColors.Gold &&
                    editorMarks is [{Tool:PinTool.Cover}] && repeatedAt.HasValue,
                    "F05-16 cold reader opens B with note, original, editable cover and retake");
                await Snap(this,"opened-b");
                return;
            }
            foreach(string route in routes)
            {
                Portable.Data=Directory.CreateDirectory(Path.Combine(Root,route,"env","data")).FullName;
                if (route=="window")
                {
                    CheckBaselineGeometry(size);
                    continue;
                }
                using var baseLayer=Solid(size,SKColors.Azure);
                if (route=="slot")
                {
                    await LegacyReview.Archive(Portable.Data,baseLayer,null,token,note:"独立截图历史");
                    var folder=Path.Combine(Portable.Data,"history");
                    var single=LegacyReview.Scan(folder,token).Item1.Single();
                    byte[] archived=File.ReadAllBytes(single.Path);
                    LoadSelection(baseLayer,null,[],null,null);
                    workbenchNote!.Text="记录 A";
                    await Store();
                    string slot=LegacyReview.BaselinePath;
                    byte[] first=File.ReadAllBytes(slot);
                    using var raw=Solid(size,SKColors.Gold);
                    var cover=new PinMark(PinTool.Cover,0xff000000,4,[new(43,23),new(76,54)]);
                    using var image=RegionPicker.RenderSelection(raw,[cover]);
                    LoadSelection(image,raw,[cover],null,null);
                    workbenchNote.Text="记录 B";
                    using var after=Solid(size,SKColors.Olive);
                    workbenchAfter=EditorInkRenderer.Png(after);
                    repeatedAt=DateTime.Now;
                    await Store();
                    var backup=LegacyReview.Inspect(slot+".bak").WorkbenchData();
                    using var restored=SKBitmap.Decode(backup.Seed.Baseline);
                    Check(Directory.GetFiles(Portable.Data,"*.flypin").Length==1 &&
                        File.ReadAllBytes(slot+".bak").SequenceEqual(first) && restored.Pixels.SequenceEqual(baseLayer.Pixels) &&
                        (string?)backup.Seed.Info.Element("Note")=="记录 A" && backup.After==null &&
                        LegacyReview.Scan(folder,token).Item1.Count==1 && File.ReadAllBytes(single.Path).SequenceEqual(archived),
                        "F05-16 A retained as a readable exact backup, B replaces the only slot, history separate");
                    await ReadSavedSlot(token);
                    continue;
                }
                var screens=DesktopCapture.Displays(Screens,false).Areas;
                var display=ReviewAnchor.ImageArea(screens[0],frame);
                var anchor=new ReviewAnchor(display,frame,new(31,54,w,h),ReviewAnchor.CurrentBackend);
                if (route=="blocked")
                    anchor=anchor with {Display=new(-350001,-200007,130,100),Backend=DesktopCapture.UsesPortal?"x11":anchor.Backend};
                LoadSelection(baseLayer,null,[],null,anchor);
                workbenchNote!.Text="原有记录";
                await Store();
                byte[] initial=File.ReadAllBytes(LegacyReview.BaselinePath);
                int reads=0;
                testCaptureSource=(_,cancel)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    reads++;
                    var pixels=Solid(frame,SKColors.White);
                    pixels.SetPixel(location.X,location.Y,reads==1 ? SKColors.Red : SKColors.Green);
                    pixels.SetPixel(location.Right-1,location.Bottom-1,SKColors.Firebrick);
                    return Task.FromResult<SKBitmap?>(pixels);
                };
                if (route=="blocked")
                {
                    workbenchNote.Focus();
                    await Wait(()=>workbenchNote.IsKeyboardFocusWithin,"focus before original-position retake");
                    await Click("复拍原位置");
                    await Wait(()=>!savingBaseline && IsVisible && workbenchNote.IsKeyboardFocusWithin,"focus after missing display");
                    Check(reads==0 && Message.Text?.Contains("布局")==true && CurrentReviewAnchor()==anchor &&
                        workbenchAfter==null && File.ReadAllBytes(LegacyReview.BaselinePath).SequenceEqual(initial),
                        "F05-18 missing display or changed backend stops before capture, focus and saved baseline preserved");
                    await Click("重新定位复拍");
                    await Wait(()=>Picker()!=null,"cancelled placement picker");
                    var overlay=Picker()!;
                    await RegionPicker.TestRetakePointer(overlay,location,true);
                    await Wait(()=>!savingBaseline && IsVisible,"cancel placement");
                    Check(reads==1 && CurrentReviewAnchor()==anchor && workbenchAfter==null && Message.Text?.Contains("取消")==true &&
                        File.ReadAllBytes(LegacyReview.BaselinePath).SequenceEqual(initial),
                        "F05-19 out-of-bounds placement and cancel keep original archive, note and anchor");
                    continue;
                }
                await Click("重新定位复拍");
                await Wait(()=>Picker()!=null,"original-size retake picker");
                await RegionPicker.TestRetakePointer(Picker()!,location,false);
                await Wait(()=>!savingBaseline && IsVisible && comparisonView!=null,"relocated comparison");
                void Verify(SKColor color)
                {
                    var stored=LegacyReview.Inspect(LegacyReview.BaselinePath).WorkbenchData();
                    using var after=SKBitmap.Decode(stored.After);
                    Check(CurrentReviewAnchor()?.Selection==location &&
                        ReviewAnchor.Read(stored.Seed.Info,screens).Selection==location &&
                        after.Width==w && after.Height==h && after.GetPixel(0,0)==color &&
                        after.GetPixel(w-1,h-1)==SKColors.Firebrick && workbenchNote.Text=="原有记录",
                        $"F05-19 expected {location} {color} actual={CurrentReviewAnchor()?.Selection}, "+
                        $"stored={ReviewAnchor.Read(stored.Seed.Info,screens).Selection} size={after.Width}x{after.Height}, "+
                        $"corners={after.GetPixel(0,0)}/{after.GetPixel(after.Width-1,after.Height-1)}, note={workbenchNote.Text}");
                }
                Verify(SKColors.Red);
                await Click("复拍原位置");
                if (DesktopCapture.UsesPortal)
                {
                    await Wait(()=>Picker()!=null,"portal retake confirmation");
                    RegionPicker.ConfirmTestRetake(Picker()!,location);
                }
                await Wait(()=>!savingBaseline && IsVisible && comparisonView!=null,"follow newly stored placement");
                Verify(SKColors.Green);
                Check(reads==2 && Picker()==null,"F05-19 next original-position retake follows replacement without another selection");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            testCaptureSource=null;
            Portable.Data=data;
        }
    }

    private static Process StartBaselineChild(string next,string mode)
    {
        var entry=System.Reflection.Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck))
            throw new IOException("Invalid reader entry point");
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        start.ArgumentList.Add(next);
        start.Environment["FLYPIN_CHECK_INCREMENT"]="baseline-route";
        start.Environment["FLYPIN_BASELINE_ROUTE"]=mode;
        return Process.Start(start) ?? throw new IOException("No baseline child process");
    }

    private static async Task ReadSavedSlot(CancellationToken token)
    {
        var next=Path.Combine(Root,"slot-reread");
        using var child=StartBaselineChild(next,"slot-reader");
        try
        {
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(8),token);
            string error=Path.Combine(next,"error.txt");
            if (child.ExitCode!=0) throw new IOException(File.Exists(error)?File.ReadAllText(error):"Reader exit "+child.ExitCode);
            var lines=File.ReadAllLines(Path.Combine(next,"checks.txt"));
            Check(child.Id!=Environment.ProcessId && lines[0].Contains("cold reader opens B") && lines.Last()=="PASS",
                "F05-16 fresh process opened B through the workbench button and exited");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }

    // A second test process owns the only native target. All screenshots
    // below are generated in memory, even while the fixture changes position.
    private async Task BaselineWindowFixture()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(11));
        var start=Screens.Primary!.Bounds.Position;
        var target=new Window {Title="FlyPin retake fixture",WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,CanResize=false,
            Width=360/Screens.Primary.Scaling,Height=232/Screens.Primary.Scaling,
            Position=new(start.X+80,start.Y+90),Content=new TextBlock {Text="FlyPin · 复拍测试"}};
        try
        {
            target.Show();
            await Task.Delay(120,timeout.Token);
            File.WriteAllText(Path.Combine(Root,"ready"),"");
            while (!File.Exists(Path.Combine(Root,"move"))) await Task.Delay(16,timeout.Token);
            var a=target.Position;
            target.Position=new PixelPoint(a.X+176,a.Y+120);
            while (!File.Exists(Path.Combine(Root,"end"))) await Task.Delay(16,timeout.Token);
        }
        finally { target.Close(); }
    }

    private async Task CheckBaselineWindow(Func<string,Task> click,Func<Window?> picker,
        Func<Func<bool>,string,Task> wait,CancellationToken token)
    {
        var next=Path.Combine(Root,"retake-fixture");
        using var child=StartBaselineChild(next,"window-fixture");
        try
        {
            await wait(()=>File.Exists(Path.Combine(next,"ready")),"child window visible");
            SnapWindow? Target()
            {
                var windows=new Dictionary<int,SnapWindow>();
                DesktopCapture.WindowsBoxes(windows);
                foreach (var native in windows.Values)
                    if (native.ProcessId==child.Id && native.Bounds.Width>=230 && native.Bounds.Height>=148)
                        return native;
                return null;
            }
            var native=Target() ?? throw new IOException("No native child window");
            var display=Screens.Primary!.Bounds;
            PixelRect Inside(SnapWindow client)=>new(client.Bounds.X-display.X+48,client.Bounds.Y-display.Y+35,132,80);
            var selected=Inside(native);
            var hit=LivePinTarget.FromHit(native,display.TransformTo(display.Size),selected) ??
                throw new IOException("No child identity");
            var stale=new ReviewAnchor(display,display.Size,selected,"win") {ActiveWindow=hit};
            var saved=ReviewAnchor.Read(new XElement("ReviewInfo",stale.Xml()),[display]);
            using var pixels=new SKBitmap(selected.Width,selected.Height);
            pixels.Erase(SKColors.LightSkyBlue);
            LoadSelection(pixels,null,[],null,saved);
            await pendingPreview.WaitAsync(token);
            int reads=0;
            testCaptureSource=(area,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                if (area!=display) throw new IOException("Unexpected desktop area "+area);
                var canvas=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                canvas.Erase(SKColors.White);
                canvas.SetPixel(selected.X,selected.Y,++reads==1 ? SKColors.Blue : SKColors.Gold);
                return Task.FromResult<SKBitmap?>(canvas);
            };
            await click("重新定位复拍");
            await wait(()=>picker()!=null,"relink picker");
            RegionPicker.TestWindowRetake(picker()!,selected);
            await wait(()=>!savingBaseline && IsVisible,"relinked comparison");
            void Verify(SKColor color)
            {
                var current=CurrentReviewAnchor();
                using var image=SKBitmap.Decode(workbenchAfter ?? throw new IOException("No comparison: "+Message.Text));
                Check(current?.ActiveWindow?.Window.Handle==native.Handle && current.ActiveWindow.Window.Process==child.Id &&
                    current.Selection==selected && image.GetPixel(0,0)==color && image.Width==132 && image.Height==80,
                    "F05-19 explicit click binds child process, retake reads exact child offset "+selected);
            }
            Verify(SKColors.Blue);
            File.WriteAllText(Path.Combine(next,"move"),"");
            await wait(()=>Target() is {} moved && moved.Handle==native.Handle &&
                moved.Bounds.X==native.Bounds.X+176 && moved.Bounds.Y==native.Bounds.Y+120,"child window moved");
            selected=Inside(Target()!.Value);
            await click("复拍原位置");
            await wait(()=>!savingBaseline && IsVisible,"follow relocated child");
            Verify(SKColors.Gold);
            File.WriteAllText(Path.Combine(next,"end"),"");
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(3),token);
            Check(reads==2 && child.ExitCode==0 && picker()==null,
                "F05-19 native Windows relink follows moved target from saved geometry, synthetic pixels, child exited");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }

    private static void CheckBaselineGeometry(PixelSize size)
    {
        var geometry=new RetakeWindow(new(360,280),new(30,15),144);
        var moved=new PixelRect(240,120,360,280);
        var expected=new PixelRect(270,135,size.Width,size.Height);
        Check(geometry.Match(moved,144,size)==expected && geometry.Match(moved,192,size)==null &&
            geometry.Match(new(240,120,361,280),144,size)==null && geometry.Match(moved,144,new(360,280))==null,
            "F05-18/19 window offset retained, wrong DPI, size or clipped selection refused (geometry)");
        var screen=new PixelRect(0,0,1200,700);
        var anchor=new ReviewAnchor(screen,screen.Size,expected,"win") { NeedsWindow=true,SavedWindow=geometry };
        var info=new XElement("ReviewInfo",anchor.Xml());
        var saved=ReviewAnchor.Read(info,[screen]);
        Check(saved.ActiveWindow==null && saved.NeedsWindow && saved.SavedWindow==geometry &&
            !info.Descendants("Handle").Any(),"F05-19 geometry survives archive without a native identity");
        var action=new RetakePlacement(size,null);
        Check(action.At(new(336,90),screen.Size,null,[new(0,0,380,600),new(400,0,620,600)])==null,
            "F05-19 fixed placement rejects monitor gaps");
        using var wrong=new SKBitmap(size.Width+1,size.Height);
        wrong.Erase(SKColors.Azure);
        var seed=new ReviewSeed(info,[],size);
        var shot=new ReviewCapture(seed,null) {Relocation=action};
        try
        {
            shot.Capture(wrong,screen,screen.Size,new(expected.Position,new PixelSize(wrong.Width,wrong.Height)));
            throw new InvalidOperationException("Unexpected retake resizing");
        }
        catch (IOException error)
        {
            Check(error.Message.Contains("尺寸") && shot.Png==null && shot.Anchor==null,
                "F05-19 different size never resized or committed");
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static void TestWindowRetake(Window host,PixelRect expected)
    {
        var picker=(RegionPicker)host.Content!;
        var top=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached retake picker");
        var area=picker.ContentRect();
        var point=picker.TranslatePoint(new Point(area.X+area.Width*(expected.X+30)/picker.selectionSize.Width,
            area.Y+area.Height*(expected.Y+20)/picker.selectionSize.Height),top) ?? throw new IOException("No projection");
        using var pointer=new Pointer(191,PointerType.Mouse,true);
        picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,top,point,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        Check(picker.relocation?.Hint=="点击同尺寸窗口以复拍   ·   Esc 取消" && picker.hover==expected,
            "F05-19 same-size native window previews its saved relative subregion");
        picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,top,point,2,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
    }

    internal static void ConfirmTestRetake(Window host,PixelRect expected)
    {
        var picker=(RegionPicker)host.Content!;
        Check(picker.confirmPortal && picker.recalled==expected,"F05-19 portal confirms the exact relocated area");
        picker.RaiseEvent(new KeyEventArgs {RoutedEvent=KeyDownEvent,Key=Key.Enter});
    }

    internal static async Task TestRetakePointer(Window host,PixelRect expected,bool cancel)
    {
        var picker=(RegionPicker)host.Content!;
        var top=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached retake picker");
        using var pointer=new Pointer(142,PointerType.Mouse,true);
        Point At(int x,int y)
        {
            var area=picker.ContentRect();
            return picker.TranslatePoint(new Point(area.X+area.Width*x/picker.selectionSize.Width,
                area.Y+area.Height*y/picker.selectionSize.Height),top) ?? throw new IOException("No retake projection");
        }
        void Press(Point p) => picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,top,p,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        void Release(Point p) => picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,top,p,3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        if (cancel)
        {
            var edge=At(986,610);
            Press(edge);
            Release(edge);
            picker.RaiseEvent(new KeyEventArgs {RoutedEvent=KeyDownEvent,Key=Key.Enter});
            Check(host.IsVisible && picker.hover==null && picker.notice?.Contains("超出屏幕")==true,
                "F05-19 no clipping at edge and Enter cannot substitute the entire frame");
            picker.RaiseEvent(new KeyEventArgs {RoutedEvent=KeyDownEvent,Key=Key.Escape});
            return;
        }
        if (DesktopCapture.UsesPortal)
            await InkUndoCase.Until(()=>host.WindowState==WindowState.FullScreen &&
                picker.Bounds.Size==host.ClientSize && host.Screens.All.Any(screen=>
                    Math.Abs(screen.Bounds.Width-host.ClientSize.Width*host.RenderScaling)<=1 &&
                    Math.Abs(screen.Bounds.Height-host.ClientSize.Height*host.RenderScaling)<=1),
                "fullscreen relocation surface",CancellationToken.None);
        var target=At(expected.X,expected.Y);
        picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,top,target,0,
            new(0,PointerUpdateKind.Other),0));
        Check(picker.relocation?.Hint=="点击新选区左上角   ·   Esc 取消" && picker.hover==expected &&
            picker.recalled==null && picker.regionAction==null,
            "F05-19 pointer previews the original size from its top left");
        var previewBounds=picker.ContentRect();
        await Snap(host,"retake-position");
        // The compositor may update fullscreen geometry between the first
        // pointer and the rendered preview. Reproject this same source point.
        var current=At(expected.X,expected.Y);
        Press(current);
        Check(picker.hover==expected,$"F05-19 press {picker.hover}, preview {previewBounds}, now {picker.ContentRect()}");
        Release(current);
    }
}
#endif
