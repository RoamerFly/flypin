#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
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
    internal async Task CheckPinInputX11(IClassicDesktopStyleApplicationLifetime app)
    {
        void Guard()
        {
            // RequirePinXvfb checks github-hosted, X11, FLYPIN_XVFB, the CI
            // output path, the X lock PID, Xvfb -auth and -nolisten tcp.
            RequirePinXvfb();
            if (!RecordingHost.LocalX11 || app.MainWindow != this || canReactivate || IsVisible ||
                tray != null || registered.Count != 0 || Portable.Data != Path.Combine(Root,"env","data"))
                throw new IOException("Expected the isolated GitHub X11 desktop");
        }
        Guard();
        bool unlocked = Environment.GetEnvironmentVariable("FLYPIN_PIN_INPUT_X11") switch
        {
            "unlocked" => true,
            null or "locked" => false,
            _ => throw new ArgumentException("Unknown X11 pin input scenario")
        };
        if (pins.Count != 0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an empty pin session");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = timeout.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        void Trace(string text) => File.AppendAllText(Path.Combine(Root,"steps.txt"),text+"\n");
        static PixelPoint Middle(Control view) =>
            view.PointToScreen(new Point(view.Bounds.Width/2,view.Bounds.Height/2));
        static PixelRect Area(Control view) =>
            new(view.PointToScreen(default),PixelSize.FromSize(view.Bounds.Size,TopLevel.GetTopLevel(view)!.RenderScaling));
        var under = new int[2];
        var over = new int[2];
        var cells = new Grid { ColumnDefinitions = new("*,*") };
        for (int i = 0; i < 2; i++)
        {
            int slot = i;
            var button = new Button { Content = $"Receiver {i+1}",HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch };
            button.Click += (_,_) => under[slot]++;
            Grid.SetColumn(button,i);
            cells.Children.Add(button);
        }
        var receiver = new Window { Content = cells, Title = "FlyPin X11 input fixture", Width = 880,Height = 490,
            WindowDecorations = WindowDecorations.None,CanResize = false,WindowStartupLocation = WindowStartupLocation.CenterScreen };

        // No --window and no XSendEvent. XTEST moves the actual Xvfb pointer
        // and the server decides which surface receives each press/release.
        async Task Pointer(PixelPoint point,bool click)
        {
            Guard();
            if (unlocked && DesktopCapture.PinFixturePointer().Down)
                throw new IOException("Button still down before move to "+point);
            if (!receiver.IsVisible || !Area(receiver).Contains(point))
                throw new IOException("Input outside fixture "+point);
            var info = new ProcessStartInfo("/usr/bin/xdotool") { UseShellExecute = false,
                ArgumentList = { "mousemove",point.X.ToString(),point.Y.ToString() } };
            if (click)
                foreach (var part in new[] { "sleep","0.08","mousedown","1","sleep","0.10","mouseup","1" })
                    info.ArgumentList.Add(part);
            using var tool = Process.Start(info) ?? throw new IOException("Missing XTEST driver");
            try { await tool.WaitForExitAsync(token); }
            finally { if (!tool.HasExited) { tool.Kill(); await tool.WaitForExitAsync(); } }
            if (tool.ExitCode != 0) throw new IOException("XTEST driver rejected "+point);
            if (unlocked) await Wait(() => DesktopCapture.PinFixturePointer() == (point,false),
                "XTEST did not settle at "+point+" with button up");
        }
        static void Pass(PinWindow pin)
        {
            var menu = ((Border)pin.Content!).ContextMenu!;
            var more = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "更多操作");
            more.Items.OfType<MenuItem>().Single(i => i.Header as string == "鼠标穿透")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        try
        {
            receiver.Show();
            await Wait(() => receiver.IsActive && cells.Children.All(b => b.Bounds.Width >= 320),"receiver layout");
            var at = cells.Children.Select(Middle).ToArray();
            var pair = new PinWindow[2];
            for (int i = 0; i < 2; i++)
            {
                using var pixels = new SKBitmap(250,160,SKColorType.Bgra8888,SKAlphaType.Premul);
                pixels.Erase(i == 0 ? SKColors.Teal : SKColors.Coral);
                PinSelection(pixels,new PixelRect(at[i].X-125,at[i].Y-80,250,160),[],null);
                int slot = i;
                var pin = pair[i] = pins.Single(p => i == 0 || p != pair[0]);
                pin.ApplyPreferences(pinSession with { PinOpacity = i == 0 ? 74 : 35 });
                // Ordinary left presses on an unlocked pin start a native WM
                // drag. Use the real lock command to isolate click routing from
                // Openbox's pending move when the pointer travels to the peer.
                if (!unlocked) InkUndoCase.KeyPress(pin,Key.L);
                pin.AddHandler(InputElement.PointerPressedEvent,(_,e) =>
                {
                    if (e.GetCurrentPoint(pin).Properties.IsLeftButtonPressed) over[slot]++;
                },RoutingStrategies.Tunnel);
            }
            var first = pair[0];
            var second = pair[1];
            // FixtureAbove uses _NET_CLIENT_LIST_STACKING, independent of
            // ShapeInput. A lowered window must never count as pass-through.
            bool Stacked(int i) => DesktopCapture.FixtureAbove(pair[i],receiver,at[i]);
            bool Above(int i) => pair[i].IsVisible && Area(pair[i]).Contains(at[i]) &&
                !Area(pair[1-i]).Contains(at[i]) && Area(cells.Children[i]).Contains(at[i]) && Stacked(i);
            await Wait(() => Above(0) && Above(1),"two pins stacked above separate buttons");
            await Task.Delay(130,token);
            var positions = (first.Position,second.Position);
            bool Stationary() => positions == (first.Position,second.Position);
            string Counts() => $"pin={over[0]},{over[1]} receiver={under[0]},{under[1]}";
            string Details(int i) => $"{Counts()} original={positions} now=({first.Position};{second.Position}) "+
                $"target={at[i]} client={Area(pair[i])} peer={Area(pair[1-i])} button={Area(cells.Children[i])} "+
                $"visible={pair[i].IsVisible} topmost={pair[i].Topmost} stacked={Stacked(i)} "+
                $"input={pair[i].IsHitTestVisible} listIndex={pins.IndexOf(pair[i])}";
            async Task CheckPlacement(int i,string phase)
            {
                // Openbox announces activation and restacking separately. Wait
                // only for geometry and stack data, never repeat the click.
                for (int n=0; n<20 && (!Stationary() || !Above(i)); n++) await Task.Delay(25,token);
                if (Stationary() && Above(i)) return;
                var error = $"F04-15 {phase} placement: "+Details(i);
                Trace(error);
                throw new IOException(error);
            }
            async Task Settle(string phase)
            {
                // Require five consecutive observations of the expected pair
                // and stacking after Openbox has processed the release.
                int stable = 0;
                for (int n=0; n<42; n++)
                {
                    await Task.Delay(40,token);
                    if (!DesktopCapture.PinFixturePointer().Down && Stationary() && Above(0) && Above(1))
                    {
                        if (++stable == 5) return;
                    }
                    else stable = 0;
                }
                var error = $"{phase} pointer={DesktopCapture.PinFixturePointer()} {Details(0)} / {Details(1)}";
                Trace(error);
                throw new IOException(error);
            }
            async Task PressUnlocked(int i,PixelPoint? dragTo = null)
            {
                var start = at[i];
                await Pointer(start,false);
                await Wait(() => pair[i].IsPointerOver,"pointer outside unlocked pin "+i);
                await Settle("before unlocked press "+i);
                int old = over[i];
                // A normal click starts BeginMoveDrag too. Wait for the client
                // to receive the press and hand it to the WM before releasing.
                try
                {
                    Guard();
                    await XInput("mousedown 1",token);
                    await Wait(() => over[i] == old+1,"unlocked pin did not receive press "+i);
                    await Task.Delay(150,token);
                    if (DesktopCapture.PinFixturePointer() != (start,true))
                        throw new IOException("Unexpected state after press: "+DesktopCapture.PinFixturePointer());
                    if (dragTo is { } end)
                    {
                        if (!Area(cells.Children[i]).Contains(end) || Area(pair[i]).Contains(end))
                            throw new IOException("Drag must end on the same receiver, outside the original pin");
                        for (int step=1; step<=6; step++)
                        {
                            var next = new PixelPoint(start.X+(end.X-start.X)*step/6,start.Y+(end.Y-start.Y)*step/6);
                            Guard();
                            await XInput($"mousemove {next.X} {next.Y}",token);
                            await Task.Delay(55,token);
                            if (DesktopCapture.PinFixturePointer() != (next,true))
                                throw new IOException("X11 drag lost button or missed "+next);
                        }
                        Trace($"drag {start} -> {end} before release {Details(i)}");
                    }
                }
                finally
                {
                    Guard();
                    using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await XInput("mouseup 1",release.Token);
                }
                await Wait(() => DesktopCapture.PinFixturePointer() == (dragTo ?? start,false),
                    "Openbox button release missing "+i);
            }
            async Task Hit(int i,bool pass,string step)
            {
                await CheckPlacement(i,"before "+step);
                int total = over.Sum()+under.Sum();
                var expected = pass ? under : over;
                int next = expected[i]+1;
                Trace($"{step} before {Details(i)}");
                if (unlocked && !pass) await PressUnlocked(i);
                else await Pointer(at[i],true);
                if (unlocked) await Settle("after "+step);
                Trace($"{step} after {Details(i)}");
                await Wait(() => over.Sum()+under.Sum() > total,"No X11 click delivered: "+step+" "+Details(i));
                await CheckPlacement(i,"after "+step);
                Check(expected[i] == next && over.Sum()+under.Sum() == total+1,
                    $"F04-15 XTEST {step} at {at[i]} {Counts()}");
            }
            await Hit(0,false,unlocked ? "unlocked left initially" : "left initially");
            if (unlocked) await Task.Delay(550,token);
            await Hit(1,false,unlocked ? "unlocked right initially" : "right initially");
            if (unlocked)
            {
                await Task.Delay(550,token);
                var delta = new PixelPoint(54,120);
                var destination = at[0]+delta;
                var wanted = first.Position+delta;
                await PressUnlocked(0,destination);
                // Only change the expectations. The application's actual pin
                // position comes exclusively from the native Openbox drag.
                at[0] = destination;
                positions = (wanted,positions.Item2);
                await Settle("after native drag");
                Check(Stationary() && over.SequenceEqual([2,1]) && under.SequenceEqual([0,0]) &&
                    first.Opacity == .74 && second.Opacity == .35,
                    $"F04-15 unlocked drag by {delta} reached {wanted}, peer stayed put, {Counts()}");
                Pass(first);
                Check(!first.IsHitTestVisible && second.IsHitTestVisible && first.Opacity == .5 && second.Opacity == .35,
                    "F04-15 only relocated pin passes through");
                await Hit(0,true,"unlocked through at new position");
            }
            else
            {
                Pass(first);
                Pass(second);
                Check(!first.IsHitTestVisible && !second.IsHitTestVisible && first.Opacity == .5 && second.Opacity == .35,
                    "F04-15 two pins above real receivers, opacity capped independently");
                await Hit(0,true,"left through");
                await Hit(1,true,"right through");
            }

            Window? Bar(PinWindow pin) => pin.OwnedWindows.SingleOrDefault(w => w.IsVisible && w.Title == "退出鼠标穿透");
            await Pointer(receiver.PointToScreen(new Point(40,40)),false);
            await Wait(() => Bar(first) == null && Bar(second) == null,"leave pins before edge hover");
            await Pointer(first.PointToScreen(new Point(22,15)),false);
            Button? Exit() => Bar(first)?.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Content as string == "退出鼠标穿透");
            await Wait(() => Exit() is { Bounds.Width: > 0 } && Bar(second) == null,"natural X11 edge hover");
            // Leave the pointer at the edge until the timer has placed the
            // mapped bar. Then verify hover on its button before pressing it.
            await Task.Delay(160,token);
            var done = Exit() ?? throw new IOException("Exit bar did not remain at hovered edge: "+Details(0));
            var target = Middle(done);
            Trace($"hover bar {Area(Bar(first)!)} exit button {Area(done)} target {target}");
            await Pointer(target,false);
            await Wait(() => Bar(first)?.IsPointerOver == true && done.IsPointerOver && Area(done).Contains(target),
                "X11 pointer did not reach exit button at "+target);
            await Pointer(target,true);
            await Wait(() => first.IsHitTestVisible && Bar(first) == null,"physical click on edge exit");
            if (unlocked)
            {
                await Settle("after unlocked edge exit");
                await Hit(0,false,"unlocked recovered at new position");
                Check(first.IsHitTestVisible && second.IsHitTestVisible && Stationary() &&
                    first.Opacity == .74 && second.Opacity == .35 &&
                    over.SequenceEqual([3,1]) && under.SequenceEqual([1,0]),
                    $"F04-15 unlocked edge restored opacity at {positions}, {Counts()}");
                return;
            }
            Check(first.Opacity == .74 && second.Opacity == .35 && !second.IsHitTestVisible && Stationary(),
                "F04-15 edge action restores left only at original position and opacity");
            await Hit(0,false,"left recovered by edge");
            await Hit(1,true,"right still through");

            Pass(first);
            var batch = BuildClassicTrayMenu().Items.OfType<NativeMenuItem>()
                .Single(i => i.IsVisible && i.IsEnabled && i.Header == "退出全部贴图的鼠标穿透");
            typeof(NativeMenuItem).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(m => m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(batch,null);
            await Wait(() => first.IsHitTestVisible && second.IsHitTestVisible && Bar(first) == null && Bar(second) == null,
                "tray batch recovery");
            await Hit(0,false,"left after tray");
            await Hit(1,false,"right after tray");
            Check(first.Opacity == .74 && second.Opacity == .35 && Stationary() &&
                over.SequenceEqual([3,2]) && under.SequenceEqual([1,2]),
                "F04-15 tray command restores both positions and opacities, eight X11 clicks "+Counts());
        }
        finally
        {
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            receiver.Close();
        }
    }
}

internal static partial class DesktopCapture
{
    internal static (PixelPoint Point,bool Down) PinFixturePointer()
    {
        SaveWindow.RequirePinXvfb();
        if (!RecordingHost.LocalX11) throw new IOException("Expected the isolated X11 test");
        var display = XOpenDisplay(0);
        if (display == 0) throw new IOException("Missing Xvfb");
        try
        {
            if (XQueryPointer(display,XDefaultRootWindow(display),out _,out _,out int x,out int y,
                out _,out _,out uint mask) == 0) throw new IOException("Xvfb pointer unavailable");
            return (new PixelPoint(x,y),(mask & (1u<<8)) != 0);
        }
        finally { XCloseDisplay(display); }
    }
}
#endif
