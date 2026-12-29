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
            for (int i = 0; i < 2; i++)
            {
                using var pixels = new SKBitmap(250,160,SKColorType.Bgra8888,SKAlphaType.Premul);
                pixels.Erase(i == 0 ? SKColors.Teal : SKColors.Coral);
                PinSelection(pixels,new PixelRect(at[i].X-125,at[i].Y-80,250,160),[],null);
                int slot = i;
                var pin = pins[i];
                pin.ApplyPreferences(pinSession with { PinOpacity = i == 0 ? 74 : 35 });
                pin.AddHandler(InputElement.PointerPressedEvent,(_,e) =>
                {
                    if (e.GetCurrentPoint(pin).Properties.IsLeftButtonPressed) over[slot]++;
                },RoutingStrategies.Tunnel);
            }
            var first = pins[0];
            var second = pins[1];
            bool Above(int i) => pins[i].IsVisible && Area(pins[i]).Contains(at[i]) &&
                !Area(pins[1-i]).Contains(at[i]) && Area(cells.Children[i]).Contains(at[i]) &&
                DesktopCapture.FixtureAbove(pins[i],receiver,at[i]);
            await Wait(() => Above(0) && Above(1),"two pins stacked above separate buttons");
            var positions = (first.Position,second.Position);
            bool Stationary() => positions == (first.Position,second.Position);
            string Counts() => $"pin={over[0]},{over[1]} receiver={under[0]},{under[1]}";
            async Task Hit(int i,bool pass,string step)
            {
                if (!Stationary() || !Above(i)) throw new IOException("Fixture moved before "+step);
                int total = over.Sum()+under.Sum();
                var expected = pass ? under : over;
                int next = expected[i]+1;
                Trace($"{step} at {at[i]} before {Counts()}");
                await Pointer(at[i],true);
                await Wait(() => over.Sum()+under.Sum() > total,"No X11 click delivered: "+step+" "+Counts());
                Check(expected[i] == next && over.Sum()+under.Sum() == total+1 && Stationary() && Above(i),
                    $"F04-15 XTEST {step} at {at[i]} {Counts()}");
            }
            await Hit(0,false,"left initially");
            await Hit(1,false,"right initially");
            Pass(first);
            Pass(second);
            Check(!first.IsHitTestVisible && !second.IsHitTestVisible && first.Opacity == .5 && second.Opacity == .35,
                "F04-15 two pins above real receivers, opacity capped independently");
            await Hit(0,true,"left through");
            await Hit(1,true,"right through");

            Window? Bar(PinWindow pin) => pin.OwnedWindows.SingleOrDefault(w => w.IsVisible && w.Title == "退出鼠标穿透");
            await Pointer(receiver.PointToScreen(new Point(40,40)),false);
            await Wait(() => Bar(first) == null && Bar(second) == null,"leave pins before edge hover");
            await Pointer(first.PointToScreen(new Point(22,15)),false);
            Button? Exit() => Bar(first)?.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Content as string == "退出鼠标穿透");
            await Wait(() => Exit() is { Bounds.Width: > 0 } && Bar(second) == null,"natural X11 edge hover");
            var done = Exit()!;
            var target = Middle(done);
            Trace($"hover bar {Bar(first)!.Position} exit button {target}");
            await Pointer(target,true);
            await Wait(() => first.IsHitTestVisible && Bar(first) == null,"physical click on edge exit");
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
#endif
