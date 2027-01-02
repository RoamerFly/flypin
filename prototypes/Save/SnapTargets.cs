using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class SnapTargets
{
    private readonly List<SnapBox> boxes = [];
    private readonly Dictionary<int,SnapWindow> windows;
    private readonly Dictionary<int,List<PixelRect>> controls = [];
    private readonly FlyPin.Core.PixelTransform map;
    private int pendingRoot = -1;
    private int? timedOutRoot;
    private int? deniedRoot;
    private CancellationTokenSource? pending;
    internal bool Elements { get; set; }
    internal bool VisualOnly { get; }
    private string? controlNotice;
    private const string MacAccessNotice = "辅助功能未授权，使用窗口和图像边缘";
    private long nextAccessCheck;
#if CLASSIC_NATIVE
    internal bool RefuseMacAccess { get; set; }
#endif
    internal string Mode => VisualOnly
        ? Elements ? "图像识别：内框" : "图像识别：外框"
        : Elements ? controlNotice ?? (deniedRoot!=null ? "此窗口限制控件访问，使用窗口和图像边缘" : "元素吸附") : "整窗";

    internal SnapTargets(IEnumerable<SnapBox> native, PixelRect area, PixelSize frame, bool elements,
        Dictionary<int,SnapWindow>? windows = null)
    {
        this.windows = windows ?? [];
        map = area.TransformTo(frame);
        Elements = elements;
        foreach (var item in native)
        {
            if (item.Parent < -1 || item.Parent >= boxes.Count) break;
            var parent = item.Parent < 0 ? new PixelRect(frame) : boxes[item.Parent].Rect;
            boxes.Add(new(item.Parent,Map(item.Rect,parent)));
        }
        VisualOnly = !boxes.Any(box => box.Rect.Width > 0);
    }

    private PixelRect Map(PixelRect r, PixelRect parent) => map.Snap(r.Box(), parent.Box()).Rect();

    internal static async Task<SnapTargets> Read(PixelRect area, PixelSize frame, CancellationToken token, bool elements,
        nint exclude = 0)
    {
        List<SnapBox> targets = [];
        string? notice = null;
        var windows = new Dictionary<int,SnapWindow>();
        try
        {
            if (OperatingSystem.IsWindows()) targets = DesktopCapture.WindowsBoxes(windows);
            else if (OperatingSystem.IsMacOS())
            {
                targets = MacPointer.WindowBoxes(windows);
                if (!MacPointer.CanReadControls()) notice = MacAccessNotice;
            }
            else if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
            {
                targets = await DesktopCapture.X11Boxes(windows,token,exclude);
                if (Environment.GetEnvironmentVariable("NO_AT_BRIDGE") == "1")
                    notice = "辅助功能已停用，使用窗口和图像边缘";
            }
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        // During F5 refresh the transparent picker is still mapped. Ignore it
        // and any surrounding X11 decoration without shifting child indices.
        if (exclude != 0)
        {
            foreach (var (index,window) in windows)
            {
                if (window.Handle != exclude || index >= targets.Count) continue;
                int root = index;
                while (targets[root].Parent >= 0 && targets[root].Parent < root) root = targets[root].Parent;
                targets[root] = new(-1,default);
            }
        }
        if (targets.Count == 0) windows.Clear();
        return new(targets,area,frame,elements,windows) { controlNotice = notice };
    }

    // AX trust is process-wide. Unlike a single provider refusal, losing
    // trust invalidates every cached row, even for a stationary pointer.
    private bool CheckMacAccess(bool force)
    {
        if (!OperatingSystem.IsMacOS() || !Elements || windows.Count==0) return true;
        long now = Environment.TickCount64;
        if (!force && now < nextAccessCheck) return controlNotice == null;
        bool trusted = MacPointer.CanReadControls();
#if CLASSIC_NATIVE
        if (RefuseMacAccess) trusted = false;
#endif
        if (!trusted)
        {
            CancelControls();
            controls.Clear();
        }
        controlNotice = trusted ? null : MacAccessNotice;
        nextAccessCheck = now + 200;
        return trusted;
    }

    internal void CancelControls()
    {
        nextAccessCheck = 0;
        CancelQuery();
    }

    private void CancelQuery()
    {
        timedOutRoot = null;
        deniedRoot = null;
        pendingRoot = -1;
        pending?.Cancel();
        pending = null;
    }

    // Called on the picker thread. A window change supersedes the old query.
    internal async Task LoadControls(PixelPoint point,Action refresh)
    {
        if (windows.Count == 0 || !CheckMacAccess(false) || controlNotice != null) return;
        int root = Elements ? Match(point).Client : -1;
        if (timedOutRoot == root || deniedRoot == root) return;
        timedOutRoot = null;
        deniedRoot = null;
        if (pendingRoot == root) return;
        // A cached match or another row under the pointer must not reset
        // the AX trust timer. Explicit cancellation (F2 or leaving) still does.
        CancelQuery();
        if (!windows.TryGetValue(root,out var window) || controls.ContainsKey(root)) return;
        pendingRoot = root;
        using var query = pending = new CancellationTokenSource();
        var token = query.Token;
        try
        {
            await Task.Delay(65,token);
            var result = await Task.Run(() => DesktopCapture.ProbeControls(window,token),token);
            if (token.IsCancellationRequested || !Elements) return;
            if (!CheckMacAccess(true)) { refresh(); return; }
            CacheControls(root,result.Boxes);
            if (controls[root].Count>0) refresh();
            else if (result.Denied)
            {
                // Only this hover is restricted. Leaving the window or F2
                // allows a new query without discarding other windows' data.
                controls.Remove(root);
                deniedRoot=root;
                refresh();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // A temporary provider timeout is not an empty control tree.
            // Retry on re-entry or F2, never repeatedly during the same hover.
            timedOutRoot = root;
        }
        catch (Exception)
        {
            // Keep native and pixel targeting usable if a provider hangs or exits.
            if (!token.IsCancellationRequested) controls[root] = [];
        }
        finally
        {
            if (pending == query) { pending = null; pendingRoot = -1; }
        }
    }

    internal void CacheControls(int root,IEnumerable<PixelRect> result)
    {
        var clip = boxes[root].Rect;
        controls[root] = result.Select(r => Map(r,clip)).Where(r => r.Width>0 && r!=clip)
            .OrderBy(r => (long)r.Width*r.Height).ToList();
    }

    private (int Chosen,int Client) Match(PixelPoint point,bool findClient=false)
    {
        int chosen = -1, client = -1;
        for (int i = 0; i < boxes.Count; i++)
        {
            var r = boxes[i].Rect;
            if (boxes[i].Parent != chosen || point.X < r.X || point.Y < r.Y || point.X >= r.Right || point.Y >= r.Bottom) continue;
            if (windows.ContainsKey(i)) client = i;
            chosen = i;
            if (!Elements && !findClient) break;
        }
        return (chosen,client);
    }

    internal LivePinTarget? LiveTarget(PixelPoint point, PixelRect region)
    {
        // On X11, F2 selects the outer frame. Retakes still need the
        // reparented client, and must never bind its decoration or a sibling.
        int root = Match(point,findClient:OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal).Client;
        if (root < 0 || !windows.TryGetValue(root,out var window) || boxes[root].Rect.Intersect(region) != region)
            return null;
        return LivePinTarget.FromHit(window,map,region);
    }

    internal PixelRect? Hit(SKBitmap image, PixelPoint point, bool commit = false)
    {
        if (commit) CheckMacAccess(true);
        var (chosen,root) = Match(point);
        PixelRect? native = chosen < 0 ? null : boxes[chosen].Rect;
        if (!Elements && !VisualOnly) return native;
        // A portal supplies only pixels. For custom-drawn controls, also try
        // visible edges within the topmost native target, never behind it.
        var limit = native ?? new PixelRect(0,0,image.Width,image.Height);
        if (Elements && controls.TryGetValue(root,out var candidates))
            foreach (var rect in candidates)
                if (rect.Contains(point) && rect.X>=limit.X && rect.Y>=limit.Y &&
                    rect.Right<=limit.Right && rect.Bottom<=limit.Bottom) return rect;
        var result = Edges(image,point,limit,Elements,3);
        // A short glyph or icon can win the first scan but fail rectangle
        // validation. Retry with a longer continuous border inside the same clip.
        if (result == null && Elements) result = Edges(image,point,limit,true,9);
        // Several separate letters can line up at all five sample points.
        // For pixel-only desktops retry a failed hit with an unbroken edge.
        if (result == null && Elements && VisualOnly)
            result = Edges(image,point,limit,true,12,continuous:true);
        return result ?? native;
    }

    private static PixelRect? Edges(SKBitmap image, PixelPoint p, PixelRect limit, bool nearest, int radius, bool continuous = false)
    {
        if (p.X < limit.X || p.Y < limit.Y || p.X >= limit.Right || p.Y >= limit.Bottom || image.ColorType != SKColorType.Bgra8888) return null;
        nint pixels = image.GetPixels();
        int stride = image.RowBytes;
        bool Edge(int x, int y, bool vertical)
        {
            int at = y*stride + x*4;
            int a = Marshal.ReadInt32(pixels,at), b = Marshal.ReadInt32(pixels,at-(vertical ? 4 : stride));
            return Math.Abs((a&255)-(b&255)) >= 24 || Math.Abs(((a>>8)&255)-((b>>8)&255)) >= 24 ||
                Math.Abs(((a>>16)&255)-((b>>16)&255)) >= 24;
        }
        int Find(bool vertical, int step)
        {
            int low = vertical ? limit.X : limit.Y, high = vertical ? limit.Right : limit.Bottom;
            int start = vertical ? p.X : p.Y, cross = vertical ? p.Y : p.X;
            int found = step > 0 ? high : low;
            if (cross < (vertical ? limit.Y : limit.X)+radius || cross+radius >= (vertical ? limit.Bottom : limit.Right))
                return found;
            for (int k = step > 0 ? start+1 : start; k > low && k < high; k += step)
            {
                bool Sample(int n) => vertical ? Edge(k,n,true) : Edge(n,k,false);
                if (!Sample(cross) || !Sample(cross-3) || !Sample(cross+3)) continue;
                if (radius > 3 && (!Sample(cross-radius) || !Sample(cross+radius))) continue;
                if (continuous)
                {
                    int offset = 1;
                    for (; offset < radius; offset++)
                        if (offset != 3 && (!Sample(cross-offset) || !Sample(cross+offset))) break;
                    if (offset < radius) continue;
                }
                found = k;
                if (nearest) break;
            }
            return found;
        }
        int l = Find(true,-1), r = Find(true,1), t = Find(false,-1), b = Find(false,1);
        if (r-l < 12 || b-t < 12) return null;
        int borders = 0;
        bool Confirm(int edge, bool vertical)
        {
            if (edge == (vertical ? limit.X : limit.Y) || edge == (vertical ? limit.Right : limit.Bottom)) return true;
            borders++;
            int hits = 0;
            for (int i = 1; i <= 7; i++)
                if (vertical ? Edge(edge,t+(b-t)*i/8,true) : Edge(l+(r-l)*i/8,edge,false)) hits++;
            return hits >= 5;
        }
        return Confirm(l,true) && Confirm(r,true) && Confirm(t,false) && Confirm(b,false) && borders >= 2
            ? new PixelRect(l,t,r-l,b-t) : null;
    }
}
