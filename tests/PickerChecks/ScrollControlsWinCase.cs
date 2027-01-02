#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static void RequireHostedScrollCapture()
    {
        var temp=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            !Path.IsPathFullyQualified(temp ?? "") || Path.GetDirectoryName(Root)!=Path.GetFullPath(temp!) ||
            !Path.GetFileName(Root).StartsWith("flypin-scroll-gdi-",StringComparison.Ordinal) ||
            !ScrollInputDesktop.IsActive())
            throw new IOException("GDI proof requires the disposable hosted Windows input desktop and a new profile");
    }

    private static class ScrollInputDesktop
    {
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
        [DllImport("user32.dll")] private static extern bool GetUserObjectInformationW(nint handle,int index,out int info,int count,out int bytes);
        internal static bool IsActive() => GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()),6,
            out int active,4,out _) && active!=0;
    }

    internal async Task CheckScrollControlsWin(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] groups=["wheel","move","corner"];
        var runs=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_CONTROLS_WIN")?.Split(',',StringSplitOptions.TrimEntries) ?? groups;
        if (runs is ["gdi-recall"]) RequireHostedScrollCapture();
        else ProfileTestDesktop.Require();
        string[] edges=["recall-top","recall-bottom","recall-left","recall-right"];
        if (runs.Except(groups).Except(edges).Except(["layout","gdi-recall"]).Any() || runs.Distinct().Count()!=runs.Length || app.MainWindow!=this ||
            app.Windows.Any(w=>w.IsVisible) || !workbench || canReactivate || capturing || tray!=null || registered.Count!=0 ||
            scrollController!=null || Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Isolated empty Windows workbench required");
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=deadline.Token;
        var screen=Screens.Primary ?? throw new IOException("Missing private monitor");
        var area=screen.WorkingArea;
        double scale=screen.Scaling;
        int Dip(int n)=>(int)Math.Ceiling(n*scale);
        if (area.Width<Dip(780) || area.Height<Dip(460)) throw new IOException("Need a desktop with a whole command row");
        static PixelRect BoundsOf(Window w)=>new(w.PointToScreen(default),PixelSize.FromSize(w.ClientSize,w.RenderScaling));
        static nint Hwnd(Window window)=>RegionPicker.ReleaseHandle(window);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Accent(Button button)=>button.Foreground is ISolidColorBrush brush &&
            brush.Color==Color.Parse(button.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark?"#7CEEC0":"#14684F") &&
            button.Background!=Brushes.Transparent;

        foreach (var id in runs)
        {
            Task Wait(Func<bool> ready,string what)=>InkUndoCase.Until(ready,id+" "+what,token);
            var rows=new StackPanel();
            for (int n=1;n<=150;n++) rows.Children.Add(new TextBlock {Text="仅供测试 · 第 "+n+" 行",Height=40});
            var viewer=new ScrollViewer {Content=rows,Focusable=true};
            bool native=id=="gdi-recall";
            var page=new Canvas { Width=area.Width/scale, Height=area.Height/scale };
            var document=new Image { Stretch=Stretch.Fill,
                IsHitTestVisible=false };
            page.Children.Add(document);
            Avalonia.Media.Imaging.Bitmap? visibleFrame=null;
            var receiver=new Window {Title="FlyPin · 隔离文档",Content=native ? page : viewer,ShowInTaskbar=false,
                WindowDecorations=WindowDecorations.None,WindowStartupLocation=WindowStartupLocation.Manual,
                Position=area.Position,Width=area.Width/scale,Height=area.Height/scale};
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hiddenGate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<SKBitmap?>? operation=null;
            Window? bar=null;
            try
            {
                receiver.Show();
                var handle=Hwnd(receiver);
                CaptureFocus.SetActiveWindow(handle);
                CaptureFocus.SetFocus(handle);
                viewer.Focus();
                bool Active()=>CaptureFocus.GetActiveWindow()==handle && CaptureFocus.GetFocus()==handle &&
                    viewer.IsKeyboardFocusWithin && receiver.IsActive;
                await Wait(()=>native ? receiver.IsActive && CaptureFocus.GetActiveWindow()==handle :
                    Active() && viewer.Extent.Height>viewer.Viewport.Height && viewer.Viewport.Height>250,"receiver focus");
                bool recall=edges.Contains(id);
                int x=id=="recall-left"?0:id=="recall-right"?area.Width-400:(area.Width-400)/2;
                int y=id=="recall-top"?0:id=="recall-bottom"?area.Height-240:(area.Height-240)/2;
                var region=id=="corner"?new PixelRect(area.Size):new PixelRect(x,y,400,240);
                var target=new PixelRect(area.X+region.X,area.Y+region.Y,region.Width,region.Height);
                var center=new PixelPoint(target.X+target.Width/2,target.Y+target.Height/2);
                if (ThroughProbe.Hit(center)!=handle) throw new IOException("Document is not the native hit target");
                var guard=new ScrollVisibility(target,ThroughProbe.Hit);
                int reads=0, lost=0, wheels=0, panelWheels=0;
                bool clear=false;
                receiver.Deactivated+=(_,_)=>lost++;
                var points=new List<PixelPoint>();
                viewer.AddHandler(InputElement.PointerWheelChangedEvent,(_,e)=>{
                    wheels++;
                    points.Add(viewer.PointToScreen(e.GetPosition(viewer)));
                },RoutingStrategies.Tunnel);
                Window? Preview()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="长图预览");
                if (native)
                {
                    document.Width=region.Width/scale;
                    document.Height=region.Height/scale;
                    Canvas.SetLeft(document,region.X/scale);
                    Canvas.SetTop(document,region.Y/scale);
                    RenderOptions.SetBitmapInterpolationMode(document,Avalonia.Media.Imaging.BitmapInterpolationMode.None);
                }
                void Paint(SKBitmap frame)
                {
                    using var encoded=frame.Encode(SKEncodedImageFormat.Png,100);
                    using var bytes=encoded.AsStream();
                    var bitmap=new Avalonia.Media.Imaging.Bitmap(bytes);
                    document.Source=bitmap;
                    visibleFrame?.Dispose();
                    visibleFrame=bitmap;
                }
                async Task<SKBitmap> GrabMatching(SKBitmap expected,CancellationToken cancel)
                {
                    RequireHostedScrollCapture();
                    if (ThroughProbe.Hit(center)!=handle || !guard.Visible())
                        throw new IOException("Private source lost its native hit target");
                    for (int i=0;i<8;i++)
                    {
                        using var sampled=await DesktopCapture.Grab(target,false,cancel);
                        if (sampled!=null && sampled.Width==expected.Width && sampled.Height==expected.Height &&
                            sampled.Pixels.SequenceEqual(expected.Pixels)) return sampled.Copy();
                        if (i==7) SameScrollPixels(sampled,expected);
                        await Task.Delay(40,cancel);
                    }
                    throw new IOException("GDI did not see the disposable Windows document");
                }
                using var first=native ? ScrollPattern(false,0,region.Height,region.Width) : null;
                using var nextFrame=native ? ScrollPattern(false,40,region.Height,region.Width) : null;
                if (first!=null) Paint(first);
                using var seed=native ? await GrabMatching(first!,token) :
                    id is "move" or "layout"?ScrollPattern(false,0,region.Height,region.Width):
                    new SKBitmap(region.Width,region.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                if (!native && id is not ("move" or "layout")) seed.Erase(SKColors.AliceBlue);
                var session=new ScrollSession(seed,false);
                async Task<SKBitmap?> Read(CancellationToken cancel)
                {
                    int n=++reads;
                    if (id=="layout")
                    {
                        if (n>2) throw new IOException("Read after display change");
                        if (n==2)
                        {
                            await Task.Yield();
                            ScrollToolbar.TestScrollScreens=w=>{
                                var screens=RecordingControlsWin.LayoutOf(w);
                                screens[0].Item3+=.25;
                                return screens;
                            };
                        }
                        return ScrollPattern(false,40*n,region.Height,region.Width);
                    }
                    if (id=="move" && n==1)
                    {
                        await gate.Task.WaitAsync(cancel);
                        // A valid, shifted frame would append 40 rows if the
                        // controller forgot the intervening toolbar overlap.
                        return ScrollPattern(false,40,region.Height,region.Width);
                    }
                    if (bar?.IsVisible==false)
                    {
                        clear=ThroughProbe.Hit(center)==handle && guard.Visible() &&
                            app.Windows.Where(w=>w.IsVisible && w!=receiver).All(w=>!BoundsOf(w).Intersects(target));
                        await hiddenGate.Task.WaitAsync(cancel);
                    }
                    if (native)
                    {
                        var frame=await GrabMatching(clear ? nextFrame! : first!,cancel);
                        return frame;
                    }
                    return null;
                }
                operation=ScrollToolbar.RunSession(session,area,region,area.Size,scale,false,null,null,
                    stop.Token,Read,guard:guard,virtualWheel:()=>new StateWheel(()=>throw new IOException("No automatic wheel expected")));
                bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
                T Find<T>(string name) where T:Control=>bar.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                await Wait(()=>bar.IsVisible && bar.ClientSize.Width>0 && (id=="corner" || reads>0),"toolbar ready");
                if (id=="layout")
                {
                    await Wait(()=>bar.Title=="FlyPin · 长截图已停止","layout stop");
                    var done=Find<Button>("done");
                    string? reason=AutomationProperties.GetHelpText(Find<TextBlock>("dimensions"));
                    Check(reads==2 && session.Length==280 && session.Position==40 &&
                        reason=="屏幕布局已改变 · 已保留 280 px，可保存或完成" &&
                        done.IsEffectivelyEnabled && !Find<Button>("restart").IsEnabled,
                        $"F06-19 Windows simulated scaling change during second read, {reason}");
                    await Snap(bar,"changed");
                    ScrollToolbar.TestScrollScreens=null;
                    await Task.Delay(650,token);
                    Click(done);
                    using var retained=await operation.WaitAsync(token);
                    operation=null;
                    using var expected=ScrollPattern(false,0,280,400);
                    Check(reads==2 && retained!=null && retained.Width==400 && retained.Height==280 &&
                        retained.GetPixelSpan().SequenceEqual(expected.GetPixelSpan()),
                        "F06-19 source restored without reacquisition, 112000 retained pixels exact");
                    continue;
                }
                var preview=Find<Button>("toggleLongPreview");
                var initial=BoundsOf(bar);
                if (native)
                {
                    Check(!initial.Intersects(target) && guard.Visible(),"Initial control strip avoids the live document");
                    bar.Position=new PixelPoint(initial.X,center.Y-Dip(22));
                    await Wait(()=>!bar.IsVisible && clear,"overlap deferred read");
                    Paint(nextFrame!);
                    scrollController!.Recall();
                    hiddenGate.SetResult();
                    await Wait(()=>session.Length==280 && BoundsOf(bar)==initial && bar.IsVisible,"GDI append and recall");
                    Click(Find<Button>("done"));
                    using var stitched=await operation.WaitAsync(token);
                    operation=null;
                    using var expected=ScrollPattern(false,0,280,400);
                    Check(SameScrollPixels(stitched,expected),
                        $"F06-04 hosted Windows GDI document at {target}, 40 rows appended after recall, 112000 pixels exact");
                    continue;
                }
                if (id=="wheel")
                {
                    var panels=app.Windows.Where(w=>w.IsVisible && w!=receiver).ToArray();
                    var shades=panels.Where(w=>w.Title=="长截图选区外遮罩").ToArray();
                    foreach (var panel in panels) panel.AddHandler(InputElement.PointerWheelChangedEvent,(_,_)=>panelWheels++,RoutingStrategies.Tunnel);
                    var dimensions=Find<TextBlock>("dimensions");
                    var strip=bar.GetVisualDescendants().OfType<StackPanel>().Single(p=>p.Children.Contains(dimensions));
                    var controls=strip.Children.Where(c=>c.IsVisible).ToArray();
                    Check(shades.Length==4 && shades.All(w=>w.Opacity==.47 && area.Contains(BoundsOf(w))) &&
                        shades.Sum(w=>BoundsOf(w).Width*BoundsOf(w).Height)==area.Width*area.Height-target.Width*target.Height &&
                        panels.All(w=>w.Topmost && !w.ShowActivated && !BoundsOf(w).Intersects(target)) &&
                        Preview()!=null && guard.Visible(),"F06-03 Windows four passive shades with exact document hole "+target+" bar "+initial);
                    Check(controls.Length==14 && strip.Orientation==Orientation.Horizontal && controls[0] is TextBlock {Text:"⠿"} &&
                        AutomationProperties.GetName(controls[0])=="拖动工具栏" && controls[1]==dimensions && dimensions.Text=="400 × 240" &&
                        controls[2] is ComboBox {Name:"direction", SelectedIndex:0} && controls[3] is CheckBox {Name:"auto",IsChecked:false},
                        "F06-03 Windows grip, dimensions, direction and auto precede ten commands");
                    string[] names=["restart","toggleLongPreview","splitPdf","quickLong","ocrLong","pinLong","saveLong","done","copyLong","closeLong"];
                    string[] tips=["重新开始（L）","拼接预览","分片 PDF","快速保存（Ctrl+Shift+S）","识字（Shift+C）",
                        "贴图（Ctrl+T）","保存（Ctrl+S）","送到工作台（E）","复制（Ctrl+C）","结束（Esc）"];
                    for(int n=0;n<names.Length;n++)
                    {
                        var b=(Button)controls[n+4];
                        Check(b.Name==names[n] && b.IsEffectivelyEnabled && b.Width==36 && b.Height==34 &&
                            ToolTip.GetTip(b) as string==tips[n] && AutomationProperties.GetName(b)==tips[n] &&
                            b.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(icon=>icon.Data!=null) &&
                            Accent(b)==(n is 1 or 8),"F06-03 "+names[n]+" icon, tint and tip "+tips[n]);
                    }
                    await Snap(bar,"scroll-controls-win");
                    async Task Wheel(PixelPoint point,int delta)
                    {
                        ProfileTestDesktop.Require();
                        if (!target.Contains(point) || ThroughProbe.Hit(point)!=handle || Hwnd(receiver)!=handle || !Active())
                            throw new IOException("Private wheel target changed");
                        var previous=viewer.Offset.Y;
                        int before=wheels;
                        RegionPicker.ReleasePost(receiver,0x020A,delta<<16,(point.X&65535)|(point.Y<<16));
                        await Wait(()=>wheels>before && Math.Sign(viewer.Offset.Y-previous)==-Math.Sign(delta),"directed WM_MOUSEWHEEL");
                        var at=points.Last();
                        Check(wheels==before+1 && panelWheels==0 && Math.Abs(at.X-point.X)<=1 && Math.Abs(at.Y-point.Y)<=1 &&
                            Active() && lost==0 && panels.All(p=>!p.IsActive),
                            $"F06-03 WindowFromPoint={handle} WM_MOUSEWHEEL {delta} at {at} scroll {previous}->{viewer.Offset.Y}, source keeps focus");
                    }
                    await Wheel(center,-120);
                    await Wheel(new(target.X+12,target.Y+20),120);
                }
                else if (recall)
                {
                    int gap = id=="recall-bottom" ? target.Y-initial.Bottom : initial.Y-target.Bottom;
                    Check(gap==10 && area.Contains(initial) && !initial.Intersects(target) && guard.Visible(),
                        $"F06-04 {id} initial toolbar {initial} outside {target}");
                    bar.Position=new PixelPoint(initial.X,center.Y-Dip(22));
                    await Wait(()=>area.Contains(BoundsOf(bar)) && BoundsOf(bar).Contains(center) &&
                        ThroughProbe.Hit(center)==Hwnd(bar),"toolbar covering document inside work area");
                    await Wait(()=>clear && !bar.IsVisible,"hidden for clean capture");
                    scrollController!.Recall();
                    Check(!bar.IsVisible,$"F06-04 {id} recall deferred while reading");
                    int before=reads;
                    hiddenGate.SetResult();
                    await Wait(()=>bar.IsVisible && BoundsOf(bar)==initial && reads>before,"clear and stable after recall");
                    Check(guard.Visible() && Preview()!=null && !BoundsOf(Preview()!).Intersects(target),
                        $"F06-04 {id} controller {BoundsOf(bar)} and preview avoid selection on next read");
                    Click(preview);
                    await Wait(()=>preview.IsEnabled && Preview()==null,"preview toggle after recall");
                }
                else if (id=="move")
                {
                    var crossing=new PixelPoint(initial.X,center.Y-Dip(22));
                    bar.Position=crossing;
                    await Wait(()=>BoundsOf(bar).Contains(center) && ThroughProbe.Hit(center)==Hwnd(bar),"control over source");
                    bar.Position=initial.Position;
                    await Wait(()=>ThroughProbe.Hit(center)==handle && guard.Visible(),"source exposed");
                    gate.SetResult();
                    await Wait(()=>reads>=2,"next clean read");
                    Check(session.Length==region.Height,"F06-04 discarded late shifted sample after transient overlap");
                    bar.Position=crossing;
                    await Wait(()=>clear && !bar.IsVisible,"hidden at acquisition");
                    bar.Position=new PixelPoint(Screens.All.Max(s=>s.Bounds.Right)+100,area.Y);
                    scrollController!.Recall();
                    Check(!bar.IsVisible,"F06-04 recall remains pending during read while all overlays clear the selected HWND");
                    hiddenGate.SetResult();
                    await Wait(()=>bar.IsVisible && BoundsOf(bar).Position==initial.Position,"recall after read");
                    Check(guard.Visible() && !BoundsOf(bar).Intersects(target) && Preview()!=null && !BoundsOf(Preview()!).Intersects(target),
                        "F06-04 restored control and preview avoid document "+initial);
                    Click(preview);
                    await Wait(()=>preview.IsEnabled && Preview()==null,"preview button after recall");
                    Check(!Accent(preview),"F06-04 recalled toolbar stays operable, hidden preview clears tint");
                }
                else
                {
                    var next=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="下一帧");
                    if (Screens.All.Count==1)
                    {
                        Check(next.IsVisible && Preview()==null && !Accent(preview),"F06-04 no clear slot starts collapsed");
                        Click(preview);
                        await Wait(()=>preview.IsEnabled && Preview()!=null,"manual corner preview");
                        var bounds=BoundsOf(Preview()!);
                        Check(Accent(preview) && bounds.Y==area.Y+10 && Math.Abs(bounds.Right-area.Right+10)<=1 &&
                            !initial.Intersects(bounds),"F06-04 explicit preview falls back to upper right "+bounds);
                    }
                    else
                    {
                        await Wait(()=>Preview()!=null,"secondary preview");
                        Check(Accent(preview) && !BoundsOf(Preview()!).Intersects(area),"F06-04 preview on another monitor "+BoundsOf(Preview()!));
                    }
                    Click(next);
                    await Wait(()=>clear && !bar.IsVisible,"selection clear during manual read");
                    hiddenGate.SetResult();
                    await Wait(()=>bar.IsVisible && Preview()!=null,"restore after manual read");
                    Check(reads==1 && next.IsEnabled && Accent(preview),"F06-04 controller and preview clear selection before manual read and return");
                }
                Click(Find<Button>("closeLong"));
                using var result=await operation.WaitAsync(token);
                Check(result==null && scrollController==null && app.Windows.All(w=>!w.IsVisible || w==receiver),
                    "F06-03/04 "+id+" close releases toolbar, preview and shades");
            }
            finally
            {
                ScrollToolbar.TestScrollScreens=null;
                gate.TrySetResult();
                hiddenGate.TrySetResult();
                if (bar?.IsVisible==true) bar.Close();
                stop.Cancel();
                if (operation!=null) { using var discarded=await operation.WaitAsync(TimeSpan.FromSeconds(2)); }
                receiver.Close();
                visibleFrame?.Dispose();
            }
        }
    }
}
#endif
