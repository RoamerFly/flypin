#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckScrollPointerWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all=["trim","inside","edge"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_POINTER_WIN")?.Split(',') ?? all;
        if (selected.Length==0 || selected.Except(all).Any() || app.MainWindow!=this || app.Windows.Any(w=>w.IsVisible) ||
            source!=null || tray!=null || canReactivate || registered.Count!=0 || scrollController!=null ||
            testCaptureOutput!=null || ScrollPointer.SyntheticPointer!=null || ScrollPointer.SyntheticWinCursor!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated Windows workbench and pointer case required");
        var screen=Screens.Primary ?? throw new IOException("No Windows test monitor");
        var area=screen.Bounds;
        var cursor=RegionPicker.ScrollCrossCursor();
        if (cursor==0) throw new IOException("Missing Windows cross cursor");
        new LongCaptureSettings(LongTrimReverse:true,LongIncludeCursor:true).Store(Portable.Data);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=stop.Token;
        foreach (var id in selected)
        {
            const int span=240,cross=160;
            bool across=id=="inside";
            int[] offsets=id switch { "trim"=>[40,0,40], "inside"=>[40,100], _=>[40] };
            var region=new PixelRect(110,100,across ? span : cross,across ? cross : span);
            var target=new PixelRect(area.X+region.X,area.Y+region.Y,region.Width,region.Height);
            using var first=ScrollPattern(across,0,span,cross);
            var session=new ScrollSession(first,across);
            // In the trim case the hotspot is the first deleted row, but the
            // top of the cursor remains in the retained part of the document.
            var local=id switch
            {
                "trim"=>new PixelPoint(cross/2,span-40),
                "inside"=>new PixelPoint(span-2,cross/2),
                _=>new PixelPoint(1,span/2)
            };
            var point=new PixelPoint(target.X+local.X,target.Y+local.Y);
            var probe=RegionPicker.FrozenCursorResource(target,first,false,point);
            using var clipped=probe.Item2;
            if (id=="trim" && probe.Item1.Y>=local.Y || id=="inside" && probe.Item1.X+clipped.Width!=span ||
                id=="edge" && probe.Item1.X!=0) throw new IOException("Cursor geometry does not exercise "+id);
            var observed=new List<(int Position,int Length)>();
            bool wrongTarget=false;
            int outputs=0;
            byte[]? data=null;
            Task<SKBitmap?> Read(CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                return Task.FromResult<SKBitmap?>(observed.Count==offsets.Length ? null :
                    ScrollPattern(across,offsets[observed.Count],span,cross));
            }
            ScrollPointer.SyntheticWinCursor=box=>
            {
                if (box!=target) wrongTarget=true;
                observed.Add((session.Position,session.Length));
                // Simulate moving onto the strip. A cursor at the exclusive
                // right or bottom edge may overlap but must not replace it.
                return (cursor, observed.Count==1 ? point : across
                    ? new PixelPoint(target.Right,point.Y) : new PixelPoint(point.X,target.Bottom));
            };
            testCaptureOutput=png=>{ data=png; outputs++; return Task.CompletedTask; };
            Window? bar=null;
            try
            {
                var operation=ScrollToolbar.RunSession(session,area,region,area.Size,screen.Scaling,across,null,null,
                    token,Read,virtualWheel:()=>new StateWheel(()=>throw new IOException("No wheel allowed")));
                bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
                var copy=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="copyLong");
                await InkUndoCase.Until(()=>observed.Count==offsets.Length && bar.IsVisible && copy.IsEnabled,
                    id+" capture sequence",token);
                Check(!wrongTarget && observed.SequenceEqual(offsets.Select(n=>(n,span+n))),
                    $"F06-11 {id} viewport and stitched length {string.Join(" ",observed)}");
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var result=await operation.WaitAsync(token);
                if (result!=null || outputs!=1 || data==null || bar.IsVisible)
                    throw new IOException("Expected exactly one toolbar PNG delivery");
                File.WriteAllBytes(Path.Combine(Root,"scroll-pointer-"+id+".png"),data);
                using var actual=SKBitmap.Decode(data);
                using var expected=ScrollPattern(across,0,span+offsets[^1],cross);
                if (across)
                {
                    // The retained cursor now extends across the old frame
                    // boundary. Compare with a full native stamp on clean rows.
                    var at=new PixelPoint(local.X+offsets[0],local.Y);
                    var reference=DesktopCapture.ComposePointer(new(0,0,expected.Width,expected.Height),expected,cursor,at,false)
                        ?? throw new IOException("Expected complete cross cursor on final canvas");
                    using var icon=reference.Item2;
                    int boundary=span+offsets[0]-reference.Item1.X;
                    if (boundary<1 || boundary>=icon.Width) throw new IOException("Reference did not span viewport edge");
                    bool visible=false;
                    for (int y=0;y<icon.Height;y++)
                    for (int x=boundary;x<icon.Width;x++)
                        if (icon.GetPixel(x,y)!=expected.GetPixel(reference.Item1.X+x,reference.Item1.Y+y)) visible=true;
                    if (!visible) throw new IOException("No visible cursor beyond original crop");
                    using var canvas=new SKCanvas(expected);
                    canvas.DrawBitmap(icon,reference.Item1.X,reference.Item1.Y);
                }
                Check(SameScrollPixels(actual,expected),
                    $"F06-11 {id} {expected.Width}x{expected.Height} every copied pixel matches "+
                    (across ? "one complete cross spanning two frames" : "clean rows without residual cursor"));
            }
            finally
            {
                if (bar?.IsVisible==true) bar.Close();
                testCaptureOutput=null;
                ScrollPointer.SyntheticWinCursor=null;
            }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static nint ScrollCrossCursor() => LoadCursorW(0,32515);
}
#endif
