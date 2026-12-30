#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckMacCues(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var rid=ProfileTestDesktop.RequireProfileDesktop();
        var directory=Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","parity",rid,"ink-mac-cues");
        var receiver=Path.Combine(directory,"receiver");
        bool child=Root==receiver;
        if (!OperatingSystem.IsMacOS() || rid!=Env("RID") || Env("FLYPIN_MAC_CUES")!="native" ||
            !child && Root!=directory || app.MainWindow!=this || IsVisible || !workbench || source!=null ||
            tray!=null || registered.Count!=0 || capturing || canReactivate ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","checks","bin","FlyPin.Save","release") ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            !MacPointer.MacCueAllowed() || MacPointer.ActiveDisplays() is not [var display] ||
            Screens.All is not [var screen] || screen.Bounds!=display || display.Position!=default ||
            screen.Scaling is not (1 or 2))
            throw new IOException("Hosted Mac cue test requires pre-existing screen and event posting access");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=timeout.Token;
        var target=new PixelRect(100,140,480,280);
        if (!screen.WorkingArea.Contains(target)) throw new IOException("Cue receiver outside usable desktop");
        int scale=(int)screen.Scaling;
        var pixels=new PixelRect(target.X*scale,target.Y*scale,target.Width*scale,target.Height*scale);
        var frame=new PixelSize(display.Width*scale,display.Height*scale);
        var at=new PixelPoint(target.X+180,target.Y+90);
        var ready=Path.Combine(receiver,"ready");
        var input=Path.Combine(receiver,"received");
        var done=Path.Combine(receiver,"done");
        async Task Until(Func<bool> condition,string stage)
        {
            File.AppendAllText(Path.Combine(Root,"steps.txt"),"Mac cues "+stage+"\n");
            while (!condition()) await Task.Delay(25,token);
        }
        if (child)
        {
            // A real foreground process other than the recorder is necessary.
            // Only confirm the fixed fixture inputs, never store typed text.
            var page=new Window { Title="FlyPin private cue source",WindowDecorations=WindowDecorations.None,
                WindowStartupLocation=WindowStartupLocation.Manual,Position=target.Position,CanResize=false,
                Width=target.Width,Height=target.Height,Background=Brush.Parse("#303030") };
            void Ack(string mark)=>File.AppendAllText(input,mark);
            page.AddHandler(InputElement.PointerPressedEvent,(_,e)=>{
                var p=e.GetCurrentPoint(page);
                if (page.IsActive && page.PointToScreen(p.Position)==at)
                    Ack(p.Properties.IsRightButtonPressed?"R":"L");
                e.Handled=true;
            },RoutingStrategies.Tunnel,true);
            page.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
                if (page.IsActive && e.Key is Key.A or Key.Space or Key.C or Key.Z or Key.Right) Ack("K");
                e.Handled=true;
            },RoutingStrategies.Tunnel,true);
            page.Show();
            try
            {
                page.Position=target.Position;
                page.Activate();
                await Until(()=>page.IsActive && MacPointer.MacPauseOwns(page,target),"active receiver");
                File.WriteAllText(input,"");
                File.WriteAllText(ready,MacPointer.CueNumber(page).ToString());
                while (!File.Exists(done)) await Task.Delay(30,token);
            }
            finally { page.Close(); }
            return;
        }

        bool keys=MacPointer.CanDisplayCommands();
        var options=new RecordingOptions(new(true,null,null,null,null,null),pixels,Root,false,false,true,false,false,null,[]);
        var overlay=new RecordingInkBoard(pixels.Width,pixels.Height,_=>{},target,1);
        Process? peer=null;
        try
        {
            options.Show();
            await Until(()=>options.IsActive && options.ClientSize.Width>0,"options");
            options.UpdateLayout();
            var toggle=options.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="inputCues");
            Check(!options.Clicks && toggle.IsEffectivelyEnabled && options.SupportsCommands==keys &&
                toggle.Content?.ToString()==(keys?"显示点击和快捷键提示":"显示点击提示"),
                $"F09-14 off by default, listen={keys}");
            var switchAt=toggle.PointToScreen(new Point(9,toggle.Bounds.Height/2));
            void GuardSwitch()
            {
                if (!toggle.IsEffectivelyVisible || !options.IsActive ||
                    !MacPointer.CueTarget(Environment.ProcessId,MacPointer.CueNumber(options),switchAt,null))
                    throw new IOException("Mac options switch no longer owns point");
            }
            MacPointer.InkMouse(5,switchAt,GuardSwitch);
            await Until(()=>toggle.IsPointerOver,"switch hover");
            MacPointer.InkMouse(1,switchAt,GuardSwitch);
            MacPointer.InkMouse(2,switchAt,GuardSwitch);
            await Until(()=>options.Clicks,"real switch click");
            options.Hide();
            var dotnet=Environment.ProcessPath ?? "";
            if (Path.GetFileName(dotnet)!="dotnet") throw new IOException("Expected isolated dotnet app");
            peer=Process.Start(new ProcessStartInfo(dotnet) { UseShellExecute=false,
                ArgumentList={Path.Combine(AppContext.BaseDirectory,"FlyPin.Save.dll"),receiver} })
                ?? throw new IOException("No independent cue receiver");
            await Until(()=>peer.HasExited || File.Exists(ready) && new FileInfo(ready).Length>0,"AppKit receiver");
            if (peer.HasExited || !int.TryParse(File.ReadAllText(ready),out var number) || number<=0)
            {
                var log=Path.Combine(receiver,"steps.txt");
                throw new IOException("Mac cue page unavailable, "+(File.Exists(log)?File.ReadLines(log).LastOrDefault():"not started"));
            }
            bool Front()=>!peer.HasExited && MacPointer.CueTarget(peer.Id,number,at,overlay);
            void Guard()
            {
                if (!Front()) throw new IOException("Mac test receiver lost foreground or point");
            }
            await Until(Front,"front window");
            using (var first=await DesktopCapture.Grab(target,true,token))
                Check(first?.Width==pixels.Width && first.Height==pixels.Height &&
                    first.GetPixel(180*scale,90*scale).Red is >=36 and <=64,"Private gray source");

            string? failure=null;
            var seen=new List<string>();
            void Report(PixelPoint? point,bool right,string? text)
            {
                if (!Front() || !overlay.ShowLiveCue(options,point,right,text)) failure="No safe live surface";
                seen.Add(text ?? (right?"right":"left")+"@"+point!.Value.X+","+point.Value.Y);
            }
            using var hints=new DesktopCapture.RecordingClicks(display,pixels,frame,
                (pt,right)=>Report(pt,right,null),label=>Report(null,false,label),e=>failure=e);
            async Task Verify(string name,params string[] expected)
            {
                await Task.Delay(100,token);
                Check(failure==null && Front() && seen.SequenceEqual(expected),
                    $"F09-14 {name} cues={string.Join('/',seen)} error={failure}");
                seen.Clear();
            }
            async Task Image(string what)
            {
                Guard();
                using var image=await DesktopCapture.Grab(target,true,token) ?? throw new IOException("No cue pixels");
                int count=0;
                for(int y=0;y<image.Height;y++)
                for(int x=0;x<image.Width;x++)
                {
                    if (what=="command" ? y<image.Height-42 || Math.Abs(x-image.Width/2)>90 :
                        Math.Abs(x-180*scale)>18 || Math.Abs(y-90*scale)>18) continue;
                    var c=image.GetPixel(x,y);
                    if (what=="command" ? c.Red>202 && c.Green>202 && c.Blue>202 : what=="right" ?
                        c.Red>200 && c.Green>155 && c.Blue<70 : c.Green>184 && c.Red<165 && c.Blue>135) count++;
                }
                Check(count>=(what=="command"?15:64) && Front(),$"F09-14 {what} pixels={count}");
            }
            async Task Click(bool secondary)
            {
                string before=File.ReadAllText(input);
                MacPointer.InkMouse(5,at,Guard);
                await Until(()=>MacPointer.CurrentMousePoint()==at,"mouse movement");
                MacPointer.CueMouse(secondary,true,at,Guard);
                try { await Task.Delay(125,token); }
                finally { MacPointer.CueMouse(secondary,false,at,Guard); }
                Check(File.ReadAllText(input)==before+(secondary?"R":"L"),"Click reached controlled page");
            }
            async Task Key(ushort key,bool command=false,bool shift=false,bool resume=false)
            {
                int before=File.ReadAllText(input).Length;
                if (command) MacPointer.CueKey(55,true,Guard);
                try
                {
                    if (shift) MacPointer.CueKey(56,true,Guard);
                    try
                    {
                        MacPointer.CueKey(key,true,Guard);
                        try
                        {
                            await Task.Delay(110,token);
                            if (resume) { hints.Start(target); await Task.Delay(110,token); }
                        }
                        finally { MacPointer.CueKey(key,false,Guard); }
                    }
                    finally { if (shift) MacPointer.CueKey(56,false,Guard); }
                }
                finally { if (command) MacPointer.CueKey(55,false,Guard); }
                await Task.Delay(85,token);
                Check(File.ReadAllText(input).Length==before+1,"Expected one keyboard action on private page");
            }
            hints.Start(keys?target:null);
            if (keys)
            {
                await Key(0); await Key(49);
                await Verify("ordinary text and space excluded");
            }
            foreach (bool right in new[]{false,true})
            {
                string side=right?"right":"left";
                await Click(right);
                await Verify("click",side+"@"+180*scale+","+90*scale);
                await Image(side);
                await Until(()=>!overlay.IsVisible,"expire click");
            }
            if (keys)
            {
                await Key(8,command:true);
                await Verify("shortcut","Cmd + C");
                await Image("command");
                await Key(6,true,true); await Key(124);
                await Verify("combined and navigation","Cmd + Shift + Z","Right");
            }
            else Console.WriteLine("::warning title=Mac input permission::F09-14 listen preflight denied, keyboard unverified");
            await Click(false);
            await Verify("before pause","left@"+180*scale+","+90*scale);
            hints.Stop();
            overlay.ClearLiveCues();
            Check(!overlay.IsVisible,"F09-14 pause clears surface");
            await Click(true);
            if (keys) await Key(8,true);
            await Verify("no hints while paused");
            if (keys)
            {
                await Key(124,resume:true);
                await Verify("held at resume");
                await Key(8,true);
                await Verify("resumed","Cmd + C");
            }
            else
            {
                hints.Start(null);
                await Click(false);
                await Verify("resumed click only","left@"+180*scale+","+90*scale);
            }
            hints.Stop();
            overlay.ClearLiveCues();
            Check(!overlay.IsVisible && Front(),"F09-14 stopped and foreground retained");
        }
        finally
        {
            overlay.ReleaseOverlay();
            options.Close();
            if (peer!=null)
            {
                if (Directory.Exists(receiver)) File.WriteAllText(done,"done");
                try { await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { peer.Kill(); await peer.WaitForExitAsync(); }
                peer.Dispose();
            }
        }
    }
}

