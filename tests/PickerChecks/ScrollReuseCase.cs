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
        var desktop=ProfileTestDesktop.RequireProfileDesktop();
        bool windows=OperatingSystem.IsWindows(), portal=desktop=="wayland", x11=desktop=="x11";
        string[] ids=portal ? ["down","right","cancel","adjust","resize"] : ["down","right","moved","lost"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_REUSE")?.Split(',',StringSplitOptions.TrimEntries) ?? ids;
        if (portal!=DesktopCapture.UsesPortal || portal && !HasWaylandWindow ||
            x11 && Environment.GetEnvironmentVariable(RecordProbeRoot)!=null ||
            app.MainWindow!=this || !workbench || IsVisible || closed || capturing || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || testCaptureTray!=null ||
            testCaptureSource!=null || testCaptureOutput!=null || ScrollToolbar.SyntheticScrollFrame!=null ||
            ScrollPointer.SyntheticPointer!=null || Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a private desktop with a fresh workbench");
        var monitor=Screens.Primary ?? (!windows ? Screens.All.SingleOrDefault() : null) ??
            throw new IOException($"No unambiguous private display ({Screens.All.Count} outputs)");
        if (!windows && !portal && requested is ["fixture"] && Path.GetFileName(Root)=="retake-fixture" &&
            Path.GetFileName(Path.GetDirectoryName(Root)) is "moved" or "lost")
        {
            await ShowScrollFixture(monitor.Bounds,MacPointer.DesktopScale(monitor.Scaling));
            return;
        }
        if (requested.Except(ids).Any() || requested.Distinct().Count()!=requested.Length)
            throw new IOException("Unsupported scroll reuse route for "+desktop);
        if (x11) RequirePinXvfb();
        if (portal) WindowSharing.IsChecked=false;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(windows ? 14 : 30));
        var token=deadline.Token;
        var display=monitor.Bounds;
        var work=monitor.WorkingArea.Intersect(display);
        double density=OperatingSystem.IsMacOS() ? monitor.Scaling : 1;
        var pixels=new PixelSize((int)Math.Round(display.Width*density),(int)Math.Round(display.Height*density));
        var map=display.TransformTo(pixels);
        Window? WindowFor(string title)=>app.Windows.FirstOrDefault(w=>w.Title==title && w.IsVisible);
        Window? Bar()=>WindowFor("FlyPin 滚动截图");
        foreach (var id in requested)
        {
            bool bound=id is "moved" or "lost", across=id=="right", trayAvailable=!portal && id!="right";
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
                var frame=new SKBitmap(pixels.Width,pixels.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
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
                var opposite=new LongCaptureSettings(LongHorizontal:!across,LongIncludeCursor:false);
                if (windows) opposite.Store(Portable.Data);
                else
                {
                    File.WriteAllText(Path.Combine(Portable.Data,"settings.xml"),
                        $"<Preferences><LongHorizontal>{(across?"false":"true")}</LongHorizontal>"+
                        "<LongIncludeCursor>false</LongIncludeCursor></Preferences>");
                    Check(!File.Exists(Path.Combine(Portable.Data,LongCaptureSettings.FileName)) &&
                        LongCaptureSettings.Read(Portable.Data)==opposite,
                        $"F06-02 {desktop} {id} legacy LongHorizontal={!across}, synthetic {pixels} frame");
                }
                var note="长截图原稿 "+id;
                if (!bound)
                {
                    using var original=Crop();
                    original.Erase(SKColors.Orange);
                    var originalSize=id=="resize" ? new PixelSize(pixels.Width-100,pixels.Height) : pixels;
                    var saved=new ReviewAnchor(ReviewAnchor.ImageArea(display,originalSize),originalSize,selection,ReviewAnchor.CurrentBackend);
                    await LegacyReview.Archive(Portable.Data,original,saved,token,note:note);
                    var (items,_)=LegacyReview.Scan(Path.Combine(Portable.Data,"history"),token);
                    await LoadReviewInWorkbench(items.Single(item=>item.Note==note),token);
                    if (id=="resize") target=new(292,160,268,226);
                    if (id=="adjust") target=selection.WithX(selection.X+1);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(fixture)!);
                    child=windows ? StartBaselineChild(fixture,"window-fixture") : StartScrollFixture(fixture);
                    await Wait(()=>File.Exists(Path.Combine(fixture,"ready")),"self-owned window ready");
                    if (x11) Environment.SetEnvironmentVariable(RecordProbeRoot,Root);
                    async Task<SnapWindow> Native(SnapWindow? previous=null)
                    {
                        var stop=Stopwatch.StartNew();
                        string last="none";
                        while (!child.HasExited && stop.ElapsedMilliseconds<3500)
                        {
                            var clients=new Dictionary<int,SnapWindow>();
                            if (windows) DesktopCapture.WindowsBoxes(clients);
                            else if (x11) await DesktopCapture.X11Boxes(clients,token);
                            else MacPointer.WindowBoxes(clients);
                            foreach (var item in clients.Values)
                            {
                                if (item.ProcessId!=child.Id) continue;
                                last=item.Bounds.ToString();
                                if (item.Bounds.Width*density<230 || item.Bounds.Height*density<148) continue;
                                if (previous is not { } old || item.Handle==old.Handle &&
                                    item.Bounds==new PixelRect(old.Bounds.X+176,old.Bounds.Y+120,old.Bounds.Width,old.Bounds.Height))
                                    return item;
                            }
                            await Task.Delay(40,token);
                        }
                        throw new IOException($"{desktop} {id} missing fixture, last={last} original={previous?.Bounds}");
                    }
                    var initial=await Native();
                    selection=new(map.X(initial.Bounds.X)+48,map.Y(initial.Bounds.Y)+35,132,80);
                    target=selection;
                    var binding=LivePinTarget.FromHit(initial,map,selection) ??
                        throw new IOException("No live window identity");
                    using var original=Crop();
                    original.Erase(SKColors.Orange);
                    LoadSelection(original,null,[],null,new ReviewAnchor(display,pixels,selection,ReviewAnchor.CurrentBackend){ActiveWindow=binding});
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
                        var moved=await Native(initial);
                        target=new(map.X(moved.Bounds.X)+48,map.Y(moved.Bounds.Y)+35,selection.Width,selection.Height);
                        if (!windows) Check(target!=selection,
                            $"F06-02 same native fixture pid={child.Id} {initial.Bounds} -> {moved.Bounds}");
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
                if (portal)
                {
                    await Wait(()=>WindowFor("选择截图区域")?.Content is RegionPicker {Bounds.Width:>300},"fresh portal selection");
                    var host=WindowFor("选择截图区域")!;
                    Check(!IsVisible && !visibleDuringRead && reads==1 && Bar()==null && scrollController==null &&
                        source==before && CurrentReviewAnchor()==anchor && WindowSharing.IsChecked==false,
                        $"F06-02 {id} one new Wayland frame, no scroll before confirmation");
                    var picker=(RegionPicker)host.Content!;
                    if (id=="resize") picker.ReselectScrollArea(pixels,target,false);
                    else picker.ConfirmScrollArea(pixels,selection,id);
                    if (id=="cancel")
                    {
                        await Wait(()=>!capturing && IsVisible && !host.IsVisible,"cancelled portal selection");
                        Check(reads==1 && deliveries==0 && Bar()==null && scrollController==null &&
                            source==before && CurrentReviewAnchor()==anchor && workbenchNote!.Text==note,
                            "F06-02 portal cancel restores the saved document without any long capture");
                        continue;
                    }
                }
                await Wait(()=>Bar()?.ClientSize.Width>0 && scrollController!=null,"scroll control");
                var bar=Bar()!;
                var controls=bar.GetVisualDescendants().OfType<Control>().ToArray();
                var direction=controls.OfType<ComboBox>().Single(c=>c.Name=="direction");
                var dimensions=controls.OfType<TextBlock>().Single(c=>c.Name=="dimensions");
                var auto=controls.OfType<CheckBox>().Single(c=>c.Name=="auto");
                var actual=portal ? target : CastMonitor.Map(display,pixels,target) ?? throw new IOException("Invalid target");
                var expectedY=actual.Bottom+(int)Math.Ceiling(10*MacPointer.DesktopScale(monitor.Scaling));
                bool placement=portal ? !auto.IsEnabled && controls.OfType<Button>().Any(b=>b.Content as string=="下一帧" &&
                    b.IsEffectivelyVisible && b.IsEffectivelyEnabled) && bar.ClientSize.Width<=display.Width :
                    work.Contains(bar.Position) && bar.Position.Y==expectedY;
                Check(!IsVisible && !visibleDuringRead && reads==1 && WindowFor("选择截图区域")==null &&
                    direction.SelectedIndex==(across?1:0) && auto.IsChecked!=true &&
                    dimensions.Text==$"{target.Width} × {target.Height}" && placement && CurrentReviewAnchor()==anchor,
                    $"F06-02 {id} fresh region {actual}, axis={direction.SelectedIndex} size={dimensions.Text} "+
                    (portal ? $"manual Wayland bar={bar.ClientSize}, reads={reads}, {id}" :
                    $"bar={bar.Position} expected y={expectedY}, reads={reads}, no re-selection"));
                bool finish=id=="moved" || portal;
                InkUndoCase.KeyPress(bar,finish?Key.E:Key.Escape);
                await Wait(()=>!capturing && scrollController==null && !bar.IsVisible,"long session closed");
                if (finish)
                {
                    Check(IsVisible && source!=before && source is {} image &&
                        image.Width==target.Width && image.Height==target.Height &&
                        image.GetPixel(0,0)==SKColors.Red && image.GetPixel(target.Width-1,target.Height-1)==SKColors.Blue &&
                        image.GetPixel(target.Width/2,target.Height/2)==SKColors.Teal && deliveries==0,
                        portal ? "F06-02 new frame red and blue corners and teal center reach workbench" :
                            "F06-02 crop follows the moved native window with exact leading and trailing pixels");
                }
                else Check(IsVisible!=trayAvailable && source==before && CurrentReviewAnchor()==anchor &&
                    workbenchNote!.Text==note && deliveries==0 && pinEditor==null,
                    $"F06-02 {id} Esc keeps the original document, tray={trayAvailable} visible={IsVisible}");
            }
            finally
            {
                if (x11 && bound) Environment.SetEnvironmentVariable(RecordProbeRoot,null);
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

    // Xvfb has a real output but need not designate it as primary. The
    // Windows baseline child requires Screens.Primary and uses Windows DPI.
    private static async Task ShowScrollFixture(PixelRect display,double units)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var target=new Window { Title="FlyPin scroll fixture", WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual, CanResize=false,
            Width=360/units, Height=232/units, Position=new(display.X+80,display.Y+90),
            Content=new TextBlock {Text="FlyPin · 长截图复用测试"} };
        try
        {
            target.Show();
            await Task.Delay(150,stop.Token);
            File.WriteAllText(Path.Combine(Root,"ready"),"");
            while (!File.Exists(Path.Combine(Root,"move"))) await Task.Delay(20,stop.Token);
            var origin=target.Position;
            target.Position=new(origin.X+176,origin.Y+120);
            while (!File.Exists(Path.Combine(Root,"end"))) await Task.Delay(20,stop.Token);
        }
        finally { target.Close(); }
    }

    private static Process StartScrollFixture(string root)
    {
        var entry=System.Reflection.Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck))
            throw new IOException("Invalid scroll fixture entry point");
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false};
        if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet") start.ArgumentList.Add(entry.Location);
        start.ArgumentList.Add(root);
        start.Environment["FLYPIN_SCROLL_REUSE"]="fixture";
        return Process.Start(start) ?? throw new IOException("No scroll fixture process");
    }
}

