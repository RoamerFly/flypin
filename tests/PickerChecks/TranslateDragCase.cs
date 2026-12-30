#if CLASSIC_NATIVE
using System.Net;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class DeferredTranslation : HttpMessageHandler
    {
        internal int Requests;
        internal readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Stopped=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Replied;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            string[] fields=(await request.Content!.ReadAsStringAsync(token)).Split('&');
            string input=fields.Single(f=>f.StartsWith("q=",StringComparison.Ordinal));
            using var crop=SKBitmap.Decode(Convert.FromBase64String(WebUtility.UrlDecode(input[2..])));
            if (!fields.Contains("to=fr") || crop is not { Width:420,Height:186 } ||
                crop.GetPixel(0,0)!=SKColors.AliceBlue || crop.GetPixel(419,185)!=SKColors.AliceBlue)
                throw new IOException("Unexpected target language or selection");
            using var registration=token.Register(()=>Stopped.TrySetResult());
            Ready.TrySetResult();
            // A slow service may still produce a valid answer after cancellation.
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Replied=true;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(
                """{"errorCode":"0","resRegions":[{"tranContent":"Bonjour FlyPin"}]}""") };
        }
    }

    internal async Task CheckTranslateDrag(IClassicDesktopStyleApplicationLifetime app)
    {
        var platform=ProfileTestDesktop.RequireProfileDesktop();
        if (platform=="wayland") throw new IOException("Use the Wayland compositor driver");
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || pins.Count!=0 || source!=null || testCaptureSource!=null ||
            testCaptureOutput!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("A detached private workbench is required");
        string[] all=["move","cancel"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_TRANSLATE_DRAG")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected move,cancel");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(27));
        var token=deadline.Token;
        var previous=LanguageService.Current;
        int copies=0;
        testCaptureOutput=_=> { copies++; return Task.CompletedTask; };
        Window? Visible(string title)=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
        async Task Click(Window window,Button button)
        {
            await InkUndoCase.Until(()=>button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Width>0 && button.Bounds.Height>0,"visible "+button.Tag,token);
            var at=button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            if (!OperatingSystem.IsWindows())
            {
                await TranslationInput.Act(window,at,false,token);
                return;
            }
            var origin=window.PointToScreen(default);
            int point=(at.X-origin.X) | ((at.Y-origin.Y)<<16);
            RegionPicker.ReleasePost(window,0x200,0,point);
            await Task.Delay(65,token);
            RegionPicker.ReleasePost(window,0x201,1,point);
            RegionPicker.ReleasePost(window,0x202,0,point);
        }
        foreach (string route in routes)
        {
            var handler=new DeferredTranslation();
            using var client=new HttpClient(handler);
            LanguageService.Current=new LanguageService(false,5,"offline","fixture") { Transport=client };
            int grabs=0;
            PixelRect selection=default,region=default;
            testCaptureSource=(area,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                if (++grabs!=1) throw new IOException("Unexpected recapture");
                var work=Screens.All.Select(s=>s.WorkingArea.Intersect(area))
                    .First(r=>r.Width>=650 && r.Height>=430);
                selection=new PixelRect(work.X+97,work.Y+83,420,186);
                region=new PixelRect(selection.X-area.X,selection.Y-area.Y,selection.Width,selection.Height);
                var bitmap=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                bitmap.Erase(SKColors.SlateGray);
                using var canvas=new SKCanvas(bitmap);
                using var paint=new SKPaint { Color=SKColors.AliceBlue };
                canvas.DrawRect(region.X,region.Y,region.Width,region.Height,paint);
                return Task.FromResult<SKBitmap?>(bitmap);
            };
            try
            {
                var completion=Capture(cancel:token);
                await InkUndoCase.Until(()=>Visible("选择截图区域") is { ClientSize.Width:>300 } ||
                    completion.IsCompleted,"selection toolbar",token);
                if (completion.IsCompleted) await completion;
                var window=Visible("选择截图区域") ?? throw new IOException("No picker");
                await Task.Delay(140,token);
                var picker=window.GetVisualDescendants().OfType<RegionPicker>().Single();
                var translate=picker.TranslateButton(region);
                window.UpdateLayout();
                await Click(window,translate);
                await InkUndoCase.Until(()=>handler.Ready.Task.IsCompleted || completion.IsCompleted,
                    route+" single translation request",token);
                if (completion.IsCompleted) await completion;
                var progress=Visible("截图翻译") ?? throw new IOException("No translation progress: "+Message.Text);
                Check(!window.IsVisible && !IsVisible && !completion.IsCompleted && handler.Ready.Task.IsCompleted &&
                    handler.Requests==1 && pins.Count==0 && progress.Topmost &&
                    app.Windows.Where(w=>w.IsVisible && w.Opacity>0).SequenceEqual([progress]),
                    $"F08-01 {route} one native click on 翻译 submits the selected pixels in French with only progress visible");
                if (route=="cancel")
                {
                    var stop=progress.GetVisualDescendants().OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="取消翻译");
                    await Click(progress,stop);
                    await handler.Stopped.Task.WaitAsync(token);
                    Check(!progress.IsVisible && !handler.Replied && pins.Count==0,"F08-01 cancel precedes late answer");
                }
                handler.Release.TrySetResult();
                await completion.WaitAsync(token);
                if (route=="move")
                {
                    var pin=pins.Single();
                    await InkUndoCase.Until(()=>pin.IsVisible && pin.ClientSize.Width>0,"visible translation pin",token);
                    await Task.Delay(100,token);
                    Check(pin.SessionOwner==this && pin.Topmost && pin.Title=="译文贴图" &&
                        pin.Translation=="Bonjour FlyPin" && !progress.IsVisible && !handler.Stopped.Task.IsCompleted,
                        "F08-01 translated card opens on top with no second command");
                    await pin.CheckTranslatedPosition(selection,token);
                    pin.ExitSession(false);
                }
                Check(handler.Replied && handler.Requests==1 && grabs==1 && copies==0 && pins.Count==0 &&
                    pinEditor==null && !app.Windows.Any(w=>w.IsVisible && w.Opacity>0),
                    "F08-01 "+(route=="cancel" ? "late answer discarded after cancel" : "drag finished")+
                    ", no duplicate request, clipboard, extra window or pending pin");
            }
            finally
            {
                pendingSelection?.Cancel();
                Visible("截图翻译")?.Close();
                handler.Release.TrySetResult();
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            }
        }
        LanguageService.Current=previous;
        testCaptureSource=null;
        testCaptureOutput=null;
    }
}

