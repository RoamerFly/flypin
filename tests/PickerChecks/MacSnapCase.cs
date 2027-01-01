#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal static class MacSnapCase
{
    internal static int Worker()
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_INCREMENT")!="mac-snap")
            return DesktopCapture.RunControlWorker();
        if (Environment.GetEnvironmentVariable("FLYPIN_MAC_SNAP_BLOCKED") is string marker)
            File.WriteAllText(marker,"started");
        int code;
        if (Environment.GetEnvironmentVariable("FLYPIN_MAC_SNAP_SIMULATE_DENIAL")=="1")
        {
            Console.OpenStandardInput().CopyTo(Stream.Null);
            code=MacPointer.AxDeniedExit;
        }
        else code=DesktopCapture.RunControlWorker();
        Console.Error.WriteLine($"::notice title=mac-snap worker::exit={code}");
        return code;
    }

    internal sealed class Peer : IDisposable
    {
        private readonly Process process;
        internal SnapWindow Window;
        internal PixelRect Row;
        internal Peer(string exe,int x)
        {
            process=Process.Start(new ProcessStartInfo(exe) {
                ArgumentList={x.ToString()},UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true
            }) ?? throw new IOException("AppKit fixture did not start");
        }
        internal async Task Start(CancellationToken token)
        {
            var line=await process.StandardOutput.ReadLineAsync(token);
            if (line?.Split(' ').Select(int.Parse).ToArray() is not [var id,var x,var y,var w,var h,var a,var b,var c,var d])
                throw new IOException("Missing AppKit frame");
            Window=new(id,(uint)process.Id,new(x,y,w,h));
            Row=new(a,b,c,d);
            bool Registered()
            {
                var boxes=new Dictionary<int,SnapWindow>();
                MacPointer.WindowBoxes(boxes);
                return boxes.Values.Contains(Window);
            }
            // orderFrontRegardless can precede the WindowServer registration.
            await InkUndoCase.Until(Registered,$"Quartz did not register AppKit {Window}",token);
            Check(Window.Bounds.Contains(Row) && c>100 && d>10,
                $"AppKit list {Window.Bounds} second row {Row} verified against Quartz");
        }
        internal async Task Gate(char command,CancellationToken token)
        {
            process.StandardInput.Write(command);
            process.StandardInput.Flush();
            if (await process.StandardOutput.ReadLineAsync(token)!=(command=='b'?"blocked":"ready"))
                throw new IOException("AppKit fixture gate failed");
        }
        public void Dispose()
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(600)) process.Kill();
            process.Dispose();
        }
    }

    internal static async Task Run(IClassicDesktopStyleApplicationLifetime app)
    {
        string? route=Environment.GetEnvironmentVariable("FLYPIN_MAC_SNAP_ROUTE");
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            route is not ("timeout" or "move" or "cancel" or "denied") ||
            Environment.GetEnvironmentVariable("FLYPIN_MAC_SNAP_PEER") is not string exe ||
            !MacPointer.CanReadControls() || app.Windows.Any(w=>w.IsVisible) ||
            MacPointer.ActiveDisplays() is not [var screen] || screen.Position!=default)
            throw new IOException("Expected isolated single-display macOS runner with AX and AppKit fixture");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(23));
        using var slow=new Peer(exe,70);
        await slow.Start(deadline.Token);
        using var fast=route=="move" ? new Peer(exe,510) : null;
        if (fast!=null) await fast.Start(deadline.Token);
        // Establish that this process can see the list before stalling it. This
        // direct probe is never supplied to the picker or its cache.
        var baseline=await DesktopCapture.ProbeControls(slow.Window,deadline.Token,4000);
        Console.WriteLine($"::notice title=Mac snap baseline::{route} expected={slow.Row} denied={baseline.Denied} "+
            $"rows={string.Join(" / ",baseline.Boxes.Take(8))}");
        await RegionPicker.MacSnapRoute(app,route,screen,slow,fast,deadline.Token);
    }
}

internal sealed partial class SnapTargets
{
    internal bool MacSnapTimeout=>timedOutRoot==0;
    internal bool MacSnapDenied=>deniedRoot==0;
    internal bool MacSnapBusy=>pending!=null;
    internal bool MacSnapCache(int index)=>controls.ContainsKey(index);
    internal CancellationToken MacSnapToken=>pending?.Token ?? throw new IOException("Missing AX request");
    internal string MacSnapState=>$"timeout={timedOutRoot} denied={deniedRoot} pending={pendingRoot} cache={string.Join(',',controls.Keys)} "+
        string.Join(" ",controls.SelectMany(c=>c.Value).Take(10));
}

