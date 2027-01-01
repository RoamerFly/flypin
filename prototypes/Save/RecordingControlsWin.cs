using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// 1.0.1 ControlsOutside tries the four corners of each screen's working
// area. A compact controller can overlap a live recording only if Windows
// reliably excludes that HWND from the desktop image.
internal sealed class RecordingControlsWin(PixelRect work, PixelRect target, PixelPoint home, bool compact, double scale)
{
    private bool displaced;
    private RecordingControlsDesktop? desktop;
    private static PixelSize Fit(PixelRect area)
    {
        double fit = Math.Min(1,Math.Min(area.Width/(double)Width,area.Height/(double)Height));
        return new(Math.Max(1,(int)Math.Floor(Width*fit)),Math.Max(1,(int)Math.Floor(Height*fit)));
    }

    // Working-area changes (for example hiding the taskbar) do not move
    // captured pixels. Monitor origins, identity, scale and rotation do.
    internal static (string?,PixelRect,double,bool,int)[] LayoutOf(Window owner) =>
        owner.Screens.All.OrderBy(s=>s.DisplayName,StringComparer.Ordinal)
            .ThenBy(s=>s.Bounds.X).ThenBy(s=>s.Bounds.Y)
            .Select(s=>(s.DisplayName,s.Bounds,s.Scaling,s.IsPrimary,(int)s.CurrentOrientation)).ToArray();

    internal void RecoverPosition(Window bar,bool unavailable)
    {
        // With the picture paused, release the old screen constraint so a
        // removed monitor cannot strand the only Stop and edit button.
        displaced = unavailable;
        if (!OperatingSystem.IsWindows())
        {
            desktop?.Recover(unavailable);
            return;
        }
        if (bar.TryGetPlatformHandle() is not { Handle:var hwnd } || hwnd == 0) return;
        if (!unavailable)
        {
            var restored = Fit(work);
            SetWindowPos(hwnd,0,home.X,home.Y,restored.Width,restored.Height,0x0014);
            return;
        }
        var screens = bar.Screens;
        if (Outer(hwnd) is { } box && screens.All.Any(s=>s.WorkingArea.Intersect(box)==box)) return;
        if ((screens.Primary ?? screens.All.FirstOrDefault()) is not { } screen) return;
        var area = screen.WorkingArea;
        var fitted = Fit(area);
        SetWindowPos(hwnd,0,area.X,area.Y,fitted.Width,fitted.Height,0x0014);
    }

    internal const int Width = 446, Height = 192;
    internal PixelPoint? Placement => compact ? null : home;
    internal PixelPoint Position => home;

#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
    internal static PixelRect? PatternWork;
#endif

