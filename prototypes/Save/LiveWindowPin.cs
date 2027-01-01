using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private readonly MenuItem stopLive=new() { Header="转为图片贴图",IsVisible=false,InputGesture=new KeyGesture(Key.F) };
    private readonly MenuItem focusSource=new() { Header="切回源窗口",IsVisible=false };
    private DesktopCapture.WinSource? sourceWindow;
    private MacPointer.LiveSource? macSource;
    private LocalWindowCast? x11Source;
    private CancellationTokenSource? live;
    private TaskCompletionSource? freezeFrame;

    private void FocusSource()
    {
        if (x11Source is { } x11 && live!=null)
        {
            x11.RequestX11Focus(() => {
                if (!exiting && live!=null && x11Source==x11)
                    report("无法切回源窗口，请手动切换到原窗口。");
            });
            return;
        }
        if (macSource is { } mac && live is { } session)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(async () => {
                if (exiting || live!=session || macSource!=mac) return;
                if (!await MacPointer.SelectionFocus.ReturnToLive(mac) && !exiting && live==session)
                    report("无法切回源窗口，请手动切换到原窗口。");
            });
            return;
        }
        if (sourceWindow is not { } target || live==null) return;
        // Let the menu close before requesting foreground activation.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => {
            if (live!=null && sourceWindow==target && !exiting && !DesktopCapture.FocusSource(target))
                report("无法切回源窗口，请手动切换到原窗口。");
        });
    }

    // An explicit Windows freeze samples the client at click time, as in
    // 1.0.1. Wake the existing reader rather than racing it on the same pipe.
    // Closing or hiding a pin always goes straight to StopLive instead.
    private void FreezeLive()
    {
        if (live==null) return;
        if (freezeFrame==null) { StopLive(); return; }
        if (freezeFrame.TrySetResult()) live.CancelAfter(TimeSpan.FromMilliseconds(750));
    }

    private void StopLive(bool enableRecovery = true)
    {
        if (live==null) return;
        live.Cancel();
        live=null;
        freezeFrame=null;
        sourceWindow=null;
        macSource=null;
        x11Source=null;
        focusSource.IsVisible=false;
        stopLive.IsVisible=false;
        UpdateMenu();
        editInk!.IsVisible=hideInk!.IsVisible=true;
        Title=Title?.Replace(" · 实时","");
        if (!exiting && IsVisible) report("已停止窗口共享，保留最后一帧。");
        if (enableRecovery && !exiting) ConfigureSession(sessionEnabled);
    }

    private static Bitmap ExtractLive(SKBitmap source,PixelRect region)
    {
        if (region.X<0 || region.Y<0 || region.Width<=0 || region.Height<=0 ||
            region.X>source.Width-region.Width || region.Y>source.Height-region.Height ||
            source.ColorType!=SKColorType.Bgra8888)
            throw new IOException("共享窗口范围发生变化，请重新选择。");
        var result=new WriteableBitmap(region.Size,new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        try
        {
            using var output=result.Lock();
            var info=new SKImageInfo(region.Width,region.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using var pixels=source.PeekPixels();
            if (!pixels.ReadPixels(info,output.Address,output.RowBytes,region.X,region.Y))
                throw new IOException("无法读取共享窗口选区。");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal static PinWindow FromWindow(SKBitmap frame,PixelRect region,Action<string> report) =>
        new(ExtractLive(frame,region),report) { waitingForLive = true };

    internal async Task Follow(ILiveWindow cast,PixelRect region,PixelSize initial)
    {
        using var lifetime=new CancellationTokenSource();
        live=lifetime;
        waitingForLive=false;
        editInk!.IsVisible=hideInk!.IsVisible=false;
        sourceWindow=(cast as LocalWindowCast)?.Source;
        var freeze=freezeFrame=sourceWindow==null ? null :
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        macSource=(cast as LocalWindowCast)?.MacSource;
        x11Source=OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal ? cast as LocalWindowCast : null;
        focusSource.IsVisible=sourceWindow!=null || macSource!=null || x11Source!=null;
        stopLive.IsVisible=true;
        Title+=" · 实时";
        keep.Header="定格并在重启后保留";
        string? error=null;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var pause=Task.Delay(80,lifetime.Token);
                if (freeze==null) await pause;
                else await Task.WhenAny(pause,freeze.Task);
                lifetime.Token.ThrowIfCancellationRequested();
                bool final=freeze?.Task.IsCompleted==true;
                if (final && (cast.Revoked.IsCancellationRequested || !MatchesLiveSource))
                    throw new IOException("窗口已关闭、隐藏、最小化或尺寸发生变化。请还原窗口后重新选择。");
                using var frame=await cast.Read(false,lifetime.Token);
                if (lifetime.IsCancellationRequested) break;
                if (frame==null)
                {
                    if (cast is LocalWindowCast) LiveDuplicates++;
                    if (final) break;
                    continue;
                }
                if (frame.Width!=initial.Width || frame.Height!=initial.Height)
                    throw new IOException("共享窗口尺寸已变化，已定格。请重新选择区域。");
                var pixels=ExtractLive(frame,region);
                try { ReplaceFrame(pixels,0,effects.Render(pixels)); }
                catch { pixels.Dispose(); throw; }
                LiveReplacements++;
                if (final) break;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            if (live==lifetime && freeze?.Task.IsCompleted==true) error="读取窗口画面超时。";
        }
        catch (Exception ex) { error=ex.Message; }
        finally
        {
            StopLive();
            if (!exiting && error!=null) report("已保留最后一帧。"+error);
        }
    }

    internal bool MatchesLiveSource => sourceWindow is { } target && DesktopCapture.MatchesSource(target);
    internal int LiveReplacements { get; private set; }
    internal int LiveDuplicates { get; private set; }
    internal bool IsLive => live!=null;
    internal byte[] LivePng() => Png();
}

public partial class SaveWindow
{
    private CancellationTokenSource? choosingLive;

    private async void StartLive()
    {
        try
        {
            var original = workbench && !DesktopCapture.UsesPortal ? CurrentReviewAnchor() : null;
            await ShareWindowPin(anchor: original is { Shape: null, ActiveWindow: not null } ? original : null);
        }
        catch (OperationCanceledException) { if (!closed) Report("选择共享窗口已取消或超时。"); }
        catch (Exception ex) { if (!closed) Report(ex.Message); }
    }

    private async Task ShareWindowPin(Func<PixelSize,PixelRect?>? select=null,ReviewAnchor? anchor=null)
    {
        if (!LocalWindowCast.Supported || capturing || closed || choosingLive!=null) return;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        choosingLive=limit;
        capturing=true;
        ILiveWindow? cast=null;
        try
        {
            PinWindow pin;
            PixelSize size;
            PixelRect region;
            try
            {
                var target=anchor?.ActiveWindow;
                if (target != null && DesktopCapture.UsesPortal) throw new IOException("请重新授权共享窗口。");
                cast=DesktopCapture.UsesPortal ? await WindowCast.Open(limit.Token,windowCrop:true) :
                    await LocalWindowCast.Open(this,limit.Token,target:target);
                if (cast==null) { Report("已取消窗口共享。"); return; }
                if (cast is LocalWindowCast) Report("正在读取窗口画面，按 Esc 取消。");
                using var first=await cast.Read(true,limit.Token);
                if (first==null || closed) return;
                size=new PixelSize(first.Width,first.Height);
                var (screens,current)=DesktopCapture.Displays(Screens);
                var display=screens[current];
                using var cancel=CancellationTokenSource.CreateLinkedTokenSource(limit.Token,cast.Revoked);
                var selection=target != null ? target.Crop(size,anchor!.Selection) :
                    select==null ? await RegionPicker.Select(first,display,revoked:cancel.Token) : select(size);
                if (selection is not PixelRect r || closed || cancel.IsCancellationRequested)
                {
                    if (!closed) Report("已取消窗口共享。");
                    return;
                }
                region=r;
                pin=PinWindow.FromWindow(first,r,Report);
                if (cast is LocalWindowCast local)
                {
                    // The worker still verifies the original extent, but only returns the requested pixels.
                    local.Selection=r;
                    region=new PixelRect(0,0,r.Width,r.Height);
                    size=r.Size;
                }
                AddPin(pin);
            }
            finally
            {
                choosingLive=null;
                capturing=false;
            }
            var sharing=DesktopCapture.UsesPortal
                ? "正在共享窗口，最小化可能继续共享。按 F 定格或关闭贴图可停止共享。"
                : "正在共享所选窗口 · 按 F 定格，关闭贴图停止共享。";
            Report(sharing);
            await pin.Follow(cast,region,size);
            // A closed pin cannot report a retained frame. Leave newer actions alone.
            if (!closed && Message.Text==sharing && !pins.Any(p=>p.IsLive))
                Report("已停止窗口共享。");
        }
        finally
        {
            if (cast!=null) await cast.DisposeAsync();
        }
    }
}
