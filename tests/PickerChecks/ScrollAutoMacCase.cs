#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckScrollAutoMac(IClassicDesktopStyleApplicationLifetime app)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string rid=Env("RID")??"", mode=Env("FLYPIN_SCROLL_AUTO_MAC")??"";
        if (!OperatingSystem.IsMacOS() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("RUNNER_OS")!="macOS" || Env("FLYPIN_CHECK_INCREMENT")!="scroll-auto-mac" ||
            rid is not ("osx-arm64" or "osx-x64") || mode is not ("up" or "down" or "left" or "covered" or "limited" or "revoked") ||
            Root!=Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","parity",rid,"scroll-auto-"+mode) ||
            app.MainWindow!=this || IsVisible || !workbench || tray!=null || canReactivate || capturing ||
            registered.Count!=0 || scrollController!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || !MacPointer.MacPauseAllowed())
            throw new IOException("Isolated Mac runner and screen preflight required");

        var screen=Screens.All.Single();
        var area=screen.Bounds;
        if (area.Position!=default || screen.Scaling!=1 || area.Width<980 || area.Height<700)
            throw new IOException("Unexpected native document geometry "+area);
        new LongCaptureSettings(LongIncludeCursor:false,LongTrimReverse:false).Store(Portable.Data);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var token=stop.Token;
        var center=new PixelPoint(area.Width/2,area.Height/2);
        var box=new PixelRect(center.X-120,center.Y-80,240,160);
        var manual=new PixelPoint(center.X+9,center.Y+7);
        bool horizontal=mode=="left";
        int sign=mode is "down" or "revoked"?-1:1;
        int autoSign=mode=="up"?1:-1;
        int limit=horizontal?7:5; // 4 or 2 movements, then exactly three unchanged frames.
        string Mark(string name)=>Path.Combine(Root,name);
        var file=new FileInfo(Path.Combine(Env("RUNNER_TEMP")!,"auto-peer"));
        if (!file.Exists || file.LinkTarget!=null) throw new IOException("Expected private AppKit document");
        using var peer=Process.Start(new ProcessStartInfo(file.FullName){UseShellExecute=false}) ??
            throw new IOException("No AppKit receiver");
        try
        {
            await InkUndoCase.Until(()=>peer.HasExited || File.Exists(Mark("ready")),"receiver startup",token);
            if (peer.HasExited) throw new IOException("AppKit receiver failed "+peer.ExitCode);
            uint number=uint.Parse(File.ReadAllText(Mark("ready")));
            bool Receiver(PixelPoint p)=>!peer.HasExited && MacPointer.ScrollWindowAt(p)==number;
            await InkUndoCase.Until(()=>Receiver(center) && Receiver(manual),"native document visibility",token);
            var guard=new ScrollVisibility(box,MacPointer.ScrollWindowAt);
            void Layers(string stage,PixelPoint point)
            {
                var summary=MacPointer.AutoScrollLayers(point,peer.Id,number);
                Console.WriteLine($"::notice title=Mac F06-07 target::{mode} {stage} {summary}");
                File.AppendAllText(Mark("layers.txt"),stage+" "+summary+"\n");
            }
            (int Pid,uint Window,PixelRect Frame) Target(string stage,PixelPoint point)
            {
                Layers(stage,point);
                try { return MacPointer.ScrollTarget(point); }
                catch (IOException error)
                {
                    throw new IOException($"{stage} {MacPointer.AutoScrollLayers(point,peer.Id,number)} {error.Message}",error);
                }
            }
            async Task<SKBitmap?> Read(CancellationToken ct)
            {
                if (!Receiver(center) || !guard.Visible()) throw new IOException("Lost private document");
                var image=await DesktopCapture.Grab(box,true,ct);
                if (image!=null && File.Exists(Mark("wheel-1")))
                    File.AppendAllText(Mark("paint.txt"),$"read {image.GetPixel(4,4)} {image.GetPixel(4,24)} {File.ReadAllText(Mark("wheel-1"))}\n");
                return image;
            }
            await Task.Delay(390,token);
            if (mode=="covered")
            {
                if (Target("bind",center).Window!=number) throw new IOException("Wrong test document");
                using var wheel=new MacScrollWheel(center);
                var cover=new Window { WindowDecorations=WindowDecorations.None,ShowInTaskbar=false,
                    WindowStartupLocation=WindowStartupLocation.Manual,Width=200,Height=100,
                    Position=new PixelPoint(center.X-100,center.Y-50),Topmost=true };
                int stray=0;
                cover.AddHandler(InputElement.PointerWheelChangedEvent,(_,_)=>stray++,Avalonia.Interactivity.RoutingStrategies.Tunnel);
                try
                {
                    cover.Show();
                    await InkUndoCase.Until(()=>!Receiver(center) && cover.IsActive,"cover active",token);
                    await Task.Delay(320,token);
                    Layers("covered",center);
                    bool rejected=false;
                    try { wheel.Step(false,1); }
                    catch (IOException ex) when (ex.Message.Contains("遮挡")) { rejected=true; }
                    Check(rejected,"F06-07 covered center rejected");
                    await Task.Delay(400,token);
                }
                finally { cover.Close(); }
                await InkUndoCase.Until(()=>Receiver(center),"original visible again",token);
                bool latched=false;
                try { wheel.Step(false,1); }
                catch (IOException ex) when (ex.Message.Contains("已停止")) { latched=true; }
                await Task.Delay(520,token);
                Check(latched && stray==0 && !peer.HasExited &&
                    !Directory.EnumerateFiles(Root,"app-event-*").Any() && !File.Exists(Mark("wheel-1")),
                    "F06-07 no input on cover or original, no implicit resume");
                File.WriteAllText(Mark("stop"),"");
                await peer.WaitForExitAsync().WaitAsync(token);
                Check(peer.ExitCode==0,"F06-07 receiver closed");
                return;
            }
            Layers("before-capture",center);
            async Task<SKBitmap> PaintedSeed()
            {
                // AppKit window visibility can precede the first paint.
                // Independently predict 150 interior swatches on the page.
                for (int attempt=0;attempt<8;attempt++)
                {
                    var image=await Read(token) ?? throw new IOException("Missing document seed");
                    int matching=0;
                    for (int y=4;y<160;y+=16) for (int x=4;x<240;x+=16)
                    {
                        uint n=(uint)(((90+x)&~3)+(horizontal?60:0)+719*(((70+y)&~3)+(horizontal?0:60)));
                        n=unchecked((n^(n>>16))*0x7feb352dU);
                        n=unchecked((n^(n>>15))*0x846ca68bU);
                        var c=image.GetPixel(x,y);
                        if (Math.Abs(c.Red-(int)(n&255))<=12 && Math.Abs(c.Green-(int)((n>>8)&255))<=12 &&
                            Math.Abs(c.Blue-(int)((n>>16)&255))<=12) matching++;
                    }
                    File.AppendAllText(Mark("paint.txt"),$"seed {attempt} {matching}/150 {image.Width}x{image.Height} {image.GetPixel(4,4)}\n");
                    if (matching==150) return image;
                    image.Dispose();
                    await Task.Delay(240,token);
                }
                throw new IOException("Missing AppKit seed "+File.ReadAllText(Mark("paint.txt")));
            }
            using var seed=await PaintedSeed();
            Layers("after-capture",center);
            var session=new ScrollSession(seed,horizontal);
            // Exercise the manual wheel on the original source before the controller
            // begins its capture loop. The driver still resolves the live target on every step.
            await Task.Delay(420,token);
            var target=Target("before-manual",center);
            if (target.Pid!=peer.Id || target.Window!=number || Target("manual-point",manual)!=target || peer.HasExited)
                throw new IOException("Wrong receiver for manual wheel");
            void GuardManual()
            {
                token.ThrowIfCancellationRequested();
                if (!Receiver(manual) || !guard.Visible() || !MacPointer.AutoFront(peer.Id) ||
                    MacPointer.ScrollTarget(manual)!=target)
                    throw new IOException("Lost the foreground AppKit document before manual input");
            }
            await InkUndoCase.Until(()=>MacPointer.AutoFront(peer.Id),"foreground receiver",token);
            MacPointer.InkMouse(5,manual,GuardManual);
            await Task.Delay(220,token);
            MacPointer.ManualAutoProbeWheel(manual,horizontal,sign,GuardManual);
            await InkUndoCase.Until(()=>File.Exists(Mark("wheel-1")),"manual native wheel",token);
            await Task.Delay(200,token);
            if (mode=="revoked")
            {
                Check(File.ReadAllText(Mark("wheel-1")).StartsWith($"{number} 0 -1 {manual.X} {manual.Y} 80 ",
                    StringComparison.Ordinal),"F06-19 native AppKit source advanced by 20 px");
                await CheckRevokedMac(app,seed,session,area,box,guard,Read,token);
                File.WriteAllText(Mark("stop"),"");
                await peer.WaitForExitAsync().WaitAsync(token);
                Check(peer.ExitCode==0 && Directory.GetFiles(Root,"wheel-*").Length==1,"F06-19 no further wheel input");
                return;
            }
            MacPointer.LimitScrollForCheck=mode=="limited";
            var capture=ScrollToolbar.RunSession(session,area,box,area.Size,screen.Scaling,horizontal,null,null,token,Read,guard:guard);
            var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            var field=new Button { Content="焦点" };
            var focus=new Window { WindowDecorations=WindowDecorations.None,WindowStartupLocation=WindowStartupLocation.Manual,
                Position=new PixelPoint(32,screen.WorkingArea.Y+20),Content=field,Width=122,Height=46,ShowInTaskbar=false };
            try
            {
                var auto=bar.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="auto");
                var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
                string? Message()=>AutomationProperties.GetHelpText(status);
                async Task Wait(Func<bool> ready,string step)
                {
                    while (!ready())
                    {
                        if (token.IsCancellationRequested || capture.IsCompleted || peer.HasExited)
                            throw new IOException($"{mode} {step} visible={bar.IsVisible} active={bar.IsActive} auto={auto.IsChecked} "+
                                $"msg={Message()} length={session.Length} events={Directory.GetFiles(Root,"wheel-*").Length}");
                        await Task.Delay(30);
                    }
                }
                if (mode=="limited")
                {
                    await Wait(()=>bar.IsVisible && guard.Visible(),"limited toolbar");
                    Check(!auto.IsEnabled && ToolTip.GetTip(auto)?.ToString()==MacPointer.ScrollPermissionHint &&
                        AutomationProperties.GetHelpText(auto)==MacPointer.ScrollPermissionHint,
                        "F06-07 controlled denial disables Auto and exposes the permission hint");
                    var doneButton=bar.GetVisualDescendants().OfType<Button>().Single(x=>x.Name=="done");
                    bar.Activate();
                    await Wait(()=>bar.IsActive && doneButton.IsEffectivelyEnabled,"manual still available");
                    InkUndoCase.KeyPress(bar,Key.A);
                    var strip=bar.GetVisualDescendants().OfType<TextBlock>().Single(x=>x.Name=="progress");
                    Check(strip.IsEffectivelyVisible && strip.Text==MacPointer.ScrollPermissionHint &&
                        auto.IsChecked!=true && Message()==MacPointer.ScrollPermissionHint,
                        "F06-07 A explains access without sending a wheel");
                    await Task.Delay(780,token);
                    Check(Directory.GetFiles(Root,"wheel-*").Length==1 && !peer.HasExited,"F06-07 only manual input");
                    InkUndoCase.KeyPress(bar,Key.Escape);
                    using var dismissed=await capture.WaitAsync(token);
                    Check(dismissed==null,"F06-07 Esc closes limited toolbar");
                    return;
                }
                await Wait(()=>bar.IsVisible && auto.IsEffectivelyEnabled && guard.Visible(),"native toolbar");
                Layers("toolbar",center);
                await Wait(()=>File.Exists(Mark("wheel-1")) && session.Length==session.Span+20,"manual movement");
                bar.Activate();
                auto.Focus();
                await Wait(()=>bar.IsActive && auto.IsFocused && guard.Visible(),"foreground toolbar");
                if (peer.HasExited || Target("after-activation",center)!=target) throw new IOException("Changed center");
                InkUndoCase.KeyPress(auto,Key.A);
                await Wait(()=>File.Exists(Mark("wheel-2")) || auto.IsChecked!=true,"first automatic event");
                if (auto.IsChecked!=true) Layers("auto-refused",center);
                Check(auto.IsChecked==true && File.Exists(Mark("wheel-2")),"F06-07 "+mode+" first automatic event "+Message());
                focus.Show();
                focus.Activate();
                field.Focus();
                await Wait(()=>focus.IsActive && field.IsFocused,"switch focus");
                Check(auto.IsChecked==true && guard.Visible() && Target("after-focus",center)==target,
                    "F06-07 "+mode+" switched keyboard focus while retaining the same document");
                await Wait(()=>auto.IsChecked!=true,"stop at endpoint");
                await Task.Delay(420,token);
                Check(Message()?.Contains("连续未变")==true && focus.IsActive && field.IsFocused && auto.IsEnabled &&
                    session.Length==session.Span+(horizontal?80:60),
                    $"F06-07 {mode} endpoint status={Message()} final length={session.Length}");
                int offset=60;
                for (int i=1;i<=limit+1;i++)
                {
                    int d=i==1?sign:autoSign;
                    var point=i==1?manual:center;
                    offset=Math.Clamp(offset-20*d,0,120);
                    string expected=$"{number} {(horizontal?d:0)} {(horizontal?0:d)} {point.X} {point.Y} {offset}";
                    string actual=File.ReadAllText(Mark("wheel-"+i));
                    if (!actual.StartsWith(expected+" ",StringComparison.Ordinal) || i>=3 && !actual.EndsWith(" 0",StringComparison.Ordinal))
                        throw new IOException($"{mode} event {i} expected {expected}, received {actual}");
                }
                Check(Directory.GetFiles(Root,"wheel-*").Length==limit+1,
                    $"F06-07 {mode} target={number} center={center} native auto={limit} final three unchanged");
                InkUndoCase.KeyPress(bar,Key.Escape);
                using var result=await capture.WaitAsync(token);
                Check(result==null && scrollController==null,"F06-07 "+mode+" driver released");
            }
            finally
            {
                if (focus.IsVisible) focus.Close();
                if (bar.IsVisible) bar.Close();
                stop.Cancel();
                if (!capture.IsCompleted) { using var ignored=await capture.WaitAsync(TimeSpan.FromSeconds(2)); }
            }
            File.WriteAllText(Mark("stop"),"");
            await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(peer.ExitCode==0 && Directory.GetFiles(Root,"wheel-*").Length==limit+1,"F06-07 no late wheel");
        }
        finally
        {
            MacPointer.LimitScrollForCheck=false;
            if (!peer.HasExited) { peer.Kill(); await peer.WaitForExitAsync(); }
            var native=Directory.GetFiles(Root,"app-event-*").OrderBy(f=>f).Select(File.ReadAllText).ToArray();
            var view=Directory.GetFiles(Root,"wheel-*").OrderBy(f=>f).Select(File.ReadAllText).ToArray();
            Console.WriteLine($"::notice title=Mac F06-07 deliveries::{mode} manual={manual} center={center} "+
                $"NSApp={native.Length} view={view.Length} {string.Join(" / ",native.Take(5))} viewRows={string.Join(" / ",view.Take(3))}");
            if (File.Exists(Mark("paint.txt")))
                Console.WriteLine($"::notice title=Mac F06-07 paint::{mode} {string.Join(" / ",File.ReadLines(Mark("paint.txt")).Take(5))}");
        }
    }

    private async Task CheckRevokedMac(IClassicDesktopStyleApplicationLifetime app,SKBitmap seed,
        ScrollSession session,PixelRect area,PixelRect box,ScrollVisibility guard,
        Func<CancellationToken,Task<SKBitmap?>> read,CancellationToken token)
    {
        if (ScrollToolbar.TestScrollPermission!=null || !MacPointer.CanReadScreen())
            throw new IOException("Expected real initial screen recording authorization");
        int allowed=0,denied=0,reads=0;
        string? phase=Environment.GetEnvironmentVariable("FLYPIN_RESTART_DENIAL");
        int expected=phase=="pending" ? 2 : 1;
        bool deny=false;
        Button? restartTrigger=null;
        using var first=seed.Copy(SKColorType.Bgra8888);
        SKBitmap? second=null, beforeDenial=null;
        async Task<SKBitmap?> Live(CancellationToken ct)
        {
            if (++reads>expected || denied!=0 || deny) throw new IOException("Unexpected additional frame acquisition");
            if (reads==2)
            {
                var replacement=await read(ct) ?? throw new IOException("Missing restart frame");
                deny=true;
                return replacement;
            }
            var image=await read(ct) ?? throw new IOException("Missing native second frame");
            second=image.Copy(SKColorType.Bgra8888);
            return image;
        }
        // Observe actual authorization until the native second frame is
        // stitched. Only the subsequent preflight result is simulated.
        ScrollToolbar.TestScrollPermission=()=>{
            if (session.Length==180 && second!=null && beforeDenial==null)
            {
                beforeDenial=session.Finish();
                if (phase==null) deny=true;
                else restartTrigger!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            if (deny)
            {
                denied++;
                return false;
            }
            allowed++;
            return MacPointer.CanReadScreen();
        };
        Window? bar=null;
        try
        {
            var capture=ScrollToolbar.RunSession(session,area,box,area.Size,1,false,null,null,token,Live,guard:guard);
            bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
            var auto=bar.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="auto");
            Button Find(string name)=>bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name==name);
            var done=Find("done");
            var restart=Find("restart");
            var save=Find("saveLong");
            restartTrigger=restart;
            if (phase!=null)
            {
                Window? Question()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新开始长截图");
                await InkUndoCase.Until(()=>Question()?.ClientSize.Width>0,"restart confirmation",token);
                Check(reads==1 && beforeDenial!=null && session.Length==180,"F06-19 stitched before restart "+phase);
                deny=phase=="confirm";
                var confirm=Question()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="重新开始");
                confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            await InkUndoCase.Until(()=>bar.Title=="FlyPin · 长截图已停止","No stopped long screenshot toolbar",token);
            string? message=AutomationProperties.GetHelpText(status);
            Check(allowed>0 && denied==1 && reads==expected && session.Position==20 && session.Length==180 &&
                !auto.IsVisible && !auto.IsEnabled && !restart.IsEnabled && save.IsEffectivelyEnabled &&
                done.IsEffectivelyEnabled && message=="屏幕录制权限已撤回 · 已保留 180 px，可保存或完成",
                $"F06-19 simulated preflight denial after two native frames message={message} phase={phase} reads={reads} allowed={allowed} denied={denied}");
            await Task.Delay(650,token);
            Check(!capture.IsCompleted && reads==expected && denied==1 && MacPointer.CanReadScreen(),
                "F06-19 no polling in review, real TCC authorization unchanged");
            bar.Activate();
            done.BringIntoView();
            await Task.Delay(240,token);
            var point=done.PointToScreen(new Point(done.Bounds.Width/2,done.Bounds.Height/2));
            void Guard()
            {
                token.ThrowIfCancellationRequested();
                if (!bar.IsVisible || !done.IsEffectivelyVisible || !done.IsEffectivelyEnabled ||
                    MacPointer.CueNumber(bar)<=0 || MacPointer.ScrollWindowAt(point)!=MacPointer.CueNumber(bar) ||
                    point!=done.PointToScreen(new Point(done.Bounds.Width/2,done.Bounds.Height/2)))
                    throw new IOException("Done button lost native input ownership");
            }
            int clicks=0;
            done.Click+=(_,_)=>clicks++;
            MacPointer.InkMouse(5,point,Guard);
            await InkUndoCase.Until(()=>MacPointer.InkCursor()==point && done.IsPointerOver,"Done hover missing",token);
            MacPointer.InkMouse(1,point,Guard);
            MacPointer.InkMouse(2,point,Guard);
            using var result=await capture.WaitAsync(TimeSpan.FromSeconds(4),token) ?? throw new IOException("No retained image");
            Check(clicks==1 && !bar.IsVisible && scrollController==null && reads==expected && denied==1 &&
                result.Width==240 && result.Height==180 && second!=null,"F06-19 native Done returned 240x180 and released controller");
            using (var png1=first.Encode(SKEncodedImageFormat.Png,100))
            using (var png2=second!.Encode(SKEncodedImageFormat.Png,100))
            using (var png3=result.Encode(SKEncodedImageFormat.Png,100))
            {
                File.WriteAllBytes(Path.Combine(Root,"first.png"),png1.ToArray());
                File.WriteAllBytes(Path.Combine(Root,"second.png"),png2.ToArray());
                File.WriteAllBytes(Path.Combine(Root,"retained.png"),png3.ToArray());
            }
            Check(beforeDenial!=null && result.GetPixelSpan().SequenceEqual(beforeDenial.GetPixelSpan()),
                "F06-19 before denial and native Done 43200 pixels exact");
            int diff=0,peak=0,neither=0;
            for (int y=0;y<180;y++) for (int x=0;x<240;x++)
            {
                var a=y<160?first.GetPixel(x,y):second!.GetPixel(x,y-20);
                var b=y>=20?second!.GetPixel(x,y-20):a;
                var r=result.GetPixel(x,y);
                if (r!=a && r!=b) neither++;
                if (a==b) continue;
                diff++;
                peak=Math.Max(peak,Math.Max(Math.Abs(a.Red-b.Red),Math.Max(Math.Abs(a.Green-b.Green),Math.Abs(a.Blue-b.Blue))));
            }
            Console.WriteLine($"::notice title=Mac capture overlap::different={diff}/33600 peak={peak} neither={neither}");
            // With no header/footer, 20px movement and 140px of overlap,
            // the documented 12px inset splices at row 148. Check the
            // actual source of every byte, even when the two OS captures
            // have slightly different colors for the same document pixel.
            Check(neither==0 && peak<=1,$"F06-19 OS overlap identical={diff==0} different={diff}/33600 peak={peak}");
            for (int y=0;y<180;y++)
            {
                var row=result.GetPixelSpan().Slice(y*result.RowBytes,240*4);
                var source=y<148 ? first : second!;
                int inputRow=y<148 ? y : y-20;
                if (!row.SequenceEqual(source.GetPixelSpan().Slice(inputRow*source.RowBytes,240*4)))
                    throw new IOException("Unexpected retained source pixels at row "+y);
            }
            Check(true,$"F06-19 native Done at {point}, 43200 source pixels exact at seam 148");
        }
        finally
        {
            ScrollToolbar.TestScrollPermission=null;
            if (bar?.IsVisible==true) bar.Close();
            second?.Dispose();
            beforeDenial?.Dispose();
            Console.WriteLine($"::notice title=Mac F06-19 preflight::length={session.Length} allowed={allowed} simulatedDenied={denied} reads={reads}");
        }
    }
}
internal static partial class MacPointer
{
    // Only the preparatory manual gesture goes through the global pointer.
    // All subsequent wheel gestures are generated by the production driver.
    internal static void ManualAutoProbeWheel(PixelPoint point,bool horizontal,int sign,Action guard)
    {
        var sample=CGEventCreate(0);
        if (sample==0) throw new IOException("Cannot inspect the manual wheel pointer");
        var location=CGEventGetLocation(sample);
        CFRelease(sample);
        if (location.X!=point.X || location.Y!=point.Y || sign is not (-1 or 1))
            throw new IOException("Manual wheel target changed");
        var evt=CGEventCreateScrollWheelEvent2(0,1,horizontal?2u:1u,horizontal?0:sign,horizontal?sign:0,0);
        if (evt==0) throw new IOException("Cannot create wheel");
        try
        {
            CGEventSetLocation(evt,location);
            CGEventSetFlags(evt,0);
            guard();
            if (InkCursor()!=point) throw new IOException("Manual wheel cursor moved");
            CGEventPost(0,evt);
        }
        finally { CFRelease(evt); }
    }