internal sealed partial class RegionPicker
{
    internal Button TranslateButton(PixelRect region)
    {
        recalled=region;
        return toolButtons[RegionAction.Translate];
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckTranslatedPosition(PixelRect selection,CancellationToken token)
    {
        var view=(Border)Content!;
        var origin=this.PointToScreen(default);
        var size=ClientSize;
        double scale=RenderScaling, initialZoom=zoom;
        PixelPoint ImageOrigin()=>view.PointToScreen(default);
        var start=ImageOrigin();
        Check(Math.Abs(start.X-selection.X)<=1 && Math.Abs(start.Y-selection.Y)<=1 && !locked &&
            SnapshotSize==selection.Size && TestMoveRequest==null,
            $"F08-01 draggable translated content starts at selection {selection} actual={start} scale={scale}");
        int cx=(int)Math.Round(size.Width*scale/2),cy=(int)Math.Round(size.Height*scale/2);
        if (!OperatingSystem.IsWindows())
        {
            var center=new PixelPoint(origin.X+cx,origin.Y+cy);
            await TranslationInput.Act(this,center,true,token);
            var moved=this.PointToScreen(default);
            // The compositor may start tracking after its drag threshold.
            Check(moved.X-origin.X is >=48 and <=74 && moved.Y-origin.Y is >=28 and <=44 &&
                ClientSize==size && zoom==initialZoom && Topmost && IsVisible && !locked,
                $"F08-01 native translated pin drag 72x42, {origin} -> {moved}, size retained");
            await Task.Delay(210,token);
            Check(this.PointToScreen(default)==moved,"F08-01 translated pin stable after native release");
            return;
        }
        async Task Send(uint command,int button,int x=0,int y=0)
        {
            RegionPicker.ReleasePost(this,command,button,(cx+x)|((cy+y)<<16));
            await Task.Delay(75,token);
        }
        await Send(0x200,0);
        await Send(0x201,1);
        var pointer=resizing?.Pointer ?? throw new IOException("Translation card did not capture the mouse");
        Check(pointer.Captured==view,"F08-01 native press captures the translated image immediately");
        // 5aa87bb Pin.cs:542-590 follows physical pixels. Each WM_MOUSEMOVE
        // uses coordinates relative to the newly moved, borderless client.
        await Send(0x200,1,37,21);
        var first=this.PointToScreen(default);
        Check(first==new PixelPoint(origin.X+37,origin.Y+21),
            $"F08-01 first movement tracks 37x21 physical pixels {origin} -> {first}");
        await Send(0x200,1,-11,8);
        var target=new PixelPoint(origin.X+26,origin.Y+29);
        await Send(0x202,0);
        await Send(0x200,0,20,-3);
        Check(this.PointToScreen(default)==target && resizing==null && pointer.Captured==null &&
            ClientSize==size && zoom==initialZoom && Topmost && IsVisible,
            $"F08-01 reverse drag to {target}, actual={this.PointToScreen(default)}, release stops without resizing");
        RegionPicker.ReleasePost(this,0x100,0x4c,0x00260001);
        RegionPicker.ReleasePost(this,0x101,0x4c,unchecked((int)0xc0260001));
        await InkUndoCase.Until(()=>locked,"L locks the translated image",token);
        await Send(0x201,1,20,-3);
        await Send(0x200,1,52,12);
        await Send(0x202,0,52,12);
        Check(locked && this.PointToScreen(default)==target && resizing==null && ClientSize==size &&
            IsVisible && Topmost,"F08-01 locked translated card rejects native drag");
    }
}
// Only enabled in a transient, hosted Mac or private Xvfb desktop. The
// native drag can start a nested AppKit loop, so finish it on a worker.
internal static class TranslationInput
{
    private const string CG="/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [StructLayout(LayoutKind.Sequential)] private struct PointD { public double X,Y; }
    [DllImport(CG)] private static extern nint CGEventCreateMouseEvent(nint source,uint type,PointD at,uint button);
    [DllImport(CG)] private static extern void CGEventSetIntegerValueField(nint e,uint field,long value);
    [DllImport(CG)] private static extern void CGEventPost(uint tap,nint e);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint e);

