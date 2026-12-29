#if CLASSIC_NATIVE
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static class ThroughProbe
    {
        [DllImport("user32")] private static extern nint WindowFromPoint(long point);
        [DllImport("user32")] private static extern int GetWindowLongW(nint handle,int index);

        internal static int Style(Window window)=>GetWindowLongW(RegionPicker.ReleaseHandle(window),-20);
        internal static nint Hit(PixelPoint p)=>WindowFromPoint(((long)p.Y<<32)|(uint)p.X);
    }

    internal async Task CheckPinThrough(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || pins.Count!=0 || source!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Private empty Windows workbench required");
        string[] all=["hit","edge","tray"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_PIN_THROUGH")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected hit,edge,tray");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var token=deadline.Token;
        static PixelPoint Middle(Control control)=>control.PointToScreen(new Point(control.Bounds.Width/2,control.Bounds.Height/2));
        // A non-input desktop can ask Win32 for the actual hit at a screen
        // point. It cannot reproduce hardware input. Post only to the HWND
        // selected by the OS, and only if it belongs to this fixture.
        async Task ClickAt(PixelPoint at,Window expected,Window[] candidates)
        {
            ProfileTestDesktop.Require();
            nint found=ThroughProbe.Hit(at);
            var target=candidates.SingleOrDefault(w=>w.IsVisible && RegionPicker.ReleaseHandle(w)==found);
            if (target!=expected) throw new IOException($"Unexpected hit {at}: hwnd={found}, expected {RegionPicker.ReleaseHandle(expected)}");
            var origin=target.PointToScreen(default);
            int point=((at.X-origin.X)&0xffff)|((at.Y-origin.Y)<<16);
            RegionPicker.ReleasePost(target,0x200,0,point);
            await Task.Delay(45,token);
            if (ThroughProbe.Hit(at)!=found) throw new IOException("Hit changed before press");
            RegionPicker.ReleasePost(target,0x201,1,point);
            await Task.Delay(40,token);
            RegionPicker.ReleasePost(target,0x202,0,point);
            await Task.Delay(80,token);
        }
        var previous=pinSession;
        pinSession=new PinSessionSettings(false,false);
        foreach (string route in routes)
        {
            var cells=new Grid { ColumnDefinitions=new("*,*") };
            int[] below=[0,0],above=[0,0];
            for (int i=0;i<2;i++)
            {
                int index=i;
                var field=new Button { Content="底层窗口 "+(index+1), HorizontalAlignment=HorizontalAlignment.Stretch,
                    VerticalAlignment=VerticalAlignment.Stretch };
                field.Click+=(_,_)=>below[index]++;
                Grid.SetColumn(field,index);
                cells.Children.Add(field);
            }
            var receiver=new Window { Content=cells,Title="FlyPin · private receiver",Width=740,Height=416,
                WindowDecorations=WindowDecorations.None,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterScreen };
            try
            {
                receiver.Show();
                await InkUndoCase.Until(()=>cells.Children.All(c=>c.Bounds.Width>260),"private receiver ready",token);
                var points=cells.Children.Select(Middle).ToArray();
                var boxes=points.Select(p=>new PixelRect(p.X-120,p.Y-80,240,160)).ToArray();
                // Route two distinct single clicks. Consecutive presses at the
                // same client coordinates can be grouped as a double-click
                // by Avalonia even after switching to the other test HWND.
                points[1]=new PixelPoint(points[1].X+41,points[1].Y+26);
                for (int i=0;i<2;i++)
                {
                    int slot=i;
                    using var bitmap=new SKBitmap(240,160,SKColorType.Bgra8888,SKAlphaType.Premul);
                    bitmap.Erase(i==0?SKColors.Teal:SKColors.Coral);
                    PinSelection(bitmap,boxes[i],[],null);
                    var pin=pins[i];
                    pin.ApplyPreferences(pinSession with { PinOpacity=i==0?74:35 });
                    pin.AddHandler(InputElement.PointerPressedEvent,(_,e)=>
                    {
                        if (e.GetCurrentPoint(pin).Properties.IsLeftButtonPressed) above[slot]++;
                    },RoutingStrategies.Tunnel);
                }
                var left=pins[0];
                var right=pins[1];
                Window[] candidates=[receiver,left,right];
                bool AtRest()=>pins.Count==2 && left.PlacementArea()==boxes[0] && right.PlacementArea()==boxes[1] &&
                    left.IsVisible && right.IsVisible && left.Topmost && right.Topmost;
                bool State(int index,bool through)
                {
                    var pin=pins[index];
                    int style=ThroughProbe.Style(pin);
                    const int layered=0x80000,transparent=0x20,topmost=0x8;
                    return (style&topmost)!=0 && (through ? (style&(layered|transparent))==(layered|transparent)
                        : (style&transparent)==0) && pin.IsHitTestVisible!=through &&
                        Math.Abs(pin.Opacity-(index==1 ? 0.35 : through ? 0.5 : 0.74))<.001 &&
                        ThroughProbe.Hit(points[index])==RegionPicker.ReleaseHandle(through?receiver:pin);
                }
                string Status()=>string.Join(" ",pins.Select((p,i)=>
                    $"[{i}] style={ThroughProbe.Style(p):X} opacity={p.Opacity} hwnd={RegionPicker.ReleaseHandle(p)} "+
                    $"hit={ThroughProbe.Hit(points[i])} below={below[i]} above={above[i]}"))+
                    " receiver="+RegionPicker.ReleaseHandle(receiver);
                await Task.Delay(150,token);
                if (!AtRest() || !State(0,false) || !State(1,false)) throw new IOException("Initial stack "+Status());
                if (route=="hit")
                {
                    await ClickAt(points[0],left,candidates);
                    await ClickAt(points[1],right,candidates);
                    Check(above.SequenceEqual([1,1]) && below.SequenceEqual([0,0]) && AtRest(),
                        "F04-15 initial WindowFromPoint targets both pins, directed HWND presses "+Status());
                }
                left.BeginThroughProbe();
                right.BeginThroughProbe();
                await Task.Delay(130,token);
                if (!AtRest() || !State(0,true) || !State(1,true)) throw new IOException("Through stack "+Status());
                if (route=="hit")
                {
                    await ClickAt(points[0],receiver,candidates);
                    await ClickAt(points[1],receiver,candidates);
                    Check(above.SequenceEqual([1,1]) && below.SequenceEqual([1,1]) && AtRest() &&
                        State(0,true) && State(1,true),
                        "F04-15 WS_EX_TRANSPARENT and LAYERED, hit-selected messages reach both underlying buttons "+Status());
                }
                else if (route=="edge")
                {
                    var edge=new PixelPoint(boxes[0].X+1,boxes[0].Y+1);
                    if (left.ProbeThroughEdge(new PixelPoint(boxes[0].X-2,boxes[0].Y+1))!=null)
                        throw new IOException("Glow triggered exit bar");
                    var bar=left.ProbeThroughEdge(edge) ?? throw new IOException("Missing exit bar on left");
                    if (right.ProbeThroughEdge(edge)!=null) throw new IOException("Peer displayed another bar");
                    var button=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="退出鼠标穿透");
                    await InkUndoCase.Until(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"exit button layout",token);
                    await Task.Delay(90,token);
                    var rect=new PixelRect(bar.PointToScreen(default),PixelSize.FromSize(bar.ClientSize,bar.RenderScaling));
                    var expected=new PixelRect(boxes[0].X,boxes[0].Y-34,156,34);
                    var click=Middle(button);
                    Check(rect==expected && !bar.ShowActivated && bar.Topmost && bar.Owner==left &&
                        (ThroughProbe.Style(bar)&0x08000000)!=0 && left.ProbeThroughEdge(click)==bar,
                        $"F04-15 synthetic edge sample ignores glow, passive owned recovery bar {rect} expected={expected} style={ThroughProbe.Style(bar):X}");
                    await ClickAt(click,bar,[..candidates,bar]);
                    if (bar.IsVisible || !State(0,false) || !State(1,true)) throw new IOException("Single exit "+Status());
                    await ClickAt(points[0],left,candidates);
                    await ClickAt(points[1],receiver,candidates);
                    Check(AtRest() && above.SequenceEqual([1,0]) && below.SequenceEqual([0,1]),
                        "F04-15 native edge button restores only left, right still passes through "+Status());
                }
                else
                {
                    var batch=BuildClassicTrayMenu().Items.OfType<NativeMenuItem>().Single(i=>
                        i.IsVisible && i.IsEnabled && i.Header=="退出全部贴图的鼠标穿透");
                    typeof(NativeMenuItem).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic)
                        .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(batch,null);
                    await Task.Delay(100,token);
                    if (!State(0,false) || !State(1,false)) throw new IOException("Tray recovery "+Status());
                    await ClickAt(points[0],left,candidates);
                    await ClickAt(points[1],right,candidates);
                    Check(AtRest() && above.SequenceEqual([1,1]) && below.SequenceEqual([0,0]) &&
                        !app.Windows.Any(w=>w.IsVisible && w.Title=="退出鼠标穿透"),
                        "F04-15 tray menu callback restores both HWND targets, positions, 74% and 35% "+Status());
                }
            }
            finally
            {
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
                receiver.Close();
            }
        }
        pinSession=previous;
    }
}

internal sealed partial class PinWindow
{
    internal void BeginThroughProbe()
    {
        var menu=((Border)Content!).ContextMenu!;
        var more=menu.Items.OfType<MenuItem>().Single(i=>i.Header as string=="更多操作");
        more.Items.OfType<MenuItem>().Single(i=>i.Header as string=="鼠标穿透")
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        // Never poll or move the actual pointer. Feed only private coordinates
        // to the same production handler that the timer normally calls.
        if (exitHover==null) throw new IOException("Pass-through did not start its edge watcher");
        exitHover.Stop();
    }

    internal Window? ProbeThroughEdge(PixelPoint at)
    {
        UpdateExitBar(at);
        return exitBar is { IsVisible:true } ? exitBar : null;
    }
}
#endif
