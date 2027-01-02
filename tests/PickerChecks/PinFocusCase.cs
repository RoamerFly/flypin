#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal async Task<string> CheckGnomePixels(CancellationToken cancel)
    {
        using var reference=SKBitmap.Decode(Path.Combine(Root,"..","reference.png"));
        int width=reference.Width, height=reference.Height;
        if (width*1000!=height*2880 || selectionSize!=new PixelSize(width,height) ||
            Bounds.Size!=new Size(1600,1000) || snapPixels==null)
            throw new IOException($"Unexpected GNOME frame {width}x{height} picker {selectionSize} {Bounds}");
        // A 2880x1000 logical stage letterboxed in the 1600x1000 picker.
        // The physical mouse starts at (1400,400), over the secondary display in the frame.
        int startX=2520*width/2880, startY=320*height/1000;
        var samples=new List<object>();
        var colors=new HashSet<string>();
        foreach (var (key,x,y) in new[]{("mouse",startX,startY),("W",startX,startY-1),
            ("A",startX-1,startY-1),("S",startX-1,startY),("D",startX,startY),
            ("restore",2610*width/2880,410*height/1000)})
        {
            File.WriteAllText(Path.Combine(Root,$"pixel-{samples.Count}"),key);
            bool local=key is not ("mouse" or "restore");
            var point=new PixelPoint(x,y);
            long deadline=Environment.TickCount64+4500;
            while (!hasPointer || virtualFrom.HasValue!=local || SamplePoint(ContentRect(),selectionSize)!=point)
            {
                if (Environment.TickCount64>deadline)
                    throw new IOException($"{key} expected {point} actual {SamplePoint(ContentRect(),selectionSize)} cursor={cursor} origin={virtualFrom}");
                await Task.Delay(25,cancel);
            }
            var color=reference.GetPixel(x,y);
            string hex=$"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
            string rgb=$"rgb({color.Red}, {color.Green}, {color.Blue})";
            if (CursorColor()!=hex || CursorColor(true)!=rgb || anchor!=null || recalled!=null ||
                (local && virtualFrom!=new Point(1400,400)) ||
                (!local && cursor!=(key=="mouse" ? new Point(1400,400) : new Point(1450,450))))
                throw new IOException($"{key} {point} expected {hex} {rgb}, actual {CursorColor()} {CursorColor(true)} cursor={cursor}");
            samples.Add(new {key,x,y,hex,rgb});
            if (local) colors.Add(hex);
        }
        if (colors.Count!=4) throw new IOException("Expected four distinct source pixel colours on the scaled output");
        File.WriteAllText(Path.Combine(Root,"pixel-6"),"Escape");
        return JsonSerializer.Serialize(new {width,height,samples});
    }
}

public partial class SaveWindow
{
    internal async Task CheckPinFocus(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] ordinary=["edge","top"];
        string[] clipboard=["clip-image","clip-file","clip-multi","clip-folder","clip-text","clip-color"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_PIN_FOCUS")?.Split(',') ?? ordinary;
        string initial=Portable.Data;
        if (initial!=Path.Combine(Path.GetFullPath(Root),"env","data") || pins.Count!=0 || canReactivate ||
            tray!=null || Directory.EnumerateFileSystemEntries(initial).Any() ||
            requested.Except(ordinary.Concat(clipboard)).Any() || requested.Distinct().Count()!=requested.Length)
            throw new IOException("Requires an isolated empty pin profile and explicit valid cases");
        // No clipboard cases are included by default. Reject even a mixed
        // selection on the wrong platform before creating any test windows.
        if (requested.Intersect(clipboard).Any()) RequirePinXvfb();
        foreach (string id in requested)
        {
            string folder=Directory.CreateDirectory(Path.Combine(Root,id)).FullName;
            Portable.Data=Directory.CreateDirectory(Path.Combine(folder,"env","data")).FullName;
            try
            {
                var editor=new SaveWindow();
                try
                {
                    if (id=="edge") await editor.CheckDuplicateRelease();
                    else if (id=="top") await editor.CheckNativePinOrder(app);
                    else await editor.CheckX11Paste(id,folder);
                }
                finally { editor.EndRoute(); }
            }
            finally { Portable.Data=initial; }
        }
    }

    private async Task CheckDuplicateRelease()
    {
        using var raw=new SKBitmap(320,200,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Teal);
        var mark=new PinMark(PinTool.Cover,0xff00cc22,4,[new(30,30),new(56,62)]);
        var pin=PinWindow.FromReview(EditorInkRenderer.Png(raw),[mark],Report);
        AddPin(pin);
        await UntilText(()=>pin.IsVisible && pin.Bounds.Width>0,"edge pin layout");
        await pin.CheckOutsideUndo();
    }

