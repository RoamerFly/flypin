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
    internal static int RunWinSnapLatencyWorker()
    {
        ProfileTestDesktop.Require();
        return DesktopCapture.RunControlWorker();
    }

    internal async Task CheckWinSnapLatency(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] groups=["timeout","move","cancel"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_WIN_SNAP_LATENCY")?.Split(',',StringSplitOptions.TrimEntries) ?? groups;
        if (runs.Except(groups).Any() || runs.Distinct().Count()!=runs.Length || app.MainWindow!=this ||
            app.Windows.Any(w=>w.IsVisible) || !workbench || canReactivate || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || ForegroundFullscreen.TestForegroundSource!=null)
            throw new IOException("Private Windows selector and empty profile required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        ForegroundFullscreen.TestForegroundSource=()=>0;
        try
        {
            foreach (string id in runs)
            {
                using var release=new ManualResetEventSlim();
                using var stop=new ManualResetEventSlim();
                var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var ready=new TaskCompletionSource<LatencyList>(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread=Task.Factory.StartNew(() =>
                {
                    try
                    {
                        ProfileTestDesktop.Require();
                        using var list=new LatencyList(64);
                        list.Pump(ready,blocked,release,stop);
                    }
                    catch (Exception ex) { ready.TrySetException(ex); throw; }
                },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                try
                {
                    var slow=await ready.Task.WaitAsync(deadline.Token);
                    using var fast=id=="move" ? new LatencyList(448) : null;
                    await RegionPicker.WinSnapRoute(app,id,slow,fast,blocked.Task,release,deadline.Token);
                }
                finally
                {
                    release.Set();
                    stop.Set();
                    await thread.WaitAsync(TimeSpan.FromSeconds(2));
                }
            }
        }
        finally { ForegroundFullscreen.TestForegroundSource=null; }
    }

    // Only these two native lists are ever offered to the production worker.
    // The first deliberately stalls its accessibility response, not the UI thread.
    internal sealed class LatencyList : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Box { public int Left,Top,Right,Bottom; }
        private delegate nint Subclass(nint window,uint message,nint w,nint l,nuint id,nuint data);
        [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern nint CreateWindowExW(uint extended,string name,string text,uint style,
            int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
        [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern nint SendMessageW(nint hwnd,uint msg,nint index,string value);
        [DllImport("user32",ExactSpelling=true)]
        private static extern nint SendMessageW(nint hwnd,uint msg,nint index,out Box value);
        [DllImport("user32")] private static extern bool DestroyWindow(nint hwnd);
        [DllImport("user32",ExactSpelling=true)] private static extern bool PeekMessageW(nint msg,nint hwnd,uint first,uint last,uint remove);
        [DllImport("user32",ExactSpelling=true)] private static extern nint DispatchMessageW(nint msg);
        [DllImport("comctl32",ExactSpelling=true)] private static extern bool SetWindowSubclass(nint hwnd,Subclass callback,nuint id,nuint data);
        [DllImport("comctl32",ExactSpelling=true)] private static extern bool RemoveWindowSubclass(nint hwnd,Subclass callback,nuint id);
        [DllImport("comctl32",ExactSpelling=true)] private static extern nint DefSubclassProc(nint hwnd,uint message,nint w,nint l);

        internal readonly SnapWindow Window;
        internal readonly PixelRect Row;

        internal LatencyList(int x)
        {
            var handle=CreateWindowExW(0x08000080,"LISTBOX","",0x90000140,x,80,300,140,0,0,0,0);
            if (handle==0) throw new IOException("Native list creation failed");
            Window=new(handle,(uint)Environment.ProcessId,new(x,80,300,140));
            try
            {
                foreach (string name in new[]{"甲","乙","丙"})
                    if (SendMessageW(handle,0x180,0,name)<0) throw new IOException("Native list item failed");
                if (SendMessageW(handle,0x198,1,out Box row)<0) throw new IOException("No native row bounds");
                Row=new(x+row.Left,80+row.Top,row.Right-row.Left,row.Bottom-row.Top);
            }
            catch { Dispose(); throw; }
        }

        internal void Pump(TaskCompletionSource<LatencyList> ready,TaskCompletionSource blocked,
            ManualResetEventSlim release,ManualResetEventSlim stop)
        {
            Subclass delay=(hwnd,message,w,l,_,_) =>
            {
                if (message==0x003D && !release.IsSet) // WM_GETOBJECT
                {
                    blocked.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(5));
                }
                return DefSubclassProc(hwnd,message,w,l);
            };
            if (!SetWindowSubclass(Window.Handle,delay,1,0)) throw new IOException("Cannot stall isolated provider");
            var msg=Marshal.AllocHGlobal(64);
            try
            {
                ready.SetResult(this);
                while (!stop.Wait(4))
                    if (PeekMessageW(msg,Window.Handle,0,0,1)) DispatchMessageW(msg);
            }
            finally
            {
                Marshal.FreeHGlobal(msg);
                RemoveWindowSubclass(Window.Handle,delay,1);
                GC.KeepAlive(delay);
            }
        }

        public void Dispose()=>DestroyWindow(Window.Handle);
    }
}

internal sealed partial class SnapTargets
{
    internal CancellationToken? LatencyQuery=>pending?.Token;
    internal bool LatencyCached(int index)=>controls.ContainsKey(index);
}

internal sealed partial class RegionPicker
{
    internal static async Task WinSnapRoute(IClassicDesktopStyleApplicationLifetime app,string id,
        SaveWindow.LatencyList slow,SaveWindow.LatencyList? fast,Task blocked,ManualResetEventSlim release,CancellationToken token)
    {
        var area=new PixelRect(0,0,1024,640);
        var windows=new Dictionary<int,SnapWindow> { [0]=slow.Window };
        if (fast!=null) windows[1]=fast.Window;
        var scene=new SnapTargets(windows.Values.Select(window=>new SnapBox(-1,window.Bounds)),area,area.Size,true,windows);
        using var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        frame.Erase(SKColors.Teal);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        int delivered=0;
        var selection=Select(frame,area,revoked:lifetime.Token,action:_=>delivered++);
        Window? Host()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        try
        {
            await InkUndoCase.Until(()=>Host()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,
                id+" selector missing",token);
            var host=Host()!;
            var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
            picker.targets=scene;
            var root=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing overlay");
            using var pointer=new Pointer(714,PointerType.Mouse,true);
            Point At(PixelRect row)
            {
                var r=picker.ContentRect();
                return picker.TranslatePoint(new Point(r.X+(row.X+16)*r.Width/area.Width,
                    r.Y+(row.Y+row.Height/2)*r.Height/area.Height),root) ?? throw new IOException("Detached picker");
            }
            void Move(PixelRect row)=>picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,root,
                At(row),1,new(0,PointerUpdateKind.Other),0));
            void Click(PixelRect row,PixelRect expected)
            {
                var point=At(row);
                picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,root,point,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,root,point,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                Check(picker.recalled==expected && picker.snapHit?.Box==expected && host.IsVisible && delivered==0,
                    $"F01-06 {id} click staged {picker.recalled}, expected highlighted {expected}");
            }
            Move(slow.Row);
            await blocked.WaitAsync(TimeSpan.FromSeconds(3),token);
            var query=scene.LatencyQuery ?? throw new IOException("No pending WM_GETOBJECT query");
            Check(!query.IsCancellationRequested && picker.hover==slow.Window.Bounds && !scene.LatencyCached(0),
                $"F01-38 {id} live worker blocked in WM_GETOBJECT, native fallback {picker.hover}");
            if (id=="timeout")
            {
                await InkUndoCase.Until(()=>scene.LatencyQuery==null,"provider deadline did not expire",token);
                Move(slow.Row);
                Check(!query.IsCancellationRequested && !scene.LatencyCached(0) && scene.LatencyQuery==null &&
                    picker.hover==slow.Window.Bounds,"F01-38 timeout retains native hit, no empty cache or repeated worker");
                release.Set();
                InkUndoCase.KeyPress(host,Key.F2);
                Check(!scene.Elements && scene.LatencyQuery==null && picker.hover==slow.Window.Bounds,
                    "F01-38 F2 switches timed-out provider to window mode");
                InkUndoCase.KeyPress(host,Key.F2);
                await InkUndoCase.Until(()=>picker.hover==slow.Row,"F2 did not retry recovered provider",token);
                Check(scene.Elements && scene.LatencyCached(0),"F01-38 F2 recovered same control without recapture");
                Click(slow.Row,slow.Row);
            }
            else if (fast!=null)
            {
                Move(fast.Row);
                Check(query.IsCancellationRequested && picker.hover==fast.Window.Bounds && scene.LatencyQuery!=null,
                    "F01-38 crossing windows supersedes an in-flight worker immediately");
                release.Set();
                await InkUndoCase.Until(()=>picker.hover==fast.Row,"second item was not highlighted",token);
                var blank=new PixelRect(fast.Window.Bounds.X,fast.Window.Bounds.Bottom-20,300,18);
                Move(fast.Row); Move(blank); Move(fast.Row); Move(blank);
                Check(!scene.LatencyCached(0) && scene.LatencyCached(1) && picker.hover==fast.Window.Bounds,
                    "F01-38 no stale hit after late response, F01-06 list whitespace highlights only its window");
                Click(blank,fast.Window.Bounds);
            }
            InkUndoCase.KeyPress(host,Key.Escape);
            Check(await selection.WaitAsync(token)==null && !host.IsVisible && scene.LatencyQuery==null && delivered==0 &&
                (id!="cancel" || query.IsCancellationRequested && !release.IsSet && !scene.LatencyCached(0)),
                $"F01-38 {id} Escape cancels without publishing or retaining an active query");
        }
        finally
        {
            release.Set();
            lifetime.Cancel();
            await selection.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}
#endif
