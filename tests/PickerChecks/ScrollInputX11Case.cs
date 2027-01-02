#if CLASSIC_NATIVE
using System.Diagnostics;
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
    private async Task CheckScrollSeamX11(IClassicDesktopStyleApplicationLifetime app,PixelRect box,
        PixelRect home,SKBitmap page,Window receiver,Image image,CancellationToken token)
    {
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,token);
        PixelRect Frame(Window w)=>new(w.PointToScreen(default),PixelSize.FromSize(w.ClientSize,w.RenderScaling));
        var displays=DesktopCapture.Displays(Screens,false).Areas;
        var desktop=DesktopCapture.Combined(displays);
        var anchor=new ReviewAnchor(desktop,desktop.Size,box,"x11");
        Check(ResolveScrollAnchor(anchor,displays,false)==anchor && ResolveScrollAnchor(anchor,displays,true)==anchor &&
            !ScrollToolbar.CoveredDesktop(box,[displays[0],home.WithX(home.X+2)]) &&
            ScrollToolbar.CoveredDesktop(new PixelRect(-40,120,240,160),[new(-800,0,800,900),new(0,0,800,900)]),
            "F06-04 either scroll direction keeps the covered seam; reject gaps; negative-origin geometry");
        new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
        int wheels=0;
        receiver.AddHandler(InputElement.PointerWheelChangedEvent,(_,e)=>
        {
            if (e.Delta.Y<0) { wheels++; Canvas.SetTop(image,-20); }
        },RoutingStrategies.Tunnel);
        RegionAction? action=null;
        var capture=Capture(cancel:token,completed:value=>action=value);
        RegionPicker? Picker()=>app.Windows.Where(w=>w.IsVisible && w.IsActive)
            .SelectMany(w=>w.GetVisualDescendants()).OfType<RegionPicker>().SingleOrDefault();
        await Wait(()=>Picker() is { Bounds.Width:>0 } || capture.IsCompleted,"combined selector");
        if (capture.IsCompleted) { await capture; throw new IOException("No combined picker"); }
        var picker=Picker()!;
        await Task.Delay(300,token);
        await XInput($"mousemove {box.X} {box.Y} sleep 0.1 mousedown 1 sleep 0.1 mousemove {box.Right} {box.Bottom} sleep 0.1 mouseup 1",token);
        await Wait(()=>picker.GetVisualDescendants().OfType<Button>().Any(b=>b.Tag is RegionAction.Scroll && b.IsEnabled),"scroll unavailable");
        var tools=picker.GetVisualDescendants().OfType<Button>().ToArray();
        Check(tools.Any(b=>b.Tag is RegionAction.Record && !b.IsEnabled),"F06-04 seam enables L, keeps G disabled");
        await XKey("l",token);
        Window? Toolbar()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图");
        await Wait(()=>Toolbar() is { ClientSize.Width:>0 } || capture.IsCompleted,"scroll toolbar");
        if (capture.IsCompleted) { await capture; throw new IOException("No cross-display capture"); }
        var bar=Toolbar()!;
        var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
        var initial=Frame(bar);
        Check(home.Contains(initial) && initial.Y==box.Bottom+10 && status.Text=="240 × 160",
            $"F06-04 initial {initial}, largest intersection {home}, selection {box}");
        bar.Position=new PixelPoint(box.X,box.Y);
        await Wait(()=>Frame(bar).Intersects(box),"move bar onto selection");
        scrollController!.Recall();
        await Wait(()=>bar.IsVisible && Frame(bar)==initial,"recall to largest monitor");
        await XInput($"mousemove {box.X+100} {box.Y+80} sleep 0.1 click 5",token);
        await Wait(()=>wheels==1 && status.Text=="240 × 180","one real wheel step reached both sides of seam");
        var done=bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name=="done");
        var point=done.PointToScreen(new Point(done.Bounds.Width/2,done.Bounds.Height/2));
        await XInput($"mousemove {point.X} {point.Y} sleep 0.1 click 1",token);
        await capture.WaitAsync(token);
        Check(action==RegionAction.Scroll && source is { Width:240, Height:180 } && source.Pixels.SequenceEqual(page.Pixels),
            "F06-04 XTEST drag, L, recall, wheel and Done; 43200 pixels match original");
        using var png=source!.Encode(SKEncodedImageFormat.Png,100);
        File.WriteAllBytes(Path.Combine(Root,"scroll-seam.png"),png.ToArray());
    }

    private async Task CheckScrollLayoutX11(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        RequirePinXvfb();
        var area=new PixelRect(0,0,1600,1000);
        void Layout(params PixelRect[] expected)
        {
            var actual=DesktopCapture.Displays(Screens,false).Areas;
            Check(actual.SequenceEqual(expected),"F06-19 RandR "+string.Join(" / ",actual.Select(a=>a.ToString())));
        }
        async Task RandR(params string[] args)
        {
            RequirePinXvfb();
            var info=new ProcessStartInfo("/usr/bin/xrandr") { UseShellExecute=false };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var command=Process.Start(info) ?? throw new IOException("Missing xrandr");
            await command.WaitForExitAsync(token);
            if (command.ExitCode!=0) throw new IOException("RandR "+string.Join(" ",args));
        }
        Layout(area);
        // X11 has no portal revocation. Keep the root framebuffer size unchanged
        // while replacing the single monitor behind a live selection with two.
        using var page=new SKBitmap(240,180,SKColorType.Bgra8888,SKAlphaType.Opaque);
        var random=new Random(1709);
        for (int y=0;y<180;y++) for (int x=0;x<240;x++)
            page.SetPixel(x,y,new SKColor((byte)random.Next(256),(byte)random.Next(256),(byte)random.Next(256)));
        using var data=page.Encode(SKEncodedImageFormat.Png,100);
        using var stream=data.AsStream();
        using var bitmap=new Avalonia.Media.Imaging.Bitmap(stream);
        var image=new Image { Source=bitmap,Width=240,Height=180,Stretch=Stretch.Fill };
        var receiver=new Window { Title="FlyPin X11 layout fixture",Width=240,Height=160,WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=new Canvas { ClipToBounds=true, Children={image} } };
        Window? bar=null;
        SKBitmap? second=null;
        var left=false;
        var right=false;
        async Task Restore()
        {
            if (right) { await RandR("--delmonitor","right"); right=false; }
            if (left) { await RandR("--delmonitor","left"); left=false; }
        }
        try
        {
            receiver.Show();
            await InkUndoCase.Until(()=>receiver.IsActive && image.Bounds.Width==240,"layout source",token);
            await Task.Delay(350,token);
            var target=new PixelRect(receiver.PointToScreen(default),new PixelSize(240,160));
            if (Environment.GetEnvironmentVariable("FLYPIN_SCROLL_LAYOUT")=="seam")
            {
                await RandR("--setmonitor","left","740/196x1000/265+0+0","screen");
                left=true;
                await RandR("--setmonitor","right","860/228x1000/265+740+0","none");
                right=true;
                var home=new PixelRect(740,0,860,1000);
                Layout(new PixelRect(0,0,740,1000),home);
                await Task.Delay(350,token);
                Check(receiver.PointToScreen(default)==target.Position && target.X<740 && target.X+120>740,
                    "F06-04 fixture starts on left, majority on right "+target);
                await CheckScrollSeamX11(app,target,home,page,receiver,image,token);
                return;
            }
            Check(receiver.RenderScaling==1 && target.X<800 && target.Right>800,"F06-19 selection across future seam "+target);
            await XInput("mousemove 800 500 sleep 0.15",token);
            using var first=await DesktopCapture.Grab(target,false,token) ?? throw new IOException("No X11 seed");
            var session=new ScrollSession(first,false);
            Canvas.SetTop(image,-20);
            await Task.Delay(250,token);
            int reads=0;
            async Task<SKBitmap?> Read(CancellationToken ct)
            {
                if (++reads!=1) throw new IOException("Repeated read after monitor loss");
                var fresh=await DesktopCapture.Grab(target,false,ct) ?? throw new IOException("No X11 second frame");
                second=fresh.Copy(SKColorType.Bgra8888);
                return fresh;
            }
            var capture=ScrollToolbar.RunSession(session,area,target,area.Size,1,false,null,null,token,Read);
            bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
            var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="dimensions");
            Button Find(string name)=>bar.GetVisualDescendants().OfType<Button>().Single(c=>c.Name==name);
            await InkUndoCase.Until(()=>status.Text=="240 × 180","second native frame stitched",token);
            using var retained=session.Finish();
            var (atCursor,icon)=ScrollPointer.ReadX11(target) ?? throw new IOException("XFixes pointer outside source");
            using var cursor=icon;
            using var expected=retained.Copy();
            using (var canvas=new SKCanvas(expected)) canvas.DrawBitmap(cursor,atCursor.X,atCursor.Y+20);
            Check(!expected.GetPixelSpan().SequenceEqual(retained.GetPixelSpan()),
                $"F06-19 original pointer captured at {atCursor} plus 20 rows");
            await RandR("--setmonitor","left","800/212x1000/265+0+0","screen");
            left=true;
            await RandR("--setmonitor","right","800/212x1000/265+800+0","none");
            right=true;
            Layout(new PixelRect(0,0,800,1000),new PixelRect(800,0,800,1000));
            await InkUndoCase.Until(()=>bar.Title=="FlyPin · 长截图已停止","RandR split did not stop capture",token);
            string? reason=AutomationProperties.GetHelpText(status);
            var auto=bar.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="auto");
            var done=Find("done");
            Check(reads==1 && session.Position==20 && session.Length==180 && !auto.IsVisible && !auto.IsEnabled &&
                !Find("restart").IsEnabled && Find("saveLong").IsEffectivelyEnabled && done.IsEffectivelyEnabled &&
                reason=="屏幕布局已改变 · 已保留 180 px，可保存或完成","F06-19 X11 "+reason+" reads="+reads);
            await Snap(bar,"layout-stopped");
            await Restore();
            Layout(area);
            await Task.Delay(700,token);
            Check(reads==1 && !capture.IsCompleted && !Find("restart").IsEnabled && done.IsEffectivelyEnabled,
                "F06-19 restoring the display never resumes acquisition");
            int clicks=0;
            done.Click+=(_,_)=>clicks++;
            done.BringIntoView();
            await Task.Delay(180,token);
            var at=done.PointToScreen(new Point(done.Bounds.Width/2,done.Bounds.Height/2));
            await XInput($"mousemove {at.X} {at.Y} sleep 0.12 click 1",token);
            using var result=await capture.WaitAsync(TimeSpan.FromSeconds(4),token) ?? throw new IOException("No X11 retained output");
            Check(reads==1 && clicks==1 && !bar.IsVisible && scrollController==null && result.Width==240 &&
                result.Height==180,
                $"F06-19 XTEST Done, reads={reads} clicks={clicks} size={result.Width}x{result.Height} visible={bar.IsVisible} released={scrollController==null}");
            Check(expected.GetPixelSpan().SequenceEqual(result.GetPixelSpan()),
                "F06-19 43200 retained pixels including the last in-bounds cursor exact");
            for (int y=0;y<180;y++)
            {
                var input=y<160 ? first : second!;
                int row=y<160 ? y : y-20;
                if (!retained.GetPixelSpan().Slice(y*retained.RowBytes,960).SequenceEqual(input.GetPixelSpan().Slice(row*input.RowBytes,960)))
                    throw new IOException("Native source mismatch at row "+y);
            }
            using var png=result.Encode(SKEncodedImageFormat.Png,100);
            File.WriteAllBytes(Path.Combine(Root,"layout-retained.png"),png.ToArray());
            Check(true,"F06-19 X11 two native sources match 240x180 output exactly");
        }
        finally
        {
            if (bar?.IsVisible==true) bar.Close();
            receiver.Close();
            second?.Dispose();
            await Restore();
        }
    }

    internal async Task CheckScrollInputX11(IClassicDesktopStyleApplicationLifetime app)
    {
        void Guard()
        {
            RequirePinXvfb();
            if (!RecordingHost.LocalX11 || app.MainWindow != this || IsVisible || canReactivate ||
                registered.Count != 0 || tray != null || Portable.Data != Path.Combine(Root,"env","data"))
                throw new IOException("Expected an isolated GitHub X11 desktop");
        }
        Guard();
        if (Directory.EnumerateFileSystemEntries(Portable.Data).Any() || scrollController != null)
            throw new IOException("Expected fresh scroll state");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(19));
        var token = deadline.Token;
        if (Environment.GetEnvironmentVariable("FLYPIN_SCROLL_LAYOUT") is "1" or "seam")
        {
            await CheckScrollLayoutX11(app,token);
            return;
        }
        Task Wait(Func<bool> ready,string detail) => InkUndoCase.Until(ready,detail,token);
        void Trace(string text) => File.AppendAllText(Path.Combine(Root,"steps.txt"),text+"\n");
        static PixelRect Frame(Window w) => new(w.PointToScreen(default),PixelSize.FromSize(w.ClientSize,w.RenderScaling));

        // LongCaptureLayout.Toolbar tries below, above, either side and then
        // corners. Narrow screens scroll the row; no-slot screens retain the
        // manual Next Frame command and suspend the bar during acquisition.
        var work = new PixelRect(0,0,1600,1000);
        Check(ScrollToolbar.CaptureLayout(work,new PixelRect(350,690,620,308),1,false,false) ==
                (694,44,new PixelPoint(276,636),false) &&
            ScrollToolbar.CaptureLayout(work,new PixelRect(130,0,200,1000),1,false,false) ==
                (694,44,new PixelPoint(340,0),false) &&
            ScrollToolbar.CaptureLayout(new(0,0,580,700),new PixelRect(100,180,310,260),1,false,false) ==
                (580,60,new PixelPoint(0,450),false) &&
            ScrollToolbar.CaptureLayout(work,work,1,false,false) == (768,60,new PixelPoint(832,930),true),
            "F06-03 1.0.1 upper and side placement, narrow single row, no-space manual fallback");

        var rows = new StackPanel();
        for (int i = 1; i <= 70; i++) rows.Children.Add(new TextBlock {
            Text = $"第 {i} 行    FlyPin · X11 长截图", Height = 40, Padding = new Thickness(12,6),
            Background = i%2==0 ? Brushes.AliceBlue : Brushes.White, Foreground = Brushes.Black });
        var viewer = new ScrollViewer { Content = rows, Focusable = true,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible };
        var receiver = new Window { Title = "FlyPin X11 wheel fixture", Content = viewer, Width = 800, Height = 520,
            WindowDecorations = WindowDecorations.None, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        async Task<nint> Active()
        {
            Guard();
            using var tool = Process.Start(new ProcessStartInfo("/usr/bin/xdotool")
            {
                UseShellExecute = false, RedirectStandardOutput = true, ArgumentList = { "getactivewindow" }
            }) ?? throw new IOException("Missing X11 focus reader");
            var value = await tool.StandardOutput.ReadToEndAsync(token);
            await tool.WaitForExitAsync(token);
            return tool.ExitCode == 0 && long.TryParse(value.Trim(),out var id) ? (nint)id : 0;
        }
        Task<SKBitmap?>? operation = null;
        Window? bar = null;
        try
        {
            receiver.Show();
            receiver.Activate();
            await Wait(() => receiver.IsActive && viewer.Extent.Height > viewer.Viewport.Height &&
                viewer.Viewport.Height >= 450,"scrollable document");
            viewer.Focus();
            await Wait(() => viewer.IsKeyboardFocusWithin,"document keyboard focus");
            var handle = receiver.TryGetPlatformHandle() ?? throw new IOException("Missing receiver XID");
            if (handle.HandleDescriptor != "XID" || handle.Handle == 0 || await Active() != handle.Handle)
                throw new IOException("Expected native focus before opening the scroll toolbar");
            var screen = receiver.Screens.ScreenFromWindow(receiver) ?? throw new IOException("Missing X11 screen");
            var area = screen.Bounds;
            var center = viewer.PointToScreen(new Point(viewer.Bounds.Width/2,viewer.Bounds.Height/2));
            var target = new PixelRect(center.X-260,center.Y-170,520,340);
            var region = new PixelRect(target.X-area.X,target.Y-area.Y,target.Width,target.Height);
            if (!Frame(receiver).Contains(target) || screen.Scaling != 1)
                throw new IOException("Expected a 96 DPI receiver around the selection");
            int lost = 0, targetWheels = 0, panelWheels = 0, polls = 0;
            var deltas = new List<double>();
            var points = new List<PixelPoint>();
            receiver.Deactivated += (_,_) => lost++;
            viewer.AddHandler(InputElement.PointerWheelChangedEvent,(_,e) =>
            {
                targetWheels++;
                deltas.Add(e.Delta.Y);
                points.Add(viewer.PointToScreen(e.GetPosition(viewer)));
            },RoutingStrategies.Tunnel);

            // Keep the real session, panels and command loop. Returning no new
            // frame isolates native input from previously accepted stitch tests.
            using var seed = new SKBitmap(target.Width,target.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            seed.Erase(SKColors.AliceBlue);
            var session = new ScrollSession(seed,false);
            operation = ScrollToolbar.RunSession(session,area,region,area.Size,screen.Scaling,false,null,null,token,
                _ => { polls++; return Task.FromResult<SKBitmap?>(null); });
            bar = app.Windows.Single(w => w.Title == "FlyPin 滚动截图");
            await Wait(() => bar.IsVisible && bar.ClientSize.Width > 0 && polls > 0,"passive toolbar ready");
            var panels = app.Windows.Where(w => w.IsVisible && w != receiver).ToArray();
            foreach (var panel in panels) panel.AddHandler(InputElement.PointerWheelChangedEvent,
                (_,_) => panelWheels++,RoutingStrategies.Tunnel);
            var shades = panels.Where(w => w.Title == "长截图选区外遮罩").ToArray();
            var expected = new PixelRect(target.Right-694,target.Bottom+10,694,44);
            var dimensions = bar.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "dimensions");
            var strip = bar.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Children.Contains(dimensions));
            var controls = strip.Children.Where(c => c.IsVisible).ToArray();
            string Layout() => string.Join(" | ",panels.Select(w => $"{w.Title} {Frame(w)} active={w.IsActive}"));
            Trace($"target={target}, expected={expected}, lost={lost}, "+Layout());
            Check(Frame(bar) == expected && panels.All(w => w.Topmost && !w.ShowActivated && !Frame(w).Intersects(target)) &&
                panels.Count(w => w.Title == "长图预览") == 1 && shades.Length == 4 &&
                shades.All(w => w.Opacity == .47 && area.Contains(Frame(w))) &&
                shades.Sum(w => Frame(w).Width*Frame(w).Height) == area.Width*area.Height-target.Width*target.Height,
                $"F06-03 X11 unobstructed selection {target}, passive preview, 4 shades, bar {Frame(bar)} expected {expected}");
            Check(strip.Orientation == Orientation.Horizontal && controls.Length == 14 &&
                controls[0] is TextBlock { Text:"⠿", Width:17 } && ToolTip.GetTip(controls[0]) as string == "拖动工具栏" &&
                controls[1] == dimensions && dimensions.Text == "520 × 340" && dimensions.Width == 98 &&
                controls[2] is ComboBox { Name:"direction", SelectedIndex:0, Width:96, Height:34 } &&
                controls[3] is CheckBox { Name:"auto", Width:67, Height:34, IsChecked:false } &&
                AutomationProperties.GetName(controls[2]) == "拼接方向" && AutomationProperties.GetName(controls[3]) == "自动滚动",
                "F06-03 grip, persistent dimensions, vertical direction and auto in legacy order");
            string[] names = ["restart","toggleLongPreview","splitPdf","quickLong","ocrLong","pinLong","saveLong",
                "done","copyLong","closeLong"];
            string[] tips = ["重新开始（L）","拼接预览","分片 PDF","快速保存（Ctrl+Shift+S）","识字（Shift+C）",
                "贴图（Ctrl+T）","保存（Ctrl+S）","送到工作台（E）","复制（Ctrl+C）","结束（Esc）"];
            for (int i=0; i<names.Length; i++)
            {
                var button = controls[i+4] as Button ?? throw new IOException("Missing command "+names[i]);
                var xy = button.TranslatePoint(default,bar);
                Check(button.Name == names[i] && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Size == new Size(36,34) && xy == new Point(292+i*40,5) &&
                    button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(p => p.Data != null) &&
                    AutomationProperties.GetName(button) == tips[i] && ToolTip.GetTip(button) as string == tips[i],
                    $"F06-03 {names[i]} {button.Name} at {xy} {button.Bounds.Size} {ToolTip.GetTip(button)}");
            }
            await Snap(bar,"scroll-input-x11");
            async Task Wheel(int code,PixelPoint at)
            {
                Guard();
                if (operation.IsCompleted || !target.Contains(at) || !Frame(receiver).Contains(at) ||
                    panels.Any(w => !w.IsVisible || Frame(w).Intersects(target))) throw new IOException("Wheel target changed");
                var before = viewer.Offset.Y;
                int count = targetWheels;
                // XTEST at desktop coordinates, never direct an event to a window.
                await XInput($"mousemove {at.X} {at.Y} sleep 0.12 click {code}",token);
                Trace($"wheel={code} point={at} offset={before}->{viewer.Offset.Y} events={targetWheels}/{panelWheels} lost={lost}");
                await Wait(() => targetWheels > count && (code == 5 ? viewer.Offset.Y > before : viewer.Offset.Y < before),
                    "X11 receiver did not scroll on wheel "+code);
                Check(targetWheels == count+1 && panelWheels == 0 && points.Last() == at &&
                    Math.Sign(deltas.Last()) == (code == 5 ? -1 : 1),
                    $"F06-03 XTEST button {code} at {at} scrolled receiver {before}->{viewer.Offset.Y} toolbar events={panelWheels}");
            }
            var during = await Active();
            await Wheel(5,center);
            await Wheel(4,new PixelPoint(target.X+35,target.Y+40));
            var after = await Active();
            Check(lost == 0 && during == handle.Handle && after == handle.Handle && receiver.IsActive &&
                viewer.IsKeyboardFocusWithin && panels.All(p => !p.IsActive) && Frame(bar) == expected,
                $"F06-03 unchanged keyboard focus XID={handle.Handle} during={during} after={after} lost={lost} "+Layout());
        }
        finally
        {
            if (bar?.IsVisible == true) bar.Close();
            if (operation != null) { using var unused = await operation.WaitAsync(TimeSpan.FromSeconds(3)); }
            receiver.Close();
        }
    }
}
#endif
