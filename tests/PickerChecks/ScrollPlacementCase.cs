#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task CheckScrollPlacement(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || IsVisible || tray != null || scrollController != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Expected a detached desktop");

        // Negative-origin secondary work area. At 125% the 694 DIP strip
        // occupies 868 pixels and the ten DIP gap rounds out to thirteen.
        var work = new PixelRect(-2048,-180,1920,1080);
        void Edge(string edge,PixelRect target,PixelPoint expected)
        {
            var row = ScrollToolbar.CaptureLayout(work,target,1.25,false,false);
            var box = new PixelRect(expected,new PixelSize(868,55));
            Check(row == (694,44,expected,false) && work.Contains(box) && !target.Intersects(box) &&
                ScrollToolbar.CapturePlacement(work,target,1.25,row.Width,row.Height) == box,
                $"F06-04 {edge} negative monitor 125% initial and recall {row.Position}, expected {expected}");
        }
        Edge("top",new(-1740,-180,710,260),new(-1898,93));
        Edge("bottom",new(-1830,600,1020,300),new(-1678,532));
        Edge("left",new(-2048,-180,640,1080),new(-1395,-180));
        Edge("right",new(-768,-180,640,1080),new(-1649,-180));

        var crop = new PixelRect(-1300,-40,490,360);
        var manual = ScrollToolbar.CaptureLayout(work,crop,1.5,false,true);
        Check(manual == (768,60,new PixelPoint(-1962,335),true) &&
            !crop.Intersects(new PixelRect(manual.Position,new PixelSize(1152,90))),
            $"F06-04 150% frame-scale mismatch places the full manual strip {manual}");
        Check(ScrollToolbar.CaptureLayout(work,null,1.5,false,false) == (768,60,work.Position,true) &&
            ScrollToolbar.CaptureLayout(work,null,1.5,true,true) == (694,44,work.Position,false),
            "F06-04 unlocated screenshot requires manual advance, authorized shared stream keeps automatic reads");
        return Task.CompletedTask;
    }
}
#endif
