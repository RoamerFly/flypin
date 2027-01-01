using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyMacMultiLive(CancellationToken token)
    {
        var displays=DesktopCapture.Displays(Screens,false).Areas;
        var side=displays.Single(a=>a.Width==390 && a.Height==840 && a.Position!=default);
        var crop=new PixelRect(86,180,152,100);
        var first=new PixelRect(side.X+38,side.Y+110,256,190);
        var moved=new PixelRect(side.X+72,side.Y+425,256,190);
        static MenuItem Item(ContextMenu menu,string label) =>
            menu.Items.OfType<MenuItem>().Single(x=>x.Header as string==label);

        bool multi=Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="livemulti";
        bool focusOnly=multi || Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="livefocus";
        foreach (string route in focusOnly ? new[]{"focus"} : new[]{"freeze","menu","minimize","replace"})
        {
            using var peer=Process.Start(new ProcessStartInfo(Path.Combine(Directory.GetCurrentDirectory(),"mac-peer")) {
                UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true
            }) ?? throw new IOException("Cannot start AppKit live source");
            int original=0;
            string phase="ready";
            void Require(bool ok,string detail)
            {
                if (!ok) throw new IOException($"{route}/{phase} {detail} pins={pins.Count} capturing={capturing} status={Message.Text}");
            }
            async Task Wait(Func<bool> ready,string step)
            {
                long end=Environment.TickCount64+6000;
                while (!ready())
                {
                    Require(Environment.TickCount64<end,step);
                    await Task.Delay(45,token);
                }
            }
            async Task Change(string request)
            {
                phase=request;
                if (request!="ready") await peer.StandardInput.WriteLineAsync(request);
                var line=await peer.StandardOutput.ReadLineAsync(token);
                Console.WriteLine($"live {route} {line}");
                if (line?.Split(' ') is not [var cmd,var initial,var current,var cover,var mini] || cmd!=request)
                    throw new IOException("AppKit command failed: "+request);
                if (original==0) original=int.Parse(initial);
                var windows=new Dictionary<int,SnapWindow>();
                MacPointer.WindowBoxes(windows);
                var visible=windows.Values.Where(w=>w.ProcessId==peer.Id).ToArray();
                Require(original>0 && original==int.Parse(initial) && !peer.HasExited,"lost AppKit identity");
                if (request=="minimize")
                {
                    Require(mini=="1" && !visible.Any(w=>w.Handle==original),"expected miniaturized source");
                    return;
                }
                int id=int.Parse(current);
                Require(id>0 && (request=="replace" ? id!=original && !visible.Any(w=>w.Handle==original) : id==original),
                    "unexpected source identity");
                Require(visible.Single(w=>w.Handle==id).Bounds==(request=="ready" ? first : moved),"unexpected window frame");
                if (request=="sibling")
                {
                    var sibling=visible.Single(w=>w.Handle==int.Parse(cover));
                    Require(visible.Length==2 && visible[0]==sibling && sibling.Handle!=id &&
                        sibling.Bounds==new PixelRect(moved.X,moved.Y-28,moved.Width,moved.Height),"wrong overlapping sibling");
                }
                if (request=="cover")
                {
                    var overlay=visible.Single(w=>w.Handle==int.Parse(cover)).Bounds;
                    Require(overlay.Contains(new PixelPoint(moved.X+110,moved.Y+130)),"no overlapping cover");
                    using var area=await DesktopCapture.Grab(new PixelRect(moved.X+104,moved.Y+122,12,12),true,token)
                        ?? throw new IOException("Missing visible overlap");
                    var c=area.GetPixel(6,6);
                    Require(c.Red>170 && c.Blue>170 && c.Green<90,"cover is not magenta "+c);
                }
            }
            try
            {
                await Change("ready");
                using var initial=await DesktopCapture.Grab(new PixelRect(side.X+crop.X,side.Y+crop.Y,crop.Width,crop.Height),true,token)
                    ?? throw new IOException("Screen crop failed");
                var scene=await SnapTargets.Read(side,side.Size,token,false);
                var target=scene.RecordingTarget(crop) ?? throw new IOException("No active window binding");
                Require(target.Window.Handle==original && target.Window.Process==peer.Id,"wrong initial window");
                var anchor=new ReviewAnchor(side,side.Size,crop,ReviewAnchor.CurrentBackend) { ActiveWindow=target };
                SetSource(initial.Copy(),anchor:anchor);
                if (!IsVisible) Show();
                Activate();
                await pendingPreview.WaitAsync(token);
                var button=workbenchCommands["长截图 / 录屏…"];
                await Wait(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"workbench");
                button.BringIntoView();
                var menu=BuildMediaMenu();
                var live=Item(menu,"实时窗口贴图");
                menu.Open(button);
                try
                {
                    await Wait(()=>live.IsEffectivelyVisible && live.IsEffectivelyEnabled && live.Bounds.Width>0,"live action");
                    live.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { if (menu.IsOpen) menu.Close(); }
                await Wait(()=>pins.Count==1 && pins.Single().IsLive,"missing live frame");
                var pin=pins.Single();
                using var reader=Process.GetProcessById(int.Parse(File.ReadAllText("reader.pid")));
                var popup=((Border)pin.Content!).ContextMenu!;
                var freeze=Item(popup,"转为图片贴图");
                Require(pin.IsVisible && freeze.IsVisible && !reader.HasExited && CurrentReviewAnchor()==anchor &&
                    Message.Text=="正在共享所选窗口 · 按 F 定格，关闭贴图停止共享。","missing live state");
                SKColor[] Check(bool red)
                {
                    using var image=SKBitmap.Decode(pin.LivePng());
                    Require(image.Width==152 && image.Height==100,$"crop {image.Width}x{image.Height}");
                    var pixels=image.Pixels;
                    for(int i=0;i<pixels.Length;i++)
                    {
                        var c=pixels[i];
                        int x=i%152;
                        if (x is >=78 and <=81) continue; // ScreenCaptureKit can interpolate at the stripe boundary.
                        bool valid=x>81 ? c.Green>170 && c.Red<90 && c.Blue<90 :
                            red ? c.Red>170 && c.Green<90 && c.Blue<90 : c.Blue>170 && c.Red<90 && c.Green<90;
                        if (!valid) Require(false,$"pixel {x},{i/152}={c}, red={red}");
                    }
                    return pixels;
                }
                if (focusOnly)
                {
                    var more=Item(popup,"更多操作");
                    var focus=more.Items.OfType<MenuItem>().Single(x=>x.Header as string=="切回源窗口");
                    async Task InvokeFocus()
                    {
                        pin.Activate();
                        await Wait(()=>pin.IsActive,"inactive pin");
                        popup.Open((Border)pin.Content!);
                        try
                        {
                            await Wait(()=>more.IsEffectivelyVisible && more.Bounds.Width>0,"more menu");
                            more.IsSubMenuOpen=true;
                            await Wait(()=>focus.IsEffectivelyVisible && focus.IsEffectivelyEnabled && focus.Bounds.Width>0,"focus menu");
                            focus.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        }
                        finally { if (popup.IsOpen) popup.Close(); }
                    }
                    async Task<string> State()
                    {
                        await peer.StandardInput.WriteLineAsync("focus");
                        return await peer.StandardOutput.ReadLineAsync(token) ?? "peer closed";
                    }
                    await InvokeFocus();
                    await Wait(()=>Message.Text=="无法切回源窗口，请手动切换到原窗口。","ambiguous source not rejected");
                    var before=await State();
                    Require(before.StartsWith("focus 0 ") && before.EndsWith($" {Environment.ProcessId}"),"wrong focus "+before);
                    await Change("move");
                    if (multi)
                    {
                        await Change("sibling");
                        bool trusted=MacPointer.CanReadControls();
                        Console.WriteLine($"MULTI F04-34 multi preflight AX={trusted} peer={peer.Id} source={original}");
                        Report("测试切回同名窗口");
                        await InvokeFocus();
                        await Task.Delay(750,token);
                        var current=await State();
                        Require(!reader.HasExited && pin.IsLive,"reader stopped");
                        if (!trusted)
                        {
                            Require(current.StartsWith("focus 0 ") && current.EndsWith($" {Environment.ProcessId}") &&
                                Message.Text=="无法切回源窗口，请手动切换到原窗口。","unexpected activation "+current);
                            Console.WriteLine($"MULTI F04-34 MULTI DENIED AX unavailable, exact-overlap and distinct sibling both refused, {current}");
                            continue;
                        }
                        Require(current==$"focus 1 {original} {peer.Id}" &&
                            Message.Text!="无法切回源窗口，请手动切换到原窗口。","trusted focus failed "+current);
                        Console.WriteLine($"MULTI F04-34 MULTI PASS exact overlap rejected, moved behind same-name sibling, {current}");
                        continue;
                    }
                    await Change("single");
                    await InvokeFocus();
                    await Task.Delay(650,token);
                    var after=await State();
                    Require(after==$"focus 1 {original} {peer.Id}" && !reader.HasExited && pin.IsLive,"failed focus "+after);
                    Console.WriteLine($"MULTI F04-34 FOCUS PASS blocked sibling {before}, activated source {after}, live reader={reader.Id}");
                    continue;
                }
                Check(false);
                await Change("move");
                await Wait(()=>pin.LiveReplacements>0,"missing change on move");
                var expected=Check(true);
                bool manual=route is "freeze" or "menu";
                if (manual)
                {
                    await Change("cover");
                    int replacements=pin.LiveReplacements;
                    await Change("repaint");
                    await Wait(()=>pin.LiveReplacements>replacements,"occluded source did not repaint");
                    expected=Check(false);
                    Require(pin.IsLive && !reader.HasExited,"sharing stopped behind cover");
                    pin.Activate();
                    await Wait(()=>pin.IsActive,"pin activation");
                    if (route=="freeze") await MacMulti.Key(pin,3);
                    else
                    {
                        popup.Open((Border)pin.Content!);
                        try
                        {
                            await Wait(()=>freeze.IsEffectivelyVisible && freeze.IsEffectivelyEnabled && freeze.Bounds.Width>0,"freeze action");
                            freeze.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        }
                        finally { if (popup.IsOpen) popup.Close(); }
                    }
                }
                else await Change(route);
                await Wait(()=>!pin.IsLive && reader.HasExited,"live reader has not stopped");
                if (manual) await Change("repaint");
                await Task.Delay(220,token);
                Require(pin.IsVisible && !freeze.IsVisible && pin.Title?.Contains(" · 实时")==false &&
                    expected.SequenceEqual(Check(!manual)),"last frame changed");
                Require(manual ? Message.Text=="已停止窗口共享，保留最后一帧。" :
                    Message.Text?.StartsWith("已保留最后一帧。")==true && Message.Text.Contains("重新选择"),"missing end status");
                Console.WriteLine($"MULTI F04-34 {route} peer={peer.Id}/{original} moved, reader={reader.Id} exited, 15200 pixels retained, {Message.Text}");
            }
            finally
            {
                foreach(var pin in pins.ToArray()) pin.ExitSession(false);
                peer.StandardInput.Close();
                try { await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { if (!peer.HasExited) peer.Kill(); }
            }
        }
        if (!focusOnly) Console.WriteLine($"MULTI F04-34 PASS {side} AppKit + ScreenCaptureKit, covered source repaint, F, context menu, minimize and replacement");
    }
}
