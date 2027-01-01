using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyRetakeChange(CancellationToken token)
    {
        var displays=DesktopCapture.Displays(Screens,false).Areas;
        var side=displays.Single(a=>a.Position!=default);
        var primary=displays.Single(a=>a.Position==default);
        var route=Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE");
        if (displays.Length!=2 || side.Intersects(primary) || route is not ("retakechange" or "retakereturn"))
            throw new IOException("Expected independent Retina display");
        var frame=new PixelSize(side.Width*2,side.Height*2);
        var region=new PixelRect(172,360,304,200);
        var start=new PixelRect(side.X+38,side.Y+110,256,190);
        var moved=new PixelRect(76,110,256,190);
        using var peer=Process.Start(new ProcessStartInfo(Path.Combine(Directory.GetCurrentDirectory(),"mac-peer")) {
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true
        }) ?? throw new IOException("AppKit peer unavailable");
        string phase="ready";
        int number=0;
        void Require(bool ok,string detail)
        {
            if (!ok) throw new IOException($"{phase} {detail} {side} {Message.Text}");
        }
        async Task Wait(Func<bool> test,string detail)
        {
            long end=Environment.TickCount64+5500;
            while (!test())
            {
                Require(Environment.TickCount64<end,detail);
                await Task.Delay(45,token);
            }
        }
        async Task Change(string request,PixelRect box,int scale)
        {
            phase=request;
            if (request!="ready") await peer.StandardInput.WriteLineAsync(request);
            string? line=await peer.StandardOutput.ReadLineAsync(token);
            Console.WriteLine($"peer {line}");
            if (line?.Split(' ') is not [var cmd,var identity,var now,var backing] || cmd!=request)
                throw new IOException("Invalid AppKit response "+request);
            if (number==0) number=int.Parse(identity);
            Require(number>0 && int.Parse(identity)==number && int.Parse(now)==number && int.Parse(backing)==scale,
                $"native id or backing changed unexpectedly: {line}");
            var windows=new Dictionary<int,SnapWindow>();
            MacPointer.WindowBoxes(windows);
            var actual=windows.Values.Single(w=>w.ProcessId==peer.Id && w.Handle==number).Bounds;
            Require(actual==box,$"native frame expected {box} got {actual}");
        }
        async Task Command(string name)
        {
            var item=workbenchCommands[name];
            await Wait(()=>item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Bounds.Width>0,name);
            item.BringIntoView();
            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>!savingBaseline && !capturing && IsVisible,"unfinished "+name);
        }
        try
        {
            await Change("ready",start,2);
            using var desktop=await CaptureFrame(side,false,token) ?? throw new IOException("No side capture");
            using var pixels=new SKBitmap();
            Require(desktop.Width==frame.Width && desktop.Height==frame.Height &&
                desktop.ExtractSubset(pixels,new SKRectI(region.X,region.Y,region.Right,region.Bottom)) &&
                pixels.GetPixel(20,20)!=pixels.GetPixel(260,20),"missing Retina source pixels");
            var scene=await SnapTargets.Read(side,frame,token,false);
            var target=scene.RecordingTarget(region) ?? throw new IOException("No matching AppKit source");
            Require(target.Window.Process==peer.Id && target.Window.Handle==number,"wrong native binding");
            var anchor=new ReviewAnchor(side,frame,region,ReviewAnchor.CurrentBackend) { ActiveWindow=target };
            SetSource(pixels.Copy(),anchor:anchor);
            Show();
            Activate();
            await pendingPreview.WaitAsync(token);
            const string note="副屏原始基准 2×";
            workbenchNote!.Text=note;
            await Command("保存为基准");
            var path=LegacyReview.BaselinePath;
            Require(baselineStored && File.Exists(path),"missing archive");
            var initial=File.ReadAllBytes(path);
            var stored=LegacyReview.Inspect(path).WorkbenchData();
            var storedAnchor=ReviewAnchor.Read(stored.Seed.Info,displays);
            using var saved=SKBitmap.Decode(stored.Seed.Baseline);
            Require(storedAnchor.NeedsWindow && storedAnchor.Display==side && storedAnchor.Frame==frame &&
                storedAnchor.Selection==region && saved.Pixels.SequenceEqual(pixels.Pixels),"wrong saved baseline");
            var original=source;
            async Task Reject(string reason)
            {
                Activate();
                workbenchNote.Focus();
                await Wait(()=>IsActive && workbenchNote.IsKeyboardFocusWithin,"lost focus before retake");
                Report("");
                await Command("复拍原位置");
                await Wait(()=>IsActive && workbenchNote.IsKeyboardFocusWithin,"lost focus after retake");
                Console.WriteLine(phase+" "+Message.Text);
                Require(Message.Text?.Contains("复拍失败")==true && Message.Text.Contains(reason),"missing "+reason);
                Require(source==original && CurrentReviewAnchor()==anchor && workbenchAfter==null && comparisonView==null &&
                    baselineStored && workbenchNote.Text==note && File.ReadAllBytes(path).SequenceEqual(initial) &&
                    !File.Exists(path+".bak") && !peer.HasExited,"changed saved or live baseline");
            }
            if (route=="retakechange")
            {
                await Change("main",moved,1);
                await Reject("缩放");
                await Change("return",start,2);
            }
            phase="disconnect";
            await MacMulti.Disconnect(token);
            await Wait(()=>Screens.All.Count==1 && Screens.All[0].Bounds.Position==default &&
                DesktopCapture.Displays(Screens,false).Areas is [var single] && single==Screens.All[0].Bounds,
                "Avalonia and Quartz did not converge");
            await Reject("布局");
            var summary=route=="retakechange" ? "2x to 1x scaling rejected, returned to 2x then disconnected" :
                "2x disconnected, no DPI retest";
            Console.WriteLine($"MULTI F05-18 CHANGE PASS display={side} same PID NSWindow {number} {summary}, " +
                $"Quartz and Avalonia remaining={Screens.All[0].Bounds}, " +
                "60800 baseline pixels, original archive note focus and anchor preserved");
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
