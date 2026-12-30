using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal static class MacRecordingWorkspace
{
#if CLASSIC_NATIVE
    // Only the isolated desktop checks may supply a subrectangle of the
    // actual work area. Display bounds and capture coordinates stay real.
    internal static PixelRect? TestWork;
#endif

    internal static PixelRect Effective(PixelRect work)
    {
#if CLASSIC_NATIVE
        if (OperatingSystem.IsMacOS() && TestWork is { Width: > 0, Height: > 0 } test && work.Contains(test))
            return test;
#endif
        return work;
    }

    internal static PixelRect? Narrow(Window owner,PixelRect area)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var screen=owner.Screens.All.FirstOrDefault(s=>s.Bounds==area);
        if (screen==null) return null;
        var work=Effective(screen.WorkingArea.Intersect(area));
        if (work.Width<=0 || work.Height<=0) return null;
        // Leave ordinary screens alone. Include room for the native title
        // bar in this initial check, then measure it on the actual window.
        return work.Width<455 || work.Height<406+48 ? work : null;
    }

    internal static void Fit(RecordingOptions dialog,PixelRect work)
    {
        // AppKit and Avalonia use points for both the client and the frame.
        // On Retina the video pixel dimensions must not affect this fit.
        RecordingToolbar.FitControls(dialog,work,1);
        dialog.Opened+=(_,_)=>Dispatcher.UIThread.Post(()=>
        {
            if (!dialog.IsVisible) return;
            var frame=dialog.FrameSize ?? dialog.ClientSize;
            int dx=(int)Math.Ceiling(Math.Max(0,frame.Width-dialog.ClientSize.Width));
            int dy=(int)Math.Ceiling(Math.Max(0,frame.Height-dialog.ClientSize.Height));
            var available=new PixelRect(work.X,work.Y,Math.Max(1,work.Width-dx),Math.Max(1,work.Height-dy));
            if (dialog.Width>available.Width || dialog.Height>available.Height)
                RecordingToolbar.FitControls(dialog,available,1);
            // The temporary modal owner uses CenterScreen, which can
            // position the dialog outside the selected display's work area.
            dialog.Position=new PixelPoint(work.X+Math.Max(0,(available.Width-(int)dialog.Width)/2),
                work.Y+Math.Max(0,(available.Height-(int)dialog.Height)/2));
        },DispatcherPriority.Loaded);
    }
}
