#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckF2BoundaryWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (Environment.GetEnvironmentVariable("FLYPIN_F2_BOUNDARY_WIN") is not (null or "states") ||
            app.MainWindow!=this || !workbench || canReactivate || capturing || tray!=null || registered.Count!=0 ||
            app.Windows.Any(w=>w.IsVisible) || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || ForegroundFullscreen.TestForegroundSource!=null)
            throw new IOException("Requires a private, empty Windows selector profile");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var snapshot=new SKBitmap(428,256,SKColorType.Bgra8888,SKAlphaType.Opaque);
        snapshot.Erase(SKColors.PowderBlue);
        await LegacyReview.Archive(Portable.Data,snapshot,null,limit.Token,note:"F2 隔离历史");
        ForegroundFullscreen.TestForegroundSource=()=>0;
        try
        {
            await RegionPicker.F2BoundaryRoute(app,false,limit.Token);
            await RegionPicker.F2BoundaryRoute(app,true,limit.Token);
        }
        finally { ForegroundFullscreen.TestForegroundSource=null; }
    }
}

internal sealed partial class RegionPicker
{
    // 5aa87bb ScreenCapture.cs:296–326. Check state boundaries only.
    // No actual HWND identities are supplied to the snap control worker.
    internal static async Task F2BoundaryRoute(IClassicDesktopStyleApplicationLifetime app,bool retake,CancellationToken token)
    {
        var area=new PixelRect(0,0,1200,800);
        var window=new PixelRect(82,84,800,500);
        var control=new PixelRect(155,170,108,56);
        var scene=new SnapTargets([new SnapBox(-1,window),new SnapBox(0,control)],area,area.Size,true);
        using var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        frame.Erase(SKColors.Teal);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var layers=retake ? null : new Layers(_=>{});
        int published=0;
        var placement=retake ? new RetakePlacement(new PixelSize(180,90),null) : null;
        var selection=Select(frame,area,revoked:lifetime.Token,layers:layers,relocation:placement,
            action:retake ? null : _=>published++);
        Window? Host()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        RegionPicker? Current()=>Host()?.GetVisualDescendants().OfType<RegionPicker>().SingleOrDefault();
        try
        {
            await InkUndoCase.Until(()=>Current() is { Bounds.Width:>300 },"F2 selector missing",token);
            var host=Host()!;
            var picker=Current()!;
            picker.targets=scene;
            Point Map(MarkPoint p)
            {
                var r=picker.ContentRect();
                return new(r.X+p.X*r.Width/area.Width,r.Y+p.Y*r.Height/area.Height);
            }
            using var input=new InkEditInput(picker,Map);
            if (retake)
            {
                input.Hover(198,191);
                var preview=picker.hover;
                InkUndoCase.KeyPress(picker,Key.F2);
                Check(picker.relocation==placement && preview is { Width:180,Height:90 } &&
                    picker.hover==preview && scene.Elements && picker.recalled==null && host.IsVisible,
                    "F01-06 F2 preserves the fixed-size retake preview and snap setting");
            }
            else
            {
                var box=new PixelRect(216,142,462,224);
                await picker.FocusProbeDrag(box,token);
                InkUndoCase.KeyPress(picker,Key.F2);
                Check(scene.Elements && picker.FocusProbeMatches(box) && !selection.IsCompleted,
                    "F01-06 F2 ignored on staged rectangle, same selection and toolbar");
                InkUndoCase.KeyPress(picker,Key.OemComma);
                await InkUndoCase.Until(()=>Current() is { Browsing:true, Bounds.Width:>300 } && picker.browser?.Busy==false,
                    "F2 history page missing",token);
                var page=Current()!;
                InkUndoCase.KeyPress(page,Key.F2);
                Check(Current()==page && page.Browsing && page.recalled==new PixelRect(0,0,428,256) &&
                    scene.Elements && picker.recalled==box,"F01-06 F2 on history leaves page and root snap mode alone");
                InkUndoCase.KeyPress(page,Key.Escape);
                await InkUndoCase.Until(()=>Current()==picker && picker.FocusProbeMatches(box),
                    "F2 did not return to staged selection",token);
                // An unmarked selection is discarded by starting a new one.
                // A click on blank, uniform pixels has no replacement target.
                input.Click(1080,690);
                input.Hover(198,191);
                Check(picker.recalled==null && picker.hover==control && scene.Elements,
                    $"F01-06 blank restart discarded selection and restored control hover {picker.hover}");
                InkUndoCase.KeyPress(picker,Key.F2);
                Check(!scene.Elements && picker.hover==window && picker.recalled==null,
                    "F01-06 F2 switches again only after returning to unselected state");
            }
            InkUndoCase.KeyPress(picker,Key.Escape);
            Check(await selection.WaitAsync(token)==null && !host.IsVisible && published==0 &&
                CaptureGuideSettings.Read(Portable.Data).CaptureDetectElements,
                $"F01-06 {(retake?"retake":"history")} closed without delivery or preference changes");
        }
        finally
        {
            lifetime.Cancel();
            await selection.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}
#endif
