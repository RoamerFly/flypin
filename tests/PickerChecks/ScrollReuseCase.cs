#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The pure resolver already has stale, seam and minimum-size checks in
    // ScrollCompletionChecks. Exercise the workbench, actual menu and toolbar.
    internal async Task CheckScrollReuse(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] ids=["down","right","moved","lost"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_REUSE")?.Split(',',StringSplitOptions.TrimEntries) ?? ids;
        if (requested.Except(ids).Any() || requested.Distinct().Count()!=requested.Length ||
            app.MainWindow!=this || !workbench || IsVisible || closed || capturing || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || testCaptureTray!=null ||
            testCaptureSource!=null || testCaptureOutput!=null || ScrollToolbar.SyntheticScrollFrame!=null ||
            ScrollPointer.SyntheticPointer!=null || Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a private detached Windows desktop with a fresh workbench");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=deadline.Token;
        var monitor=Screens.Primary ?? throw new IOException("No private display");
        var display=monitor.Bounds;
        var work=monitor.WorkingArea.Intersect(display);
        Window? WindowFor(string title)=>app.Windows.FirstOrDefault(w=>w.Title==title && w.IsVisible);
        Window? Bar()=>WindowFor("FlyPin 滚动截图");
        foreach (var id in requested)
        {
            bool bound=id is "moved" or "lost", across=id=="right", trayAvailable=id!="right";
            var fixture=Path.Combine(Root,id,"retake-fixture");
            var selection=new PixelRect(across?208:131,across?138:94,across?342:237,across?148:190);
            var target=selection;
            int reads=0,deliveries=0;
            bool visibleDuringRead=false;
            Process? child=null;
            async Task Wait(Func<bool> valid,string step)
            {
                try { await InkUndoCase.Until(valid,step,token); }
                catch (Exception e)
                {
                    throw new IOException($"{id} {step}, reads={reads} visible={IsVisible} busy={capturing} "+
                        $"bar={Bar()?.Position} selector={WindowFor("选择截图区域")!=null} {Message.Text}",e);
                }
            }
            SKBitmap Crop()
            {
                var part=new SKBitmap(target.Width,target.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                part.Erase(SKColors.Teal);
                part.SetPixel(0,0,SKColors.Red);
                part.SetPixel(part.Width-1,part.Height-1,SKColors.Blue);
                return part;
            }
            testCaptureTray=trayAvailable;
            testCaptureOutput=_=>{ ++deliveries; return Task.CompletedTask; };
            testCaptureSource=(area,cancel)=>
            {
                cancel.ThrowIfCancellationRequested();
                ++reads;
                visibleDuringRead|=IsVisible;
                if (area!=display || id=="lost") throw new IOException("Unexpected desktop source "+area);
                var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                using var canvas=new SKCanvas(frame);
                using var crop=Crop();
                canvas.Clear(SKColors.Gold);
                canvas.DrawBitmap(crop,target.X,target.Y);
                return Task.FromResult<SKBitmap?>(frame);
            };
            // Never start Auto. Subsequent samples and optional pointer art
            // have only in-memory sources, including on assertion failures.
            ScrollToolbar.SyntheticScrollFrame=cancel=>{
                cancel.ThrowIfCancellationRequested();
                return Task.FromResult<SKBitmap?>(Crop());
            };
            ScrollPointer.SyntheticPointer=_=>null;
            try
            {
                new LongCaptureSettings(LongHorizontal:!across,LongIncludeCursor:false).Store(Portable.Data);
                var note="长截图原稿 "+id;
                if (!bound)
                {
                    using var original=Crop();
                    original.Erase(SKColors.Orange);
                    var saved=new ReviewAnchor(display,display.Size,selection,"win");
                    await LegacyReview.Archive(Portable.Data,original,saved,token,note:note);
                    var (items,_)=LegacyReview.Scan(Path.Combine(Portable.Data,"history"),token);
                    await LoadReviewInWorkbench(items.Single(item=>item.Note==note),token);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(fixture)!);
                    child=StartBaselineChild(fixture,"window-fixture");
                    await Wait(()=>File.Exists(Path.Combine(fixture,"ready")),"self-owned window ready");
                    SnapWindow? Native()
                    {
                        var windows=new Dictionary<int,SnapWindow>();
                        DesktopCapture.WindowsBoxes(windows);
                        foreach (var item in windows.Values)
                            if (item.ProcessId==child.Id && item.Bounds.Width>=230 && item.Bounds.Height>=148)
                                return item;
                        return null;
                    }
                    var initial=Native() ?? throw new IOException("Missing self-owned window");
                    selection=new(initial.Bounds.X-display.X+48,initial.Bounds.Y-display.Y+35,132,80);
                    target=selection;
                    var binding=LivePinTarget.FromHit(initial,display.TransformTo(display.Size),selection) ??
                        throw new IOException("No live window identity");
                    using var original=Crop();
                    original.Erase(SKColors.Orange);
                    LoadSelection(original,null,[],null,new ReviewAnchor(display,display.Size,selection,"win"){ActiveWindow=binding});
                    workbenchNote!.Text=note;
                    File.WriteAllText(Path.Combine(fixture,"move"),"");
                    if (id=="lost")
                    {
                        File.WriteAllText(Path.Combine(fixture,"end"),"");
                        await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(3),token);
                        if (child.ExitCode!=0) throw new IOException("Fixture did not exit cleanly");
                    }
                    else
                    {
                        await Wait(()=>Native() is {} moved && moved.Handle==initial.Handle &&
                            moved.Bounds.X==initial.Bounds.X+176 && moved.Bounds.Y==initial.Bounds.Y+120,"fixture moved");
                        target=new(selection.X+176,selection.Y+120,selection.Width,selection.Height);
                    }
                }
                if (!IsVisible) Show();
                await pendingPreview.WaitAsync(token);
                var before=source;
                var anchor=CurrentReviewAnchor();
                var button=workbenchCommands["长截图 / 录屏…"];
                await Wait(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"workbench command");
                button.BringIntoView();
                var menu=BuildMediaMenu();
                var choice=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string==(across?"向右滚动长截图":"向下滚动长截图"));
                menu.Open(button);
                try
                {
                    await Wait(()=>choice.IsEffectivelyVisible && choice.Bounds.Width>0,"open workbench menu");
                    Check(choice.IsEffectivelyEnabled && button.IsEffectivelyEnabled &&
                        anchor?.Selection==selection && workbenchNote!.Text==note && before?.GetPixel(0,0)==SKColors.Orange,
                        $"F06-02 {id} workbench command {choice.Header} with saved area {selection}");
                    choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { if (menu.IsOpen) menu.Close(); }
                if (id=="lost")
                {
                    await Wait(()=>!capturing && IsVisible && Message.Text?.Contains("原窗口")==true,"closed window error");
                    Check(reads==0 && deliveries==0 && Bar()==null && WindowFor("选择截图区域")==null &&
                        scrollController==null && source==before && CurrentReviewAnchor()==anchor && workbenchNote!.Text==note,
                        "F06-02 closed window returns to intact workbench before any frame read, "+Message.Text);
                    continue;
                }
                await Wait(()=>Bar()?.ClientSize.Width>0 && scrollController!=null,"scroll control");
                var bar=Bar()!;
                var controls=bar.GetVisualDescendants().OfType<Control>().ToArray();
                var direction=controls.OfType<ComboBox>().Single(c=>c.Name=="direction");
                var dimensions=controls.OfType<TextBlock>().Single(c=>c.Name=="dimensions");
                var auto=controls.OfType<CheckBox>().Single(c=>c.Name=="auto");
                var actual=new PixelRect(display.X+target.X,display.Y+target.Y,target.Width,target.Height);
                var expectedY=actual.Bottom+(int)Math.Ceiling(10*monitor.Scaling);
                Check(!IsVisible && !visibleDuringRead && reads==1 && WindowFor("选择截图区域")==null &&
                    direction.SelectedIndex==(across?1:0) && auto.IsChecked!=true &&
                    dimensions.Text==$"{target.Width} × {target.Height}" && work.Contains(bar.Position) &&
                    bar.Position.Y==expectedY && CurrentReviewAnchor()==anchor,
                    $"F06-02 {id} fresh region {actual}, axis={direction.SelectedIndex} size={dimensions.Text} "+
                    $"bar={bar.Position} expected y={expectedY}, reads={reads}, no re-selection");
                InkUndoCase.KeyPress(bar,id=="moved"?Key.E:Key.Escape);
                await Wait(()=>!capturing && scrollController==null && !bar.IsVisible,"long session closed");
                if (id=="moved")
                {
                    Check(IsVisible && source!=before && source is {Width:132,Height:80} image &&
                        image.GetPixel(0,0)==SKColors.Red && image.GetPixel(131,79)==SKColors.Blue &&
                        image.GetPixel(66,40)==SKColors.Teal && deliveries==0,
                        "F06-02 crop follows the moved native window with exact leading and trailing pixels");
                }
                else Check(IsVisible!=trayAvailable && source==before && CurrentReviewAnchor()==anchor &&
                    workbenchNote!.Text==note && deliveries==0 && pinEditor==null,
                    $"F06-02 {id} Esc keeps the original document, tray={trayAvailable} visible={IsVisible}");
            }
            finally
            {
                pendingSelection?.Cancel();
                Bar()?.Close();
                if (!capturing)
                {
                    testCaptureTray=null;
                    testCaptureSource=null;
                    testCaptureOutput=null;
                    ScrollToolbar.SyntheticScrollFrame=null;
                    ScrollPointer.SyntheticPointer=null;
                }
                if (child!=null)
                {
                    try
                    {
                        if (!child.HasExited)
                        {
                            File.WriteAllText(Path.Combine(fixture,"end"),"");
                            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                        }
                    }
                    finally
                    {
                        if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
                        child.Dispose();
                    }
                }
            }
        }
    }
}
#endif