internal sealed partial class RegionPicker
{
    internal void ConfirmScrollArea(PixelSize pixels,PixelRect initial,string id)
    {
        if (!DesktopCapture.UsesPortal || selectionSize!=pixels || confirmPortal || recalled!=initial ||
            !custom || mediaPrompt==null || regionAction!=null || !IsEffectivelyVisible)
            throw new IOException($"Missing editable preview for {id}: {recalled} / {initial}");
        using var input=new InkEditInput(this,p=>new(p.X,p.Y));
        if (id=="adjust")
        {
            input.Keypress(Key.Right);
            if (recalled!=initial.WithX(initial.X+1)) throw new IOException("No one-pixel adjustment");
        }
        input.Keypress(id=="cancel" ? Key.Escape : Key.Enter);
    }
    internal void ReselectScrollArea(PixelSize pixels,PixelRect target,bool cancel)
    {
        if (!DesktopCapture.UsesPortal || selectionSize!=pixels || confirmPortal || recalled!=null ||
            regionAction!=null || !IsEffectivelyVisible)
            throw new IOException("Expected a new uncommitted portal selection");
        var area=ContentRect();
        using var input=new InkEditInput(this,p=>new(area.X+area.Width*p.X/pixels.Width,
            area.Y+area.Height*p.Y/pixels.Height));
        if (cancel) input.Keypress(Key.Escape);
        else input.Drag(target.X,target.Y,target.Right,target.Bottom);
    }
}
#endif
