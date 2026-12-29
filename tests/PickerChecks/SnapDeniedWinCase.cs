#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal const string SnapReplyVariable="FLYPIN_PRIVATE_SNAP_REPLY";

    // Only the private test entry point dispatches this worker. It consumes the
    // real binary request but never opens the target or changes permissions.
    internal static int RunSnapDeniedWorker()
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            Environment.GetEnvironmentVariable("FLYPIN_SNAP_DENIED_WIN")!="denied") return 2;
        var args=Environment.GetEnvironmentVariable(SnapReplyVariable)?.Split('|');
        if (args is not { Length:9 } || !args[0].StartsWith(@"Local\FlyPinSnap-",StringComparison.Ordinal)) return 2;
        using var input=new BinaryReader(Console.OpenStandardInput());
        if (input.ReadInt64()!=long.Parse(args[2]) || input.ReadUInt32()!=uint.Parse(args[3])) return 3;
        using var received=EventWaitHandle.OpenExisting(args[0]);
        received.Set();
        if (args[1]=="slow") { Thread.Sleep(3000); return 4; }
        if (args[1]=="empty") return 0;
        if (args[1] is "whole" or "backup")
        {
            using var output=new BinaryWriter(Console.OpenStandardOutput());
            for (int i=4;i<=7;i++) output.Write(int.Parse(args[i]));
        }
        return DesktopCapture.SyntheticControlRefusal(args[8]=="COM");
    }

    internal async Task CheckSnapDeniedWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("FLYPIN_SNAP_DENIED_WIN")!="denied" ||
            Environment.GetEnvironmentVariable(SnapReplyVariable)!=null || app.MainWindow!=this || !workbench ||
            canReactivate || tray!=null || registered.Count!=0 || app.Windows.Any(w=>w.IsVisible) ||
            ForegroundFullscreen.TestForegroundSource!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires fresh private Windows selector and isolated reply worker");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var first=new LatencyList(64);
        using var second=new LatencyList(448);
        using var third=new LatencyList(832);
        string name=@"Local\FlyPinSnap-"+Guid.NewGuid().ToString("N");
        using var received=new EventWaitHandle(false,EventResetMode.ManualReset,name,out bool created);
        if (!created) throw new IOException("Expected a private acknowledgement event");
        ForegroundFullscreen.TestForegroundSource=()=>0;
        try
        {
            await RegionPicker.SnapDeniedRoute(app,[first,second,third],name,received,limit.Token);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SnapReplyVariable,null);
            ForegroundFullscreen.TestForegroundSource=null;
        }
    }
}

internal static partial class DesktopCapture
{
    internal static int SyntheticControlRefusal(bool com)
    {
        Exception error=com ? new COMException("Synthetic provider refusal",unchecked((int)0x80070005))
            : new UnauthorizedAccessException("Synthetic provider refusal");
        return ControlReadDenied(error) && !ControlReadDenied(new COMException("Stale element",unchecked((int)0x80040201)))
            ? RestrictedControlsExit : 4;
    }
}

internal sealed partial class SnapTargets
{
    internal bool SnapTimedOut(int index)=>timedOutRoot==index;
}