    private static void CheckSecondaryPlacement()
    {
        PixelRect primary=new(0,0,1600,1000), secondary=new(1600,0,1280,720);
        PixelRect[] original=[primary,secondary];
        var layout=new PortalPinOrigin(original,new(2880,1000));
        Check(layout.Matches(original) && !layout.Matches([primary]) &&
            !layout.Matches([primary,secondary.WithY(100)]) &&
            !layout.Matches([]) && !new PortalPinOrigin([],layout.Frame).Matches([]) &&
            !new PortalPinOrigin(original,new(1280,720)).Matches(original) &&
            !new PortalPinOrigin(original,new(351,180)).Matches(original) &&
            !new PortalPinOrigin([primary],new(351,180)).Matches([primary]) &&
            new PortalPinOrigin([primary],primary.Size).Matches([primary]),
            "F04-01 only full unscaled grants can map into an unchanged desktop layout");
        var twice=new PortalPinOrigin(original,new(5760,2000));
        var pixels=new PixelRect(2844,460,702,360);
        Check(twice.ScaledSelection(original,pixels)?.Rect==new PixelRect(1422,230,351,180) &&
            twice.ScaledSelection(original,pixels.WithY(461))==null &&
            twice.ScaledSelection([primary],pixels)==null &&
            layout.ScaledSelection(original,pixels)==null,
            "F04-01 exact logical placement for unchanged double raster only");
        var fractional=new PortalPinOrigin(original,new(3600,1250));
        var crop=new PixelRect(1800,310,450,225);
        Check(fractional.ScaledSelection(original,crop)==(new PixelRect(1440,248,360,180),1.25) &&
            fractional.ScaledSelection(original,crop.WithY(311))==null &&
            fractional.ScaledSelection([primary],crop)==null &&
            new PortalPinOrigin(original,new(3600,1251)).ScaledSelection(original,crop)==null,
            "F04-01 stable fractional frame, exact selection edges only");
    }

