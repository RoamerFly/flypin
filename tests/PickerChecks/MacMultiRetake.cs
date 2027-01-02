using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal void SendRetakeDrag(PixelRect expected)
    {
        if (snapHit!=null || recalled!=expected)
            throw new IOException($"Expected free drag {expected}, got {MultiState} snap={snapHit}");
        var edit=toolButtons[RegionAction.Edit];
        if (!edit.IsEffectivelyVisible || !edit.IsEffectivelyEnabled) throw new IOException("Inactive workbench action");
        edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}

public partial class SaveWindow
{
    internal async Task VerifyMacRetake(CancellationToken token)
    {
        var displays = DesktopCapture.Displays(Screens,false).Areas;
        var side = displays.Single(a=>a.Width==390 && a.Height==840);
        var primary = displays.Single(a=>a.Position==default);
        if (displays.Length!=2 || side==primary || side.Intersects(primary)) throw new IOException("Invalid secondary screen");
        var start = new PixelRect(38,110,256,190);
        var moved = new PixelRect(72,425,256,190);
        PixelRect Crop(PixelRect box) => new(box.X+48,box.Y+70,152,100);
        PixelRect Global(PixelRect box) => new(box.X+side.X,box.Y+side.Y,box.Width,box.Height);
        using var peer = Process.Start(new ProcessStartInfo(Path.Combine(Directory.GetCurrentDirectory(),"mac-peer")) {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true
        }) ?? throw new IOException("No AppKit client");
        string phase = "initial";
        void Require(bool ok,string detail)
        {
            if (!ok) throw new IOException($"{phase}: {detail}, {side} status={Message.Text}");
        }
        async Task Wait(Func<bool> ready,string detail)
        {
            long until = Environment.TickCount64+5500;
            while (!ready())
            {
                Require(Environment.TickCount64<until,detail);
                await Task.Delay(40,token);
            }
        }
        int original=0;
        async Task Change(string command)
        {
            phase=command;
            if (command!="ready") await peer.StandardInput.WriteLineAsync(command);
            var line=await peer.StandardOutput.ReadLineAsync(token);
            Console.WriteLine("peer "+line);
            if (line?.Split(' ') is not [var action,var prior,var current,var cover,var mini] || action!=command)
                throw new IOException("Missing native reply "+command);
            if (original==0) original=int.Parse(prior);
            var windows = new Dictionary<int,SnapWindow>();
            MacPointer.WindowBoxes(windows);
            var live = windows.Values.Where(w=>w.ProcessId==peer.Id).ToArray();
            Require(original>0 && original==int.Parse(prior) && !peer.HasExited,"native identity lost");
            if (command=="minimize")
            {
                Require(mini=="1" && !live.Any(w=>w.Handle==original),"window did not minimize");
                return;
            }
            int id=int.Parse(current);
            Require(id>0 && (command=="replace" ? id!=original : id==original),"unexpected client change");
            var expected = Global(command=="ready" ? start : command=="resize" ? new(moved.X,moved.Y,280,190) : moved);
            var actual = live.Single(w=>w.Handle==id).Bounds;
            Require(actual==expected,$"window actual={actual} expected={expected}");
            if (command=="cover") Require(live.Any(w=>w.Handle==int.Parse(cover) &&
                w.Bounds.Intersects(Global(Crop(moved)))),"missing covering window");
        }
        async Task<SKBitmap> Sample(PixelRect local)
        {
            var frame = await DesktopCapture.Grab(Global(local),true,token) ?? throw new IOException("No display crop");
            Require(frame.Width==152 && frame.Height==100 && frame.GetPixel(10,10)!=frame.GetPixel(135,10),
                "two-colour native crop missing");
            return frame;
        }
        async Task Click(string name)
        {
            var button=workbenchCommands[name];
            await Wait(()=>button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width>0,name);
            button.BringIntoView();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>!savingBaseline && !capturing && IsVisible,name+" did not finish");
        }
        async Task DragRetake(SKBitmap before)
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
                throw new IOException("No desktop");
            var desktop=DesktopCapture.Combined(displays);
            var frame=MacPointer.CombinedFrame(displays,out var expanded) ?? throw new IOException("No combined frame");
            var area=expanded.Contains(side) ? side : desktop;
            PixelRect Local(PixelRect box)=>MacPointer.DisplayPixels(area,area.Size,Global(Crop(box)));
            var box=Global(Crop(start));
            var selection=MacPointer.DisplayPixels(desktop,frame,box);
            await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
            var capture=Capture(cancel:token);
            Window? Selector()=>app.Windows.SingleOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
            await Wait(()=>Selector() is { IsActive:true,ClientSize.Width:>300 } || capture.IsCompleted,"wait for picker");
            if (capture.IsCompleted) { await capture; throw new IOException("Picker closed before drag"); }
            await Task.Delay(300,token);
            var picker=Selector()!.GetVisualDescendants().OfType<RegionPicker>().Single();
            Require(picker.MultiState is { Combined:true } state && state.Area==desktop && state.Pixels==frame,
                "expected combined picker "+picker.MultiState);
            await MacMulti.Mouse(5,box.Right,box.Bottom);
            await MacMulti.Mouse(1,box.Right,box.Bottom);
            try
            {
                await MacMulti.Mouse(6,box.X+box.Width/2,box.Y+box.Height/2);
                await MacMulti.Mouse(6,box.X,box.Y);
            }
            finally { await MacMulti.Mouse(2,box.X,box.Y); }
            await Task.Delay(200,token);
            picker.SendRetakeDrag(selection);
            await capture.WaitAsync(token);
            var first=CurrentReviewAnchor();
            Require(first?.Display==area && first.Selection==Local(start) && first.ActiveWindow?.Window.Handle==original &&
                first.ActiveWindow.Window.Process==peer.Id && source!=null && source.Pixels.SequenceEqual(before.Pixels),
                $"wrong workbench source {first?.Selection} {first?.ActiveWindow?.Window}");
            Position=new PixelPoint(10,40);
            await MacMulti.Mouse(5,primary.Width/2,primary.Height/2);
            await pendingPreview.WaitAsync(token);
            await Change("move");
            using var expected=await Sample(Crop(moved));
            Require(expected.GetPixel(10,10)!=before.GetPixel(10,10),"native source did not change");
            await Click("复拍原位置");
            var latest=CurrentReviewAnchor();
            using var after=workbenchAfter==null ? null : SKBitmap.Decode(workbenchAfter);
            Require(latest?.Display==area && latest.Selection==Local(moved) && latest.ActiveWindow?.Window==first!.ActiveWindow!.Window &&
                comparisonView!=null && after!=null && after.Pixels.SequenceEqual(expected.Pixels),
                $"wrong retake {latest?.Selection} {latest?.ActiveWindow?.Window}");
            Console.WriteLine($"MULTI F05-18 PASS drag {box} -> {Global(Crop(moved))}, PID {peer.Id} NSWindow {original}, 15200 exact pixels per frame");
        }
        try
        {
            await Change("ready");
            using var initial=await Sample(Crop(start));
            if (Environment.GetEnvironmentVariable("FLYPIN_MAC_RETAKE_DRAG")=="1")
            {
                await DragRetake(initial);
                return;
            }
            var scene=await SnapTargets.Read(side,side.Size,token,false);
            var target=scene.RecordingTarget(Crop(start)) ?? throw new IOException("No AppKit window binding");
            Require(target.Window.Handle==original && target.Window.Process==peer.Id,"wrong initial PID or window");
            var anchor=new ReviewAnchor(side,side.Size,Crop(start),ReviewAnchor.CurrentBackend) { ActiveWindow=target };
            SetSource(initial.Copy(),anchor:anchor);
            Show();
            Activate();
            await pendingPreview.WaitAsync(token);
            workbenchNote!.Text="副屏窗口对照";
            await Click("保存为基准");
            Require(baselineStored && File.Exists(LegacyReview.BaselinePath),"baseline was not saved");
            await Change("move");
            using var expected=await Sample(Crop(moved));
            Require(expected.GetPixel(10,10)!=initial.GetPixel(10,10),"new window content missing");
            await Click("复拍原位置");
            var latest=CurrentReviewAnchor();
            Require(latest?.Display==side && latest.Selection==Crop(moved) && latest.ActiveWindow?.Window==target.Window &&
                comparisonView!=null && workbenchAfter!=null,"lost original binding");
            var stored=LegacyReview.Inspect(LegacyReview.BaselinePath).WorkbenchData();
            var saved=ReviewAnchor.Read(stored.Seed.Info,displays);
            using var actual=SKBitmap.Decode(stored.After);
            Require(saved.Display==side && saved.Selection==Crop(moved) && saved.NeedsWindow &&
                actual.Width==152 && actual.Height==100 && actual.Pixels.SequenceEqual(expected.Pixels),"wrong saved comparison");
            var bytes=File.ReadAllBytes(LegacyReview.BaselinePath);
            var comparison=workbenchAfter;
            Console.WriteLine($"Moved to {Global(Crop(moved))} with 15200 exact pixels");
            foreach (var request in new[] {"cover","resize","minimize","replace"})
            {
                await Change(request);
                Activate();
                workbenchNote.Focus();
                await Wait(()=>IsActive && workbenchNote.IsKeyboardFocusWithin,"focus before retake");
                Report("");
                await Click("复拍原位置");
                await Wait(()=>IsActive && workbenchNote.IsKeyboardFocusWithin,"focus after retake");
                var message=Message.Text ?? "";
                Console.WriteLine(request+" "+message);
                Require(message.Contains("复拍失败") && (request switch {
                    "cover" => message.Contains("遮挡"),
                    "resize" => message.Contains("尺寸"),
                    _ => message.Contains("未找到") || message.Contains("最小化")
                }),"missing rejection");
                Require(CurrentReviewAnchor()==latest && workbenchAfter==comparison && workbenchNote.Text=="副屏窗口对照" &&
                    File.ReadAllBytes(LegacyReview.BaselinePath).SequenceEqual(bytes),"changed original after rejection");
            }
            Console.WriteLine($"MULTI F05-18 PASS display={side} {Global(Crop(start))} -> {Global(Crop(moved))} " +
                "same NSWindow + PID 15200 pixels; cover resize miniaturize replacement rejected; focus note anchor archive preserved");
        }
        finally
        {
            pendingSelection?.Cancel();
            peer.StandardInput.Close();
            if (!peer.HasExited)
            {
                try { await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { if (!peer.HasExited) peer.Kill(); }
            }
        }
    }
}