internal sealed partial class RegionPicker
{
    internal static async Task SnapDeniedRoute(IClassicDesktopStyleApplicationLifetime app,
        SaveWindow.LatencyList[] lists,string eventName,EventWaitHandle received,CancellationToken token)
    {
        const string notice="此窗口限制控件访问，使用窗口和图像边缘";
        var area=new PixelRect(0,0,1200,640);
        var scene=new SnapTargets(lists.Select(item=>new SnapBox(-1,item.Window.Bounds)),area,area.Size,true,
            Enumerable.Range(0,lists.Length).ToDictionary(i=>i,i=>lists[i].Window));
        using var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        frame.Erase(SKColors.Teal);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        int delivered=0;
        var selection=Select(frame,area,revoked:lifetime.Token,action:_=>delivered++);
        Window? Host()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        try
        {
            await InkUndoCase.Until(()=>Host()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,
                "No private selector for denied control access",token);
            var host=Host()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            picker.targets=scene;
            var root=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing picker root");
            using var pointer=new Pointer(725,PointerType.Mouse,true);
            void Move(int index)
            {
                var row=lists[index].Row;
                var r=picker.ContentRect();
                var point=picker.TranslatePoint(new Point(r.X+(row.X+16)*r.Width/area.Width,
                    r.Y+(row.Y+row.Height/2)*r.Height/area.Height),root) ?? throw new IOException("Detached picker");
                picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,root,
                    point,1,new(0,PointerUpdateKind.Other),0));
            }
            async Task Reply(int index,string state,bool f2=false)
            {
                received.Reset();
                var target=lists[index].Window;
                var box=state=="backup" ? lists[index].Row : target.Bounds;
                Environment.SetEnvironmentVariable(SaveWindow.SnapReplyVariable,
                    $"{eventName}|{state}|{(long)target.Handle}|{target.ProcessId}|{box.X}|{box.Y}|{box.Width}|{box.Height}|"+
                    (state=="whole" ? "managed" : "COM"));
                if (f2) InkUndoCase.KeyPress(host,Key.F2);
                else Move(index);
                Check(scene.Mode=="元素吸附" && scene.LatencyQuery!=null && picker.hover==target.Bounds,
                    $"F01-06 {state} pending on private window {index}, prior notice cleared immediately");
                await InkUndoCase.Until(()=>scene.LatencyQuery==null,"Unfinished synthetic "+state,token);
                if (!received.WaitOne(0)) throw new IOException("Worker did not receive "+state);
            }

            await Reply(0,"denied");
            Move(0);
            Check(scene.Mode==notice && picker.hoverMode==notice && picker.hover==lists[0].Window.Bounds &&
                !scene.LatencyCached(0) && scene.LatencyQuery==null,
                "F01-06 explicit synthetic E_ACCESSDENIED refreshes unchanged native box hint, no repeated query");
            await Reply(1,"empty");
            Check(scene.Mode=="元素吸附" && picker.hoverMode==scene.Mode && scene.LatencyCached(1) &&
                picker.hover==lists[1].Window.Bounds,"F01-06 ordinary empty tree on another window shows no restriction");
            await Reply(0,"whole");
            Check(scene.Mode==notice && picker.hoverMode==notice && !scene.LatencyCached(0) &&
                picker.hover==lists[0].Window.Bounds,"F01-06 managed access denial with only the window itself remains restricted");
            InkUndoCase.KeyPress(host,Key.F2);
            Check(!scene.Elements && scene.Mode=="整窗" && picker.hoverMode==scene.Mode && scene.LatencyQuery==null,
                "F01-06 F2 clears the current restriction in window mode");
            await Reply(0,"backup",f2:true);
            Check(scene.Elements && scene.Mode=="元素吸附" && picker.hoverMode==scene.Mode && scene.LatencyCached(0) &&
                picker.hover==lists[0].Row,"F01-06 F2 retries, usable fallback row suppresses a provider refusal");
            await Reply(2,"slow");
            Check(scene.SnapTimedOut(2) && !scene.LatencyCached(2) && scene.Mode=="元素吸附" &&
                picker.hoverMode==scene.Mode && picker.hover==lists[2].Window.Bounds,
                "F01-06 worker deadline does not imply access denial");
            Move(0);
            Check(scene.LatencyQuery==null && picker.hover==lists[0].Row && scene.Mode=="元素吸附",
                "F01-06 returning to a working window restores the earlier row immediately");
            InkUndoCase.KeyPress(host,Key.Escape);
            Check(await selection.WaitAsync(token)==null && delivered==0 && !host.IsVisible,
                "F01-06 private selector closed without delivery");
        }
        finally
        {
            lifetime.Cancel();
            await selection.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}
#endif