    internal static async Task Act(Window window,PixelPoint start,bool drag,CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || DesktopCapture.UsesPortal || !window.IsVisible ||
            !new PixelRect(window.PointToScreen(default),PixelSize.FromSize(window.ClientSize,window.RenderScaling)).Contains(start))
            throw new IOException("Expected a point in the hosted window");
        var scale=window.RenderScaling;
        if (OperatingSystem.IsMacOS())
        {
            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || scale!=1 ||
                window.Screens.All.Count!=1)
                throw new IOException("Expected a single 1x hosted Mac display");
            await Task.Run(() => {
                var at=new PointD { X=start.X,Y=start.Y };
                void Post(uint kind)
                {
                    var ev=CGEventCreateMouseEvent(0,kind,at,0);
                    if (ev==0) throw new IOException("CGEvent unavailable");
                    try
                    {
                        if (kind!=5) CGEventSetIntegerValueField(ev,1,1);
                        CGEventPost(0,ev);
                    }
                    finally { CFRelease(ev); }
                }
                Post(5);
                Thread.Sleep(115);
                Post(1);
                try
                {
                    Thread.Sleep(150);
                    if (drag) for (int i=1;i<=6;i++)
                    {
                        at.X=start.X+12*i;
                        at.Y=start.Y+7*i;
                        Post(6);
                        Thread.Sleep(70);
                    }
                }
                finally { Post(2); }
            },token);
        }
        else
        {
            SaveWindow.RequirePinXvfb();
            var process=new ProcessStartInfo("/usr/bin/xdotool"){UseShellExecute=false,
                ArgumentList={"mousemove",start.X.ToString(),start.Y.ToString(),"sleep","0.12","mousedown","1","sleep","0.15"}};
            if (drag) for(int i=1;i<=6;i++)
                foreach (var arg in new[]{"mousemove",(start.X+12*i).ToString(),(start.Y+7*i).ToString(),"sleep","0.07"})
                    process.ArgumentList.Add(arg);
            process.ArgumentList.Add("mouseup");
            process.ArgumentList.Add("1");
            using var tool=Process.Start(process) ?? throw new IOException("Missing XTEST");
            await tool.WaitForExitAsync(token);
            if (tool.ExitCode!=0) throw new IOException("XTEST failed");
        }
        await Task.Delay(155,token);
    }
}
#endif