    internal static bool AutoFront(int pid)
    {
        var workspace=Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace"));
        var app=Send(workspace,sel_registerName("frontmostApplication"));
        return pid>0 && GetInteger(app,sel_registerName("processIdentifier"))==pid;
    }

    [DllImport(Obj, EntryPoint="objc_msgSend")]
    private static extern double AutoAlpha(nint obj,nint method);

    // Log only categories and coordinates, never titles, unrelated app names or window contents.
    internal static string AutoScrollLayers(PixelPoint point,int peer,uint number)
    {
        var hit=ScrollWindowAt(point);
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) return "no native windows";
        var rows=new List<string>();
        try
        {
            var alpha=Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CG),"kCGWindowAlpha"));
            var integer=sel_registerName("intValue");
            for (nint i=0;i<CFArrayGetCount(list) && rows.Count<6;i++)
            {
                var w=CFArrayGetValueAtIndex(list,i);
                var frame=CFDictionaryGetValue(w,WindowKeys.Frame);
                if (frame==0 || CGRectMakeWithDictionaryRepresentation(frame,out var r)==0 ||
                    point.X<r.Origin.X || point.X>=r.Origin.X+r.Size.X ||
                    point.Y<r.Origin.Y || point.Y>=r.Origin.Y+r.Size.Y) continue;
                int Value(nint key)=>GetInteger(CFDictionaryGetValue(w,key),integer);
                int pid=Value(WindowKeys.Owner),id=Value(WindowKeys.Number);
                var owner=CFDictionaryGetValue(w,BarWindowKeys.OwnerName);
                var name=Marshal.PtrToStringUTF8(Send(owner,sel_registerName("UTF8String")));
                string kind=pid==peer?"peer":pid==Environment.ProcessId?"self":name switch
                {
                    "WindowServer" or "Window Server"=>"server",
                    "Dock" or "SystemUIServer" or "screencapture" or "screencaptureui" or "ControlCenter"=>name,
                    _=>pid>0?"other":"no-pid"
                };
                var a=CFDictionaryGetValue(w,alpha);
                double opacity=a==0?-1:AutoAlpha(a,sel_registerName("doubleValue"));
                rows.Add($"{kind}#{id} level={Value(WindowKeys.Layer)} alpha={opacity:F3} " +
                    $"rect={r.Origin.X},{r.Origin.Y},{r.Size.X},{r.Size.Y}");
                if (pid==peer && id==number) break;
            }
        }
        finally { CFRelease(list); }
        return $"point={point} want={number} hit={hit} "+string.Join(" / ",rows);
    }
}
#endif