    private async Task CheckSecondaryPinSelection(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!DesktopCapture.UsesPortal || Screens.All.Count!=2 ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Root!=Environment.GetEnvironmentVariable("FLYPIN_ORDER_ROOT")) throw new IOException("Hosted dual display only");
        bool pixel=Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIXEL")=="1";
        if (!pixel) CheckSecondaryPlacement();
        else if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_REAL_SHOT")!="1")
            throw new IOException("Pixel check requires an actual portal screenshot");
        Console.WriteLine("GNOME outputs "+string.Join(" / ",Screens.All.Select(s=>$"{s.Bounds} scale={s.Scaling}")));
        var previous=testCaptureSource;
        int calls=0;
        var opened=new List<string>();
        using var watch=Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>opened.Add(w.GetType().Name),
            Avalonia.Interactivity.RoutingStrategies.Direct,true);
        var bounds=new PixelRect(2520,230,351,180);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_REAL_SHOT")=="1")
        {
            if (previous!=null || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
                Environment.GetEnvironmentVariable("RUNNER_OS")!="Linux" ||
                Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="flypin-check" ||
                Environment.GetEnvironmentVariable("DISPLAY")!=null)
                throw new IOException("Expected a private native Screenshot portal");
            File.WriteAllText(Path.Combine(Root,"expect.tmp"),JsonSerializer.Serialize(new {pid=Environment.ProcessId}));
            File.Move(Path.Combine(Root,"expect.tmp"),Path.Combine(Root,"expect"));
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(38));
            if (pixel)
            {
                var capture=Capture(cancel:limit.Token);
                Window? Selector()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                while (!capture.IsCompleted && Selector() is not { IsActive:true, ClientSize.Width:1600 })
                    await Task.Delay(40,limit.Token);
                if (capture.IsCompleted) await capture;
                var host=Selector() ?? throw new IOException("Expected a visible pixel picker "+Message.Text);
                host.UpdateLayout();
                var panel=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                var result=await panel.CheckGnomePixels(limit.Token);
                await capture.WaitAsync(limit.Token);
                Check(Selector()==null && !IsVisible && !opened.Contains(nameof(PinWindow)) &&
                    !opened.Contains(nameof(SaveWindow)) && testCaptureSource==null &&
                    !Directory.EnumerateFiles(Portable.Data,"*.png",SearchOption.AllDirectories).Any(),
                    "F01-14 GNOME WASD source pixels, HEX/RGB, mouse restored, Esc without pin");
                File.WriteAllText(Path.Combine(Root,"pixel.tmp"),result);
                File.Move(Path.Combine(Root,"pixel.tmp"),Path.Combine(Root,"pixel.json"));
                return;
            }
            // Do not inject a capture source. The external observer compares
            // the desktop and the portal response after FlyPin has finished.
            if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_NO_FILE")=="1")
            {
                try { await Capture(cancel:limit.Token); }
                catch (IOException e) when (e.Message.Contains("系统未将截图交给 FlyPin"))
                {
                    ShowDesktopError(e.Message);
                    await UntilText(()=>app.Windows.Any(w=>w.Title=="截图" && w.IsActive),"missing screenshot guidance");
                    var dialog=app.Windows.Single(w=>w.Title=="截图" && w.IsActive);
                    Check(!IsVisible && !opened.Contains(nameof(SaveWindow)) && !opened.Contains(nameof(PinWindow)) &&
                        dialog.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsVisible && t.Text==e.Message &&
                            t.Bounds.Width>0 && t.Text.Contains("手动打开")) &&
                        !Directory.EnumerateFiles(Portable.Data,"*.png",SearchOption.AllDirectories).Any(),
                        "GNOME secondary display failure: guidance focused, no workbench, pin or PNG");
                    dialog.Close();
                    return;
                }
                throw new IOException("Expected missing portal response file");
            }
            await Capture(cancel:limit.Token);
            Check(!IsVisible && app.Windows.OfType<PinWindow>().Count()==1 &&
                !opened.Contains(nameof(SaveWindow)) && testCaptureSource==null,
                "GNOME secondary display native screenshot Ctrl+T opens only one pin "+string.Join(",",opened)+" "+Message.Text);
            if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_FRACTION")=="1")
            {
                var shown=app.Windows.OfType<PinWindow>().Single();
                Console.WriteLine($"Projected pin {shown.Bounds} scale={shown.RenderScaling} content={(shown.Content as Border)?.Margin}");
                if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_ZOOM_MOVE")=="1") shown.TraceCrossScale();
            }
            while (!File.Exists(Path.Combine(Root,"done"))) await Task.Delay(60,limit.Token);
            if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_ZOOM_TOGGLE")=="1")
                await app.Windows.OfType<PinWindow>().Single().CheckOriginalPinMenu(limit.Token);
            Check(Directory.GetFiles(Path.Combine(Portable.Data,"auto-pins"),"*.png").Length==1,
                "GNOME secondary display one persisted pin");
            return;
        }
        using var source=new SKBitmap(2880,1000);
        using var canvas=new SKCanvas(source);
        canvas.Clear(SKColors.CadetBlue);
        using var paint=new SKPaint { Color=SKColors.OrangeRed };
        canvas.DrawRect(2533,257,162,45,paint);
        paint.Color=SKColors.GreenYellow;
        canvas.DrawRect(2805,304,37,86,paint);
        try
        {
            testCaptureSource=(_,_)=>{ calls++; return Task.FromResult<SKBitmap?>(source.Copy()); };
            File.WriteAllText(Path.Combine(Root,"expect.tmp"),JsonSerializer.Serialize(new {pid=Environment.ProcessId}));
            File.Move(Path.Combine(Root,"expect.tmp"),Path.Combine(Root,"expect"));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
            await Capture(cancel:timeout.Token);
            Check(calls==1 && !IsVisible && app.Windows.OfType<PinWindow>().Count()==1 &&
                !opened.Contains(nameof(SaveWindow)),"GNOME secondary display Ctrl+T opens only one pin "+string.Join(",",opened));
            for(int i=0;i<160 && !File.Exists(Path.Combine(Root,"done"));i++) await Task.Delay(60);
            Check(File.Exists(Path.Combine(Root,"done")),"GNOME secondary display geometry");
            using var displayed=SKBitmap.Decode(Path.Combine(Root,"rendered.png"));
            var file=Directory.GetFiles(Path.Combine(Portable.Data,"auto-pins"),"*.png").Single();
            using var saved=SKBitmap.Decode(file);
            Check(displayed.Width==2880 && displayed.Height==1000 && saved.Width==351 && saved.Height==180,
                $"GNOME secondary display image sizes {displayed.Width}x{displayed.Height} and {saved.Width}x{saved.Height}");
            for (int y=0;y<bounds.Height;y++) for(int x=0;x<bounds.Width;x++)
            {
                int sx=x+bounds.X,sy=y+bounds.Y;
                var expected=source.GetPixel(sx,sy);
                if (saved.GetPixel(x,y)!=expected || displayed.GetPixel(sx,sy)!=expected)
                    throw new IOException($"Pin pixel {x},{y} expected {expected} session {saved.GetPixel(x,y)} displayed {displayed.GetPixel(sx,sy)}");
            }
            Check(true,"GNOME secondary display 63180 original, pin file and compositor pixels match");
        }
        finally { testCaptureSource=previous; }
    }

    private async Task CheckNativePinOrder(IClassicDesktopStyleApplicationLifetime app)
    {
        EnablePinSession();
        using var raw=new SKBitmap(340,210,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.CadetBlue);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="select")
        {
            await CheckSecondaryPinSelection(app);
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="second")
        {
            Console.WriteLine("Displays "+string.Join(" / ",Screens.All.Select(s=>$"{s.Bounds} primary={s.IsPrimary}")));
            Check(Screens.All.Count==2 && Screens.All.All(s=>s.Scaling==1),"GNOME two scale-one outputs");
            // Wayland does not promise an IsPrimary designation. The private
            // second connector is the only 1280x720 mode. Mutter independently
            // verifies that this is not its primary display.
            var bounds=Screens.All.Single(s=>s.Bounds.Width==1280 && s.Bounds.Height==720).Bounds;
            bool unplug=Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_UNPLUG")=="1";
            if (unplug)
                for(int y=0;y<raw.Height;y++) for(int x=0;x<raw.Width;x++)
                    raw.SetPixel(x,y,new SKColor((byte)(x%251),(byte)y,(byte)((x+3*y)%241)));
            PinSelection(raw,new PixelRect(bounds.Right-344,bounds.Y+180,340,210),[],null);
            var selected=app.Windows.OfType<PinWindow>().Single();
            if (unplug)
            {
                bool changed=false;
                void OnChanged(object? sender,EventArgs e) => changed |= Screens.All.Count==1;
                Screens.Changed+=OnChanged;
                try
                {
                    await selected.ObserveGnomeKeys(async ()=>
                    {
                        for(int i=0;i<260 && !(changed && File.Exists(Path.Combine(Root,"removed")));i++)
                            await Task.Delay(50);
                        Check(changed && File.Exists(Path.Combine(Root,"removed")) && Screens.All.Count==1 &&
                            Screens.All.Single().Bounds==new PixelRect(0,0,1600,1000),"F04-07 GNOME output removed and Screens.Changed");
                        RestoreInteraction(this,new RoutedEventArgs(Button.ClickEvent));
                        await Task.Delay(300);
                        Check(app.Windows.OfType<PinWindow>().Single()==selected && selected.IsVisible &&
                            selected.IsHitTestVisible && selected.WindowState==WindowState.Normal,"F04-07 GNOME original pin interactive");
                        File.WriteAllText(Path.Combine(Root,"recover"),"ready");
                    });
                }
                finally { Screens.Changed-=OnChanged; }
                using var shot=SKBitmap.Decode(Path.Combine(Root,"moved.png"));
                var rect=File.ReadAllText(Path.Combine(Root,"moved")).Split(' ').Select(int.Parse).ToArray();
                Check(shot.Width==1600 && shot.Height==1000 && rect[2]==360 && rect[3]==230,"F04-07 GNOME final dimensions");
                for(int y=0;y<raw.Height;y++) for(int x=0;x<raw.Width;x++)
                    if (shot.GetPixel(rect[0]+10+x,rect[1]+10+y)!=raw.GetPixel(x,y))
                        throw new IOException($"F04-07 GNOME moved pixel differs at {x},{y}");
                Check(selected.IsVisible && selected.IsActive && selected.IsHitTestVisible && selected.Topmost &&
                    app.Windows.OfType<PinWindow>().Single()==selected,"F04-07 GNOME unplug 2 to 1, recover and drag, 71400 exact pixels");
            }
            else await selected.ObserveGnomeKeys();
            Check(!IsVisible && !app.Windows.OfType<SaveWindow>().Any(w=>w.IsVisible),"GNOME secondary display no workbench");
            return;
        }
        var pin=new PinWindow(CopyPreview(raw),Report);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE") is "nudge" or "grip")
            pin.PrepareSelection(new PixelRect(490,271,340,210),[]);
        AddPin(pin);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE") is "nudge" or "grip")
        {
            await pin.ObserveGnomeKeys();
            return;
        }
        var other=new Window { Width=244,Height=140,CanResize=false,WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,Title="FlyPin overlap fixture",
            Content=new Border { Background=Brushes.Firebrick } };
        async Task Compare(PinWindow current,bool above,string step)
        {
            await UntilText(()=>app.Windows.Contains(current) && current.IsVisible && current.Bounds.Width>0,
                "visible pin "+step);
            Check(current.StoredTop(above),"F04-05 T, checkmark and persisted TopMost agree "+step);
            // A synthetic T does not transfer focus. Re-present the ordinary
            // window so a no-op Activate on the already active fixture cannot
            // leave the previous ordering in place.
            if (other.IsVisible) other.Hide();
            if (!DesktopCapture.UsesPortal)
            {
                var middle=current.PointToScreen(new Point(current.Bounds.Width/2,current.Bounds.Height/2));
                other.Position=new PixelPoint(middle.X-90,middle.Y-55);
            }
            other.Show();
            other.Activate();
            await UntilText(()=>other.IsVisible && other.Bounds.Width>0,"overlap fixture "+step);
            await Task.Delay(100);
            if (DesktopCapture.UsesPortal)
            {
                if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_ORDER")=="1")
                {
                    if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                        Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")
                        throw new IOException("Expected isolated GNOME shell");
                    string record=Path.Combine(Root,"layer");
                    await File.WriteAllTextAsync(Path.Combine(Root,"expect"),step);
                    await UntilText(()=>File.Exists(record) &&
                        File.ReadAllText(record).Trim()==step+" "+(above?"pin":"other"),
                        "GNOME compositor order "+step);
                    Check(current.IsVisible && other.IsVisible && !other.Topmost,
                        "F04-05 GNOME real stacking and overlap "+step);
                    return;
                }
                Check(current.IsVisible && other.IsVisible && !other.Topmost,
                    "F04-05 Wayland client state only, compositor stacking not exposed "+step);
                return;
            }
            bool Ordered()
            {
                PixelRect Area(Window w)=>new(w.PointToScreen(default),PixelSize.FromSize(w.Bounds.Size,w.RenderScaling));
                var common=Area(current).Intersect(Area(other));
                if (common.Width<25 || common.Height<25) return false;
                var at=new PixelPoint(common.X+common.Width/2,common.Y+common.Height/2);
                return DesktopCapture.FixtureAbove(above?current:other,above?other:current,at);
            }
            await UntilText(Ordered,"native overlap "+step+" pin="+current.Position+" other="+other.Position);
            Check(Ordered(),"F04-05 native overlap "+step+" winner="+(above?"pin":"normal window"));
        }
        try
        {
            await Compare(pin,true,"initial");
            pin.TransformPress(Key.T);
            await Compare(pin,false,"first T");
            pin.TransformPress(Key.T);
            await Compare(pin,true,"second T");
            // Rehydrate only from the automatic profile; no close queue and
            // no final save on exit can repair a missing T-triggered write.
            pin.ExitSession(false);
            var restarted=new SaveWindow();
            try
            {
                restarted.EnablePinSession();
                await Compare(restarted.pins.Single(),true,"session restored");
            }
            finally { restarted.EndRoute(); }
        }
        finally { other.Close(); }
    }

    // A Windows private desktop still shares the user's clipboard. Only the
    // GitHub-hosted Linux job's own local, authenticated Xvfb may run this.
    internal static void RequirePinXvfb()
    {
        static string Env(string key)=>Environment.GetEnvironmentVariable(key) ?? "";
        string display=Env("DISPLAY"),auth=Env("XAUTHORITY"),workspace=Env("GITHUB_WORKSPACE");
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("RUNNER_OS")!="Linux" || Env("FLYPIN_XVFB")!="1" || Env("XDG_SESSION_TYPE")!="x11" ||
            Env("WAYLAND_DISPLAY")!="" || !Regex.IsMatch(display,@"^:[1-9]\d{1,4}$") ||
            !Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(auth) || !File.Exists(auth) ||
            Path.GetDirectoryName(Root)!=Path.GetFullPath(Path.Combine(workspace,"artifacts","parity","x11")))
            throw new IOException("Clipboard test is restricted to the GitHub Actions Xvfb job");
        if (!int.TryParse(File.ReadAllText("/tmp/.X"+display[1..]+"-lock").Trim(),out var pid) || pid<2 ||
            File.ReadAllText($"/proc/{pid}/comm").Trim()!="Xvfb")
            throw new IOException("Not an isolated virtual display");
        var command=File.ReadAllText($"/proc/{pid}/cmdline").Split('\0');
        if (!command.Contains(display) || !command.Zip(command.Skip(1)).Any(x=>x.First=="-auth" && x.Second==auth) ||
            !command.Zip(command.Skip(1)).Any(x=>x.First=="-nolisten" && x.Second=="tcp"))
            throw new IOException("Display does not belong to this authenticated Xvfb session");
    }

    private async Task CheckX11Paste(string id,string folder)
    {
        RequirePinXvfb();
        Show();
        await UntilText(()=>IsVisible && Bounds.Width>0,"X11 editor");
        string image=Path.Combine(folder,"半透明 样图.png"),file=Path.Combine(folder,"说明.txt");
        using var pixels=new SKBitmap(130,90,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.Teal);
        pixels.SetPixel(0,0,SKColors.Transparent);
        pixels.SetPixel(70,55,new SKColor(128,64,32,128));
        var png=EditorInkRenderer.Png(pixels);
        string[]? files=id switch
        {
            "clip-file"=>[image],
            "clip-multi"=>[image,file],
            "clip-folder"=>[Directory.CreateDirectory(Path.Combine(folder,"目录 样例")).FullName],
            _=>null
        };
        if (files?.Contains(image)==true) File.WriteAllBytes(image,png);
        if (files?.Contains(file)==true) File.WriteAllText(file,"FlyPin");
        string? words=id switch { "clip-text"=>"FlyPin 清单\n第二行", "clip-color"=>"#147FC2", _=>null };
        string kind=id switch { "clip-file" or "clip-image"=>"image", "clip-text"=>"text", "clip-color"=>"color", _=>"files" };
        string target=files!=null ? "text/uri-list" : words!=null ? "UTF8_STRING" : "image/png";
        byte[] payload=files!=null ? Encoding.UTF8.GetBytes(string.Concat(files.Select(p=>new Uri(p).AbsoluteUri+"\r\n"))) :
            words!=null ? Encoding.UTF8.GetBytes(words) : png;

        // A separate selection owner forces Avalonia to negotiate the real X11
        // format. -quiet keeps xclip in the foreground so cleanup owns its PID.
        var start=new ProcessStartInfo("/usr/bin/xclip") { UseShellExecute=false, RedirectStandardInput=true,
            RedirectStandardError=true, ArgumentList={"-quiet","-selection","clipboard","-in","-target",target} };
        if (DesktopCapture.PrivateSelectionOwner()!=0) throw new IOException("Expected an empty private selection");
        RequirePinXvfb();
        using var owner=Process.Start(start) ?? throw new IOException("X11 clipboard owner failed");
        try
        {
            await owner.StandardInput.BaseStream.WriteAsync(payload);
            owner.StandardInput.Close();
            await UntilText(()=>owner.HasExited || DesktopCapture.PrivateSelectionOwner()!=0,"X11 selection "+id);
            if (owner.HasExited) throw new IOException("xclip "+await owner.StandardError.ReadToEndAsync());
            RequirePinXvfb();
            await PasteFromClipboard(files==null?null:folder);
            Check(pins.Count==1 && pins[0].IsVisible && pins[0].MatchesPinContent(kind,files,words),
                "F04-29 external X11 "+target+" "+id+" -> "+kind+" "+Message.Text);
        }
        finally
        {
            if (!owner.HasExited) owner.Kill();
            await owner.WaitForExitAsync();
        }
    }
}