internal sealed partial class RegionPicker
{
    internal static async Task MacSnapRoute(IClassicDesktopStyleApplicationLifetime app,string route,PixelRect area,
        MacSnapCase.Peer slow,MacSnapCase.Peer? fast,CancellationToken token)
    {
        var windows=new Dictionary<int,SnapWindow> { [0]=slow.Window };
        if (fast!=null) windows[1]=fast.Window;
        var scene=new SnapTargets(windows.Values.Select(w=>new SnapBox(-1,w.Bounds)),area,area.Size,true,windows);
        // Deliberately flat pixels. A row-sized hit must come from the native worker.
        using var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        frame.Erase(SKColors.Teal);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        int delivered=0;
        var selection=Select(frame,area,revoked:lifetime.Token,action:_=>delivered++);
        Window? Host()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        var marker=Path.Combine(Root,"worker-started");
        try
        {
            await InkUndoCase.Until(()=>Host()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,
                "Mac selector missing",token);
            var host=Host()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            var root=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing overlay");
            using var pointer=new Pointer(716,PointerType.Mouse,true);
            Point At(PixelRect row)
            {
                var r=picker.ContentRect();
                return picker.TranslatePoint(new Point(r.X+(row.X+16)*r.Width/area.Width,
                    r.Y+(row.Y+row.Height/2)*r.Height/area.Height),root) ?? throw new IOException("Detached picker");
            }
            void Move(PixelRect row)=>picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,root,
                At(row),1,new(0,PointerUpdateKind.Other),0));
            async Task NativeMove(PixelRect row)
            {
                var at=new PixelPoint(row.X+16,row.Y+row.Height/2);
                bool Owned()=>host.IsVisible && MacPointer.CueNumber(host)>0 &&
                    MacPointer.ScrollWindowAt(at)==MacPointer.CueNumber(host);
                await InkUndoCase.Until(Owned,"Picker does not own the mouse target",token);
                MacPointer.InkMouse(5,at,()=>{
                    if (!Owned()) throw new IOException("Selector lost mouse target");
                });
                await InkUndoCase.Until(()=>MacPointer.InkCursor()==at && picker.hasPointer &&
                    row.Contains(picker.Pixel(picker.cursor)),"Selector did not receive the native mouse movement",token);
            }
            // The initial AppKit enter/move can follow the first layout pass.
            // Align the physical pointer before installing the test scene so
            // later native events cannot move back to an unrelated location.
            await NativeMove(slow.Row);
            await Task.Delay(180,token);
            if (route=="denied") Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_SIMULATE_DENIAL","1");
            else await slow.Gate('b',token);
            Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_BLOCKED",marker);
            picker.targets=scene;
            Move(slow.Row);
            var query=scene.MacSnapToken;
            await InkUndoCase.Until(()=>File.Exists(marker),"AX worker never started",token);
            Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_BLOCKED",null);
            Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_SIMULATE_DENIAL",null);
            if (route is "timeout" or "denied")
            {
                await InkUndoCase.Until(()=>!scene.MacSnapBusy,"AX worker did not stop",token);
                Console.WriteLine($"::notice title=Mac snap return::{route} canceled={query.IsCancellationRequested} "+
                    $"ptr={MacPointer.InkCursor()} cursor={picker.Pixel(picker.cursor)} hover={picker.hover} {scene.MacSnapState}");
                Move(slow.Row);
                Check(!scene.MacSnapBusy && !scene.MacSnapCache(0) && picker.hover==slow.Window.Bounds &&
                    (route=="timeout" ? scene.MacSnapTimeout && picker.hoverMode=="元素吸附" :
                    scene.MacSnapDenied && picker.hoverMode=="此窗口限制控件访问，使用窗口和图像边缘"),
                    $"F01-38 {route} (denial simulated only in denied route) no retry or empty cache, {picker.hoverMode}");
                if (route=="timeout") await slow.Gate('r',token);
                InkUndoCase.KeyPress(host,Key.F2);
                Check(!scene.Elements && picker.hover==slow.Window.Bounds && picker.hoverMode=="整窗",
                    "F2 switches to whole window");
                InkUndoCase.KeyPress(host,Key.F2);
            }
            else
            {
                Check(scene.MacSnapBusy && picker.hover==slow.Window.Bounds,"AX worker started against blocked AppKit");
                if (fast!=null)
                {
                    await NativeMove(fast.Row);
                    Check(query.IsCancellationRequested && picker.hover==fast.Window.Bounds,"New window supersedes blocked worker");
                    await slow.Gate('r',token);
                }
            }
            if (route!="cancel")
            {
                var expected=(fast??slow).Row;
                await InkUndoCase.Until(()=>picker.hover==expected,"AX did not highlight the expected row "+expected,token);
                await Task.Delay(200,token);
                Check(scene.Elements && scene.MacSnapCache(fast==null?0:1) && picker.hover==expected &&
                    (fast==null || !scene.MacSnapCache(0)),"Recovered native row, no stale results");
                var point=At(expected);
                picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,root,point,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,root,point,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                Check(picker.recalled==expected && picker.snapHit?.Box==expected,"Click matches highlighted AppKit row");
            }
            InkUndoCase.KeyPress(host,Key.Escape);
            Check(await selection.WaitAsync(token)==null && !host.IsVisible && !scene.MacSnapBusy && delivered==0 &&
                (route!="cancel" || query.IsCancellationRequested && !scene.MacSnapCache(0)),
                $"F01-38 {route} Escape cancels without delivery");
            Console.WriteLine($"::notice title=Mac snap::{route} row={(fast??slow).Row} {scene.MacSnapState}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_BLOCKED",null);
            Environment.SetEnvironmentVariable("FLYPIN_MAC_SNAP_SIMULATE_DENIAL",null);
            Console.Error.WriteLine($"::notice title=Mac snap diagnostics::{route} {scene.MacSnapState}");
            lifetime.Cancel();
            await selection.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}
#endif
