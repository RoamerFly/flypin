#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    [DllImport("user32.dll",EntryPoint="GetWindowThreadProcessId")]
    private static extern uint AutoTargetThread(nint handle,out uint pid);

    // The production driver rejects its own process. A second instance of the
    // test assembly is the only permitted receiver on this non-input desktop.
    private async Task AutoTargetFixture(string desktop)
    {
        if (!OperatingSystem.IsWindows() || Path.GetFileName(Root)!="auto-target" ||
            Environment.GetEnvironmentVariable("FLYPIN_AUTO_FIXTURE_DESKTOP")!=desktop)
            throw new IOException("Unexpected wheel receiver desktop");
        var screen=Screens.Primary!;
        var area=screen.WorkingArea;
        var viewer=new ScrollViewer {
            Content=new Border {Width=2400,Height=2400,Background=Brushes.Azure},
            HorizontalScrollBarVisibility=ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility=ScrollBarVisibility.Visible };
        var window=new Window { Title="FlyPin · 私有滚动目标", ShowInTaskbar=false,
            WindowDecorations=WindowDecorations.None,WindowStartupLocation=WindowStartupLocation.Manual,
            Position=new PixelPoint(area.X+(area.Width-480)/2,area.Y+(area.Height-340)/2),
            Width=480/screen.Scaling,Height=340/screen.Scaling,Content=viewer };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        int count=0;
        void Publish(string name,string data)
        {
            string path=Path.Combine(Root,name);
            File.WriteAllText(path+".tmp",data);
            File.Move(path+".tmp",path);
        }
        nint Receive(nint hwnd,uint message,nint w,nint l,ref bool handled)
        {
            if (message is not (0x020A or 0x020E)) return 0;
            int x=unchecked((short)(long)l),y=unchecked((short)((long)l>>16));
            int delta=unchecked((short)((long)w>>16));
            string row=$"{hwnd} {message:X} {delta} {x} {y}";
            Publish("wheel-"+(++count),row);
            if (File.Exists(Path.Combine(Root,"stall")))
            {
                // Longer than the 150 ms production timeout. No external
                // window is contacted and this thread always resumes itself.
                Thread.Sleep(420);
                Publish("returned-"+count,row);
            }
            return 0; // Let the native ScrollViewer process the actual message.
        }
        try
        {
            window.Show();
            await InkUndoCase.Until(()=>viewer.Viewport.Width>0 && viewer.Extent.Width>viewer.Viewport.Width,
                "fixture layout",timeout.Token);
            // Both old directions under test now point at document edges.
            viewer.Offset=new Vector(viewer.Extent.Width-viewer.Viewport.Width,0);
            await InkUndoCase.Until(()=>viewer.Offset.X>0,"horizontal endpoint",timeout.Token);
            Win32Properties.AddWndProcHookCallback(window,Receive);
            Publish("ready",RegionPicker.ReleaseHandle(window).ToString());
            while (!File.Exists(Path.Combine(Root,"end"))) await Task.Delay(16,timeout.Token);
            Check(count>0,"F06-07 receiver handled "+count+" directed wheel messages");
        }
        finally
        {
            Win32Properties.RemoveWndProcHookCallback(window,Receive);
            window.Close();
        }
    }

    internal async Task CheckScrollAutoWin(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop=ProfileTestDesktop.Require();
        if (app.MainWindow!=this || IsVisible || !workbench || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || scrollController!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Private detached scroll test required");
        string[] all=["vertical","horizontal","blocked"];
        var ids=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_AUTO_WIN")?.Split(',',StringSplitOptions.TrimEntries) ?? all;
        if (ids is ["fixture"]) { await AutoTargetFixture(desktop); return; }
        if (ids.Except(all).Any() || ids.Distinct().Count()!=ids.Length)
            throw new IOException("Expected vertical,horizontal,blocked");
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=timeout.Token;
        var folder=Path.Combine(Root,"auto-target");
        string Marker(string name)=>Path.Combine(folder,name);
        var sdk=Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
        var entry=Assembly.GetEntryAssembly()!;
        if (sdk==null || !Path.IsPathFullyQualified(sdk) || !File.Exists(Path.Combine(sdk,"dotnet.exe")) ||
            entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck) || Directory.Exists(folder))
            throw new IOException("Test assembly and offline DOTNET_ROOT_X64 host required");
        var start=new ProcessStartInfo(Path.Combine(sdk,"dotnet.exe")) {UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add(entry.Location);
        start.ArgumentList.Add(folder);
        start.Environment["FLYPIN_SCROLL_AUTO_WIN"]="fixture";
        start.Environment["FLYPIN_AUTO_FIXTURE_DESKTOP"]=desktop;
        using var child=Process.Start(start) ?? throw new IOException("Cannot start receiver");
        try
        {
            await InkUndoCase.Until(()=>child.HasExited || File.Exists(Marker("ready")),"receiver startup",token);
            if (child.HasExited) throw new IOException("Private receiver exited "+child.ExitCode);
            var target=(nint)long.Parse(File.ReadAllText(Marker("ready")));
            var screen=Screens.Primary!;
            var area=screen.WorkingArea;
            int consumed=0;
            foreach (string id in ids)
            {
                bool horizontal=id=="horizontal",blocked=id=="blocked";
                int first=consumed+1, count=blocked ? 1 : 3;
                if (blocked) File.WriteAllText(Marker("stall"),"");
                else if (File.Exists(Marker("stall"))) File.Delete(Marker("stall"));
                var size=horizontal ? new PixelSize(161,96) : new PixelSize(96,161);
                var region=new PixelRect(new PixelPoint((area.Width-size.Width)/2,(area.Height-size.Height)/2),size);
                var box=new PixelRect(new PixelPoint(area.X+region.X,area.Y+region.Y),size);
                var center=new PixelPoint(box.X+size.Width/2,box.Y+size.Height/2);
                bool IsReceiver(PixelPoint p)=>!child.HasExited && ThroughProbe.Hit(p)==target &&
                    WindowsScrollWheel.WindowAt(p)==target && AutoTargetThread(target,out uint pid)!=0 && pid==child.Id;
                if (ProfileTestDesktop.Require()!=desktop || !IsReceiver(center)) throw new IOException("Unexpected native target");
                var guard=new ScrollVisibility(box,p=>IsReceiver(p)?target:0);
                using var seed=ScrollPattern(horizontal,blocked ? 0 : 40);
                var session=new ScrollSession(seed,horizontal);
                int reads=0;
                Task<SKBitmap?> Read(CancellationToken cancel)
                {
                    cancel.ThrowIfCancellationRequested();
                    ++reads;
                    return Task.FromResult<SKBitmap?>(ScrollPattern(horizontal,0));
                }
                using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
                var run=ScrollToolbar.RunSession(session,area,region,area.Size,screen.Scaling,horizontal,null,null,
                    stop.Token,Read,guard:guard);
                var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
                var field=new Button {Content="切换焦点"};
                var focus=new Window {WindowDecorations=WindowDecorations.None,WindowStartupLocation=WindowStartupLocation.Manual,
                    Position=new PixelPoint(area.X+14,area.Y+14),Content=field,Width=122,Height=46,ShowInTaskbar=false};
                try
                {
                    var auto=bar.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="auto");
                    var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
                    string? Message()=>AutomationProperties.GetHelpText(status);
                    bool Active(Window w)=>w.IsActive && CaptureFocus.GetActiveWindow()==RegionPicker.ReleaseHandle(w);
                    async Task Wait(Func<bool> predicate,string step)
                    {
                        try { await InkUndoCase.Until(predicate,step,token); }
                        catch(Exception ex) { throw new IOException($"{id} {step} auto={auto.IsChecked} {Message()} "+
                            $"reads={reads} native={Directory.GetFiles(folder,"wheel-*").Length} target={target}",ex); }
                    }
                    void Activate(Window w,Control c)
                    {
                        var hwnd=RegionPicker.ReleaseHandle(w);
                        CaptureFocus.SetActiveWindow(hwnd);
                        CaptureFocus.SetFocus(hwnd);
                        c.Focus();
                    }
                    await Wait(()=>reads>0 && (blocked || session.Length==201),"first manual sample");
                    Activate(bar,auto);
                    await Wait(()=>Active(bar) && auto.IsFocused,"active toolbar");
                    if (!guard.Visible() || !IsReceiver(center)) throw new IOException("Target changed before auto");
                    InkUndoCase.KeyPress(auto,Key.A);
                    await Wait(()=>File.Exists(Marker("wheel-"+first)),"first native wheel");
                    if (!blocked)
                    {
                        focus.Show();
                        Activate(focus,field);
                        await Wait(()=>Active(focus) && field.IsFocused,"switch focus");
                        Check(auto.IsChecked==true && guard.Visible() && IsReceiver(center),
                            "F06-07 "+id+" keyboard focus left the bar, document remains the target");
                    }
                    else
                    {
                        Check(auto.IsChecked==true && !File.Exists(Marker("returned-"+first)),
                            "F06-07 selector UI still dispatches while the private receiver blocks");
                    }
                    await Wait(()=>auto.IsChecked==false,"automatic stop");
                    if (blocked)
                    {
                        Check(Message()?.Contains("未响应")==true && !File.Exists(Marker("returned-"+first)),
                            "F06-07 timed-out target leaves manual actions available "+Message());
                        await Wait(()=>File.Exists(Marker("returned-"+first)),"late return");
                    }
                    else Check(Active(focus) && field.IsFocused && Message()?.Contains("连续未变")==true,
                        "F06-07 "+id+" native endpoint stops without taking keyboard focus");
                    string expected=$"{target} {(horizontal?0x020E:0x020A):X} {(blocked?-120:120)} {center.X} {center.Y}";
                    string[] rows=Enumerable.Range(first,count).Select(n=>File.ReadAllText(Marker("wheel-"+n))).ToArray();
                    consumed+=count;
                    Check(rows.All(row=>row==expected) && !File.Exists(Marker("wheel-"+(consumed+1))) &&
                        !auto.IsChecked.GetValueOrDefault() && auto.IsEnabled,
                        $"F06-07 {id} {count} real directed messages to the selection center, HWND/msg/delta/x/y {expected}");
                    InkUndoCase.KeyPress(bar,Key.Escape);
                    using var result=await run.WaitAsync(token);
                    Check(result==null && scrollController==null,"F06-07 "+id+" close releases the driver");
                }
                finally
                {
                    if (focus.IsVisible) focus.Close();
                    if (bar.IsVisible) bar.Close();
                    stop.Cancel();
                    if (!run.IsCompleted) { using var ignored=await run.WaitAsync(TimeSpan.FromSeconds(2)); }
                }
            }
            File.WriteAllText(Marker("end"),"");
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(2),token);
            Check(child.ExitCode==0 && Directory.GetFiles(folder,"wheel-*").Length==consumed,
                "F06-07 private receiver exit, no extra wheel messages");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }
}
#endif