internal sealed partial class PinWindow
{
    internal bool StoredTop(bool expected) => persisted && automatic && Topmost==expected &&
        topItem.IsChecked==expected && JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(FileName(".json")))?.TopMost==expected;

    internal void TraceCrossScale()
    {
        void Trace(string stage) => File.AppendAllText(Path.Combine(Root,"cross-scale.txt"),
            $"{stage} scale={RenderScaling} zoom={zoom} {Width}x{Height} original={originalView} active={IsActive}\n");
        Trace("opened");
        PointerEntered+=(_,_)=>Trace("enter");
        PointerExited+=(_,_)=>Trace("exit");
        AddHandler(PointerMovedEvent,(_,e)=>{
            var b=e.GetCurrentPoint(this).Properties;
            Trace($"move {e.GetPosition(this)} {b.PointerUpdateKind} L={b.IsLeftButtonPressed} M={b.IsMiddleButtonPressed}");
        },RoutingStrategies.Tunnel,true);
        ScalingChanged+=(_,_)=>Trace("scale");
        SizeChanged+=(_,_)=>Trace("size");
        AddHandler(PointerPressedEvent,(_,e)=>Trace($"down {e.GetPosition(this)} {e.Source}"),RoutingStrategies.Tunnel,true);
        AddHandler(PointerReleasedEvent,(_,e)=>Trace($"up {e.InitialPressMouseButton} {e.GetPosition(this)} {e.Source}"),RoutingStrategies.Bubble,true);
    }

    internal async Task CheckOriginalPinMenu(CancellationToken token)
    {
        var command=effectsMenu!.Items.OfType<MenuItem>().Single(m=>m.Header?.ToString()=="原始大小");
        void Trace(string stage) => File.AppendAllText(Path.Combine(Root,"zoom-menu.txt"),
            $"{stage}: raster={rasterScale} window={RenderScaling} source={SnapshotSize} zoom={zoom} client={ClientSize}\n");
        Trace("before");
        Check(command.IsEnabled && ClientSize==new Size(384,204),"GNOME original selection dimensions");
        ResizeTo(288d/SnapshotSize.Width);
        while (ClientSize!=new Size(312,168)) await Task.Delay(30,token);
        Trace("reduced");
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Trace("requested");
        while (ClientSize!=new Size(384,204)) await Task.Delay(30,token);
        Trace("restored");
        Check(Math.Abs(zoom * RenderScaling - 1)<1e-6 &&
            Math.Round((ClientSize.Width - 24) * RenderScaling)==SnapshotSize.Width &&
            Math.Round((ClientSize.Height - 24) * RenderScaling)==SnapshotSize.Height,
            "GNOME original menu 1:1 source pixels at current scale");
        Check(Width==384 && Height==204,"GNOME original size menu restores 360x180 image and 12pt inset");
    }

    internal async Task ObserveGnomeKeys(Func<Task>? afterMapped=null)
    {
        if (!OperatingSystem.IsLinux() || !DesktopCapture.UsesPortal ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="flypin-check" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
            Root!=Environment.GetEnvironmentVariable("FLYPIN_ORDER_ROOT"))
            throw new IOException("Private Wayland session required");
        await UntilText(()=>IsVisible && Bounds.Width>0,"GNOME visible pin");
        Check(RenderScaling==1 && !locked && StoredTop(true),"F04-07 scale 1 and unlocked");
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_WHEEL")=="1")
        {
            void Trace(string s) => File.AppendAllText(Path.Combine(Root,"pointer.txt"),s+Environment.NewLine);
            AddHandler(PointerMovedEvent,(_,e)=>Trace($"move {e.GetPosition(this)} {e.Source}"),RoutingStrategies.Tunnel,true);
            AddHandler(PointerWheelChangedEvent,(_,e)=>Trace($"wheel {e.GetPosition(this)} {e.Delta} {e.Source}"),
                RoutingStrategies.Tunnel,true);
            SizeChanged+=(_,e)=>Trace($"size {e.NewSize}");
        }
        var observed=new List<string>();
        AddHandler(KeyUpEvent,(_,e)=>{
            if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.L)) return;
            string item=$"{e.Key} {(locked?1:0)}";
            observed.Add(item);
            File.AppendAllText(Path.Combine(Root,"received"),item+"\n");
        },Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
        File.WriteAllText(Path.Combine(Root,"expect.tmp"),JsonSerializer.Serialize(new {pid=Environment.ProcessId,title=Title}));
        File.Move(Path.Combine(Root,"expect.tmp"),Path.Combine(Root,"expect"));
        if (afterMapped!=null) await afterMapped();
        for (int i=0;i<500 && !File.Exists(Path.Combine(Root,"done"));i++) await Task.Delay(50);
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="second")
        {
            Check(File.Exists(Path.Combine(Root,"done")) && observed.Count==0 && IsVisible,"GNOME secondary display aligned");
            return;
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_CASE")=="grip")
        {
            if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_WHEEL")=="1")
            {
                Check(File.Exists(Path.Combine(Root,"done")) && observed.SequenceEqual(new[]{"Right 0"}) &&
                    !locked && StoredTop(true) && IsVisible,"F04-07 GNOME wheel anchor and right arrow");
                return;
            }
            Check(File.Exists(Path.Combine(Root,"done")) && observed.Count==0 && !locked && IsVisible,
                "F04-07 GNOME physical grip and opposite edge");
            return;
        }
        string[] expected=["Right 0","Down 0","Left 0","Up 0","L 1",
            "Right 1","Down 1","Left 1","Up 1","L 0","Right 0","Left 0"];
        Check(File.Exists(Path.Combine(Root,"done")) && observed.SequenceEqual(expected) && !locked &&
            StoredTop(true) && IsVisible,"F04-07 GNOME physical arrow releases and lock state");
    }

    internal async Task CheckOutsideUndo()
    {
        TransformPress(Key.Space);
        await UntilText(()=>Editing && PictureBounds().Width>0,"editing duplicate");
        ChooseTool(PinTool.Select);
        var prior=marks.Single();
        var points=prior.Points.ToArray();
        var saved=Png();
        var host=(Grid)((Border)Content!).Child!;
        var root=host.GetPresentationSource()?.RootVisual ?? throw new IOException("No pin root");
        Point At(int x,int y)
        {
            var area=PictureBounds();
            return host.TranslatePoint(new Point(area.X+x*area.Width/320,area.Y+y*area.Height/200),root)!.Value;
        }
        using var pointer=new Pointer(108,PointerType.Mouse,true);
        const KeyModifiers keys=KeyModifiers.Alt|KeyModifiers.Shift;
        var first=At(40,45);
        var last=At(55,280);
        host.RaiseEvent(new PointerPressedEventArgs(host,pointer,root,first,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),keys,1));
        host.RaiseEvent(new PointerEventArgs(PointerMovedEvent,host,pointer,root,last,2,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),keys));
        host.RaiseEvent(new PointerReleasedEventArgs(host,pointer,root,last,3,
            new(0,PointerUpdateKind.LeftButtonReleased),keys,MouseButton.Left));
        Check(marks.Length==2 && marks[0]==prior && marks[0].Points.SequenceEqual(points) &&
            marks[1].Points[0].X==points[0].X && marks[1].Points[^1].Y is >150 and <=200 && pen==null,
            "F04-24 constrained duplicate released beyond the lower edge leaves the source unchanged");
        TransformPress(Key.Z,KeyModifiers.Control);
        Check(marks.Length==1 && marks[0]==prior && marks[0].Points.SequenceEqual(points) && Png().SequenceEqual(saved),
            "F04-24 one undo after out-of-bounds release removes only the clipped duplicate");
    }
}

