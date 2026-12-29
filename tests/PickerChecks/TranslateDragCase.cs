#if CLASSIC_NATIVE
using System.Net;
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
        ProfileTestDesktop.Require();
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
                    $"F08-01 {route} one HWND click on 翻译 submits the selected pixels in French with only progress visible");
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
#endif