internal static partial class MacPointer
{
    internal static bool MacCueAllowed()=>MacPauseAllowed() && geteuid()!=0 &&
        CGPreflightPostEventAccess()!=0 && CanReadControls();
    internal static int CueNumber(Window host)=>(int)SnapWindowNumber(NativeWindow(host));
    internal static bool CueTarget(int pid,int number,PixelPoint at,Window? overlay)
    {
        var front=Send(Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace")),
            sel_registerName("frontmostApplication"));
        if (!MacCueAllowed() || number<=0 || GetInteger(front,sel_registerName("processIdentifier"))!=pid ||
            ActiveDisplays() is not [var screen] || !screen.Contains(at) ||
            !VisibleWindows().TryGetValue((uint)number,out var owner) || owner.Pid!=pid) return false;
        var hit=ScrollWindowAt(at);
        if (hit==number) return true;
        return overlay is { IsVisible:true,IsHitTestVisible:false } && hit==CueNumber(overlay) &&
            InkFlag(NativeWindow(overlay),sel_registerName("ignoresMouseEvents"))!=0 &&
            AtPoint(objc_getClass("NSWindow"),sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"),
                new Pair { X=at.X,Y=screen.Height-at.Y },hit)==number;
    }
    internal static void CueMouse(bool right,bool down,PixelPoint at,Action guard)
    {
        uint kind=right ? down ? 3u : 4u : down ? 1u : 2u;
        var evt=CGEventCreateMouseEvent(0,kind,new Pair { X=at.X,Y=at.Y },right?1u:0u);
        if (evt==0) throw new IOException("No click event");
        try { CGEventSetFlags(evt,0); CGEventSetIntegerValueField(evt,1,1); guard(); CGEventPost(0,evt); }
        finally { CFRelease(evt); }
    }
    internal static void CueKey(ushort code,bool down,Action guard)
    {
        if (!CanDisplayCommands() || code is not (0 or 49 or 8 or 6 or 124 or 55 or 56))
            throw new IOException("No pre-existing command permission or unsupported input");
        var evt=CGEventCreateKeyboardEvent(0,code,down?(byte)1:(byte)0);
        if (evt==0) throw new IOException("No test key event");
        try { guard(); CGEventPost(0,evt); }
        finally { CFRelease(evt); }
    }
}
#endif