internal static partial class DesktopCapture
{
    [DllImport(Xlib)] private static extern nint XGetSelectionOwner(nint display,nint selection);

    internal static nint PrivateSelectionOwner()
    {
        SaveWindow.RequirePinXvfb();
        nint display=XOpenDisplay(0);
        if (display==0) throw new IOException("Private X11 display unavailable");
        try { return XGetSelectionOwner(display,XInternAtom(display,"CLIPBOARD",0)); }
        finally { XCloseDisplay(display); }
    }

    internal static bool FixtureAbove(Window front,Window back,PixelPoint at)
    {
        nint a=front.TryGetPlatformHandle()?.Handle ?? 0,b=back.TryGetPlatformHandle()?.Handle ?? 0;
        if (a==0 || b==0) return false;
        if (OperatingSystem.IsWindows())
        {
            // GW_HWNDPREV traverses towards the front on the same desktop.
            for (int i=0;i<256 && b!=0;i++)
                if ((b=GetWindow(b,3))==a) return true;
            return false;
        }
        if (OperatingSystem.IsMacOS())
            return front.TryGetPlatformHandle()?.HandleDescriptor=="NSWindow" && MacPointer.PinInFront(a,at);
        SaveWindow.RequirePinXvfb();
        nint display=XOpenDisplay(0);
        if (display==0) return false;
        try
        {
            nint atom=XInternAtom(display,"_NET_CLIENT_LIST_STACKING",1);
            if (atom==0) return false;
            int status=XGetWindowProperty(display,XDefaultRootWindow(display),atom,0,512,0,0,
                out _,out int bits,out var count,out _,out var ptr);
            try
            {
                if (status!=0 || bits!=32 || ptr==0 || count>512) return false;
                int indexA=-1,indexB=-1;
                for (int i=0;i<(int)count;i++)
                {
                    nint window=Marshal.ReadIntPtr(ptr,i*IntPtr.Size);
                    if (window==a) indexA=i;
                    if (window==b) indexB=i;
                }
                return indexB>=0 && indexA>indexB;
            }
            finally { if (ptr!=0) XFree(ptr); }
        }
        finally { XCloseDisplay(display); }
    }
}

internal static partial class MacPointer
{
    internal static bool PinInFront(nint handle,PixelPoint sample)
    {
        var number=Send(handle,sel_registerName("windowNumber"));
        var point=new Pair { X=sample.X,Y=CGDisplayBounds(CGMainDisplayID()).Size.Y-sample.Y };
        return number>0 && AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),point,0)==number;
    }
}
#endif