    internal static RecordingControlsWin? Locate(SaveWindow owner, PixelRect? region, bool pattern)
    {
        if (DesktopCapture.UsesPortal || region is not { } selected) return null;
        // On macOS both window positions and working areas are in points.
        // Use the screen scale on X11 and Windows for the physical outer box.
        var screens = owner.Screens.All.Where(s => s.WorkingArea.Width > 0 && s.WorkingArea.Height > 0)
            .Select(s => (Work:MacRecordingWorkspace.Effective(s.WorkingArea), Scale:MacPointer.DesktopScale(s.Scaling))).ToArray();
        if (screens.Length == 0) return null;
#if CLASSIC_NATIVE && FLYPIN_DIAGNOSTICS
        if (pattern && PatternWork is { } fixture)
        {
            var source = screens.First(s => s.Work.Intersect(fixture) == fixture);
            screens = [(fixture,source.Scale)];
        }
#endif
        foreach (var (area, dpi) in screens)
        {
            // The original PerMonitorV2 WinForms window sets Size directly
            // against Screen.WorkingArea. Both are physical pixels.
            const int w = Width, h = Height;
            if (w > area.Width || h > area.Height) continue;
            foreach (var point in new PixelPoint[] { area.Position, new(area.Right-w,area.Y),
                new(area.X,area.Bottom-h), new(area.Right-w,area.Bottom-h) })
                if (!new PixelRect(point,new PixelSize(w,h)).Intersects(selected))
                    return new(area,selected,point,false,dpi);
        }
        var (rest, scale) = screens.OrderByDescending(s =>
        {
            var overlap = s.Work.Intersect(selected);
            return (long)overlap.Width * overlap.Height;
        }).First();
        int x = Math.Max(rest.X,rest.Right-Width);
        int y = Math.Max(rest.Y,rest.Bottom-Height);
        return new(rest,selected,new PixelPoint(x,y),true,scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        internal nint Window, After;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    [DllImport("user32")] private static extern bool GetWindowDisplayAffinity(nint hwnd,out uint affinity);
    [DllImport("dwmapi")] private static extern int DwmIsCompositionEnabled(out bool enabled);
    [DllImport("dwmapi")] private static extern int DwmFlush();

    private nint excluded;
    private static bool HasExclusion(nint hwnd) =>
        GetWindowDisplayAffinity(hwnd,out uint value) && value==CapturePrivacy.ExcludeFromCapture;

    // The F8 route is already live and the two source checks have both
    // run with this bar hidden. Never switch the app-wide privacy setting.
    internal void RevealProtected(Window bar)
    {
        if (!compact || !DesktopWindowPrivacy.Supported || bar.IsVisible || displaced ||
            bar.TryGetPlatformHandle() is not { Handle:var hwnd } || hwnd==0 ||
            IsWindowVisible(hwnd) || GetAncestor(hwnd,2)!=hwnd ||
            GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid!=Environment.ProcessId) return;
        try
        {
            if (DwmIsCompositionEnabled(out bool enabled)!=0 || !enabled ||
                !SetWindowDisplayAffinity(hwnd,CapturePrivacy.ExcludeFromCapture)) return;
            excluded=hwnd;
            // A previously enabled and now disabled privacy hook can reset
            // affinity on WM_WINDOWPOSCHANGING. Exercise it while still hidden.
            if (!SetWindowPos(hwnd,0,0,0,0,0,0x17) || !HasExclusion(hwnd))
            {
                ReleaseProtection(bar);
                return;
            }
            // Tooltips otherwise get separate native windows, outside the
            // protection of the recording controller. Keep them in its HWND.
            foreach (var control in bar.GetVisualDescendants().OfType<Control>())
                if (ToolTip.GetTip(control)!=null) ToolTip.SetShouldUseOverlayLayer(control,true);
            bar.Show();
            if (bar.TryGetPlatformHandle()?.Handle==hwnd && IsWindowVisible(hwnd) &&
                Outer(hwnd) is { } box && Allowed(box) && DwmFlush()==0 && HasExclusion(hwnd)) return;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // F8 remains available even when composition is unavailable.
        }
        if (bar.IsVisible) bar.Hide();
        ReleaseProtection(bar);
    }

    internal bool ProtectQuestion(Window dialog)
    {
        if (excluded == 0 || !OperatingSystem.IsWindows() ||
            dialog.TryGetPlatformHandle() is not { Handle:var hwnd } || hwnd == 0 ||
            IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd,out uint pid)==0 ||
            pid != Environment.ProcessId) return false;
        // The dialog owns this HWND until it closes. Do not change the
        // application preference or release the live toolbar's exclusion.
        return SetWindowDisplayAffinity(hwnd,CapturePrivacy.ExcludeFromCapture) &&
            SetWindowPos(hwnd,0,0,0,0,0,0x17) && HasExclusion(hwnd);
    }

    internal void GuardProtection(Window bar)
    {
        if (excluded==0 || (bar.TryGetPlatformHandle()?.Handle==excluded && HasExclusion(excluded))) return;
        bar.Hide();
        ReleaseProtection(bar);
    }

    internal bool IsControllerClick(PixelPoint point) =>
        excluded!=0 && Outer(excluded) is { } box &&
        target.X+point.X>=box.X && target.X+point.X<box.Right &&
        target.Y+point.Y>=box.Y && target.Y+point.Y<box.Bottom;

    // Release only when hidden or the worker has sealed this segment.
    // Closing the bar also disposes its HWND and native display affinity.
    internal void ReleaseProtection(Window bar)
    {
        if (excluded!=0 && bar.TryGetPlatformHandle()?.Handle==excluded) CapturePrivacy.Apply(excluded);
        excluded=0;
    }

    private static PixelRect? Outer(nint handle) => GetWindowRect(handle,out var box) &&
        box.Right > box.Left && box.Bottom > box.Top
        ? new PixelRect(box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top) : null;
    private bool Allowed(PixelRect box) => work.Intersect(box) == box && (compact || !box.Intersects(target));

    // Only this controller HWND is constrained. A PositionChanged handler
    // would allow at least one composition with the bar inside the video.
    private nint KeepOutside(nint hwnd, uint message, nint wp, nint lp, ref bool handled)
    {
        const uint windowPosChanging = 0x0046, noSize = 1, noMove = 2;
        if (displaced || message != windowPosChanging || lp == 0 || !IsWindowVisible(hwnd) || Outer(hwnd) is not { } old) return 0;
        var request = Marshal.PtrToStructure<WindowPosition>(lp);
        var origin = (request.Flags & noMove) != 0 ? old.Position : new PixelPoint(request.X,request.Y);
        var size = (request.Flags & noSize) != 0 ? old.Size : new PixelSize(request.Width,request.Height);
        if (size.Width <= 0 || size.Height <= 0 || Allowed(new PixelRect(origin,size))) return 0;
        var safe = Allowed(new PixelRect(old.Position,size)) ? old.Position : home;
        request.X = safe.X;
        request.Y = safe.Y;
        request.Flags &= ~noMove;
        if (!Allowed(new PixelRect(safe,size)) && Allowed(old)) request.Flags |= noSize;
        Marshal.StructureToPtr(request,lp,false);
        return 0;
    }

    internal void Attach(Window bar, StackPanel body)
    {
        bar.WindowStartupLocation = WindowStartupLocation.Manual;
        bar.Position = home;
        bar.CanMinimize = bar.CanMaximize = false;
        var fitted = Fit(work);
        int width = fitted.Width, height = fitted.Height;
        bar.Width = width/scale;
        bar.Height = height/scale;
        // Layout the controls in the legacy coordinate system. Only the
        // outer Viewbox accounts for display scale and the narrow-screen fit.
        body.UseLayoutRounding = false;
        bar.Content = null;
        body.Width = Width-body.Margin.Left-body.Margin.Right;
        body.Height = Height;
        bar.Content = new Viewbox { Stretch=Stretch.Uniform,Child=body };
        if (!OperatingSystem.IsWindows())
        {
            desktop = new RecordingControlsDesktop(bar,work,target,home,compact,scale);
            return;
        }
        bar.Opened += (_,_) =>
        {
            // Avoid fractional-DPI truncation by applying the final physical
            // bounds after the screen's effective scaling has settled.
            if (bar.TryGetPlatformHandle() is { Handle:var hwnd } && hwnd != 0)
                SetWindowPos(hwnd,0,home.X,home.Y,width,height,0x0014);
        };
        Win32Properties.AddWndProcHookCallback(bar,KeepOutside);
        bar.Closed += (_,_) => Win32Properties.RemoveWndProcHookCallback(bar,KeepOutside);
    }

    internal void MoveBy(Window bar, Control grip)
    {
        if (desktop != null) desktop.MoveBy(grip);
        else ScrollToolbar.EnableMove(bar,grip);
    }

    internal void CheckBeforeRecording(Window bar)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (desktop?.Ready == true) return;
            throw new IOException("录屏控制条位置已变化，请重新选择录屏区域。");
        }
        nint handle = bar.TryGetPlatformHandle()?.Handle ?? 0;
        if (handle != 0 && (compact ? !IsWindowVisible(handle) :
            IsWindowVisible(handle) && Outer(handle) is { Width:Width, Height:Height } box && Allowed(box))) return;
        throw new IOException("录屏控制条位置已变化，请重新选择录屏区域。");
    }
}
