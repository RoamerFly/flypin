#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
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
    private static class EdgeFixture
    {
        private delegate bool Visit(nint window,nint data);
        [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
        [DllImport("user32")] private static extern nint GetThreadDesktop(uint thread);
        [DllImport("user32",SetLastError=true)] private static extern bool EnumDesktopWindows(nint desktop,Visit visit,nint data);
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window,out uint process);
        [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
        [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder name,int size);
        [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder name,int size);
        [DllImport("user32",ExactSpelling=true)] private static extern bool PostMessageW(nint window,uint msg,nint w,nint l);

        internal static Dictionary<nint,bool> Candidates(Process browser,string ticket,out string summary)
        {
            ProfileTestDesktop.Require();
            var desktop=GetThreadDesktop(GetCurrentThreadId());
            var result=new Dictionary<nint,bool>();
            var details=new List<string>();
            int owned=0;
            // Process.MainWindowHandle may designate a startup helper or a dialog.
            // Limit all window metadata reads to the isolated app's exact PID.
            if (desktop==0 || !EnumDesktopWindows(desktop,(h,_)=>{
                if (GetWindowThreadProcessId(h,out var pid)==0 || pid!=browser.Id) return true;
                owned++;
                if (!IsWindowVisible(h)) return true;
                var name=new StringBuilder(128);
                var text=new StringBuilder(1024);
                GetClassName(h,name,name.Capacity);
                GetWindowText(h,text,text.Capacity);
                bool match=text.ToString().Contains(ticket,StringComparison.Ordinal);
                details.Add($"{name} titleLength={text.Length} ticket={match}");
                if (match || name.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal))
                    result[h]=match;
                return true;
            },0)) throw new IOException($"Cannot enumerate private desktop, error={Marshal.GetLastWin32Error()}");
            summary=$"pid={browser.Id} owned={owned} visible={details.Count} {string.Join(", ",details)}";
            return result;
        }

        internal static void Close(Process browser,nint handle)
        {
            if (handle!=0 && !browser.HasExited && GetWindowThreadProcessId(handle,out var pid)!=0 && pid==browser.Id)
                PostMessageW(handle,0x0010,0,0);
        }
    }

    internal async Task CheckBrowserSnapWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || canReactivate || tray!=null ||
            registered.Count!=0 || app.Windows.Any(w=>w.IsVisible) || ForegroundFullscreen.TestForegroundSource!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a fresh private FlyPin Windows desktop");
        var edge=new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}
            .Select(f=>Path.Combine(Environment.GetFolderPath(f),"Microsoft","Edge","Application","msedge.exe"))
            .FirstOrDefault(File.Exists) ?? throw new IOException("Edge not installed in Program Files");
        var ticket="FlyPinSnap"+Guid.NewGuid().ToString("N");
        var page=Path.Combine(Root,ticket+".html");
        File.WriteAllText(page,$$"""
            <!doctype html><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; connect-src 'none'; base-uri 'none'">
            <title>{{ticket}}</title>
            <meta name="application-name" content="{{ticket}}">
            <style>
              body { margin:0; overflow:hidden }
              button { position:fixed; box-sizing:border-box; margin:0; left:25%; top:37.5%; width:50%; height:25% }
            </style>
            <button type="button">本地测试按钮</button>
            """);
        var profile=Directory.CreateTempSubdirectory("FlyPin-Edge-snap-");
        File.WriteAllText(Path.Combine(Root,"private-profile.txt"),profile.FullName);
        var start=new ProcessStartInfo(edge) {
            UseShellExecute=false, WorkingDirectory=Root, ArgumentList={
                "--user-data-dir="+profile.FullName,"--no-first-run","--no-default-browser-check",
                "--disable-extensions","--disable-background-mode","--disable-background-networking","--disable-sync",
                "--disable-component-update","--disable-features=msEdgeFirstRunExperience,msEdgeSignin,CalculateNativeWinOcclusion",
                "--disable-backgrounding-occluded-windows","--disable-renderer-backgrounding",
                "--host-resolver-rules=MAP * ~NOTFOUND","--proxy-server=http://offline.invalid:1",
                "--force-renderer-accessibility","--window-position=48,48","--window-size=840,580",
                "--app="+new Uri(page).AbsoluteUri
            }
        };
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=limit.Token;
        using var browser=Process.Start(start) ?? throw new IOException("Cannot start isolated Edge");
        nint verifiedPage=0;
        ForegroundFullscreen.TestForegroundSource=()=>0;
        try
        {
            // Never search for other Edge windows or attach to an existing browser.
            // Require our own process, the unique local page and a visible UIA document.
            var watch=Stopwatch.StartNew();
            string reason="No window for our local Edge page", previous="";
            while (watch.Elapsed<TimeSpan.FromSeconds(16))
            {
                await Task.Delay(160,token);
                browser.Refresh();
                if (browser.HasExited) throw new IOException("Dedicated Edge instance exited before UIA discovery");
                var candidates=EdgeFixture.Candidates(browser,ticket,out string summary);
                if (summary!=previous)
                {
                    File.AppendAllText(Path.Combine(Root,"edge-window.txt"),$"{watch.ElapsedMilliseconds} ms {summary}\n");
                    previous=summary;
                }
                if (candidates.Count==0) { reason="No private Edge widget, "+summary; continue; }
                var windows=new Dictionary<int,SnapWindow>();
                var all=DesktopCapture.WindowsBoxes(windows);
                var matching=windows.Where(w=>w.Value.ProcessId==browser.Id && candidates.ContainsKey(w.Value.Handle))
                    .OrderByDescending(w=>candidates[w.Value.Handle]).ToArray();
                if (matching.Length==0) { reason="Dedicated Edge window not visible to native snap, "+summary; continue; }
                foreach (var client in matching)
                {
                    var win=client.Value;
                    (PixelRect Doc,PixelRect Button) layout;
                    try { layout=await Task.Run(()=>DesktopCapture.BrowserSnapLayout(win,candidates[win.Handle],ticket),token).WaitAsync(token); }
                    catch (COMException ex) { reason=$"UIA unavailable 0x{ex.HResult:X8}"; continue; }
                    if (layout.Button.Width==0) { reason=$"UIA document or centered button unavailable in {win.Bounds}, {summary}"; continue; }
                    if (browser.HasExited || !DesktopCapture.BrowserSnapOwner(win)) throw new IOException("Edge window changed");
                    verifiedPage=win.Handle;
                    Check(win.Bounds.Intersect(layout.Doc)==layout.Doc,
                        $"F01-06 Edge {FileVersionInfo.GetVersionInfo(edge).FileVersion} local app {win.Bounds}, UIA document {layout.Doc}, button {layout.Button}");
                    // Native enumeration is depth first. Preserve this HWND's child
                    // hierarchy but never give the worker any other top-level window.
                    var own=new List<SnapBox> { all[client.Key] };
                    for (int i=client.Key+1;i<all.Count && all[i].Parent>=client.Key;i++)
                        own.Add(new(all[i].Parent-client.Key,all[i].Rect));
                    await RegionPicker.BrowserSnapRoute(app,win,own,layout.Doc,layout.Button,token);
                    return;
                }
            }
            throw new IOException(reason);
        }
        finally
        {
            ForegroundFullscreen.TestForegroundSource=null;
            if (!browser.HasExited)
            {
                EdgeFixture.Close(browser,verifiedPage);
                try { await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) when (!browser.HasExited)
                {
                    browser.Kill(entireProcessTree:true);
                    await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
            }
            profile.Refresh();
            if (profile.Exists && !profile.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                profile.Name.StartsWith("FlyPin-Edge-snap-",StringComparison.Ordinal) &&
                Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)==profile.Parent?.FullName)
                profile.Delete(recursive:true);
        }
    }
}

internal static partial class DesktopCapture
{
    internal static bool BrowserSnapOwner(SnapWindow win)=>SameSnapWindow(win);

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBrowserDocument
    {
        void _VtblGap1_9();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCachedPropertyValue(int id);
    }

    // Edge app windows can show a generic caption. In that case require
    // the synthetic page's unique ticket on its UIA document instead.
    // UIA distinguishes a document (50030) from its sole HTML button (50000).
    // The production worker must find the same physical box on its own.
    internal static (PixelRect Doc,PixelRect Button) BrowserSnapLayout(SnapWindow win,bool captionVerified,string ticket)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var prior=SetThreadDpiAwarenessContext(-4);
        try
        {
            if (!SameSnapWindow(win)) return default;
            var type=Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"),true)!;
            var api=(IAutomation)Activator.CreateInstance(type)!;
            var cache=api.CreateCacheRequest();
            cache.AddProperty(30001);
            cache.AddProperty(30003);
            cache.AddProperty(30022);
            if (!captionVerified) cache.AddProperty(30005);
            var nodes=api.ElementFromHandle(win.Handle).FindAllBuildCache(4,api.CreateTrueCondition(),cache);
            var documents=new List<PixelRect>();
            var buttons=new List<PixelRect>();
            int count=Math.Min(nodes.Length(),SnapBox.Limit);
            for(int i=0;i<count;i++)
            {
                var node=nodes.GetElement(i);
                int role=node.CachedControlType();
                if (role is not (50030 or 50000) || node.CachedIsOffscreen()!=0) continue;
                if (role==50030 && !captionVerified &&
                    (((IBrowserDocument)node).GetCachedPropertyValue(30005) as string)?.Contains(ticket,StringComparison.Ordinal)!=true) continue;
                var r=node.CachedBoundingRectangle();
                var box=new PixelRect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
                if (box.Width>=100 && box.Height>=48) (role==50030 ? documents : buttons).Add(box);
            }
            foreach (var doc in documents)
                foreach (var button in buttons)
                    if (Math.Abs(button.X-doc.X-doc.Width*.25)<=2 && Math.Abs(button.Y-doc.Y-doc.Height*.375)<=2 &&
                        Math.Abs(button.Width-doc.Width*.50)<=2 && Math.Abs(button.Height-doc.Height*.25)<=2)
                        return (doc,button);
            return default;
        }
        finally { SetThreadDpiAwarenessContext(prior); }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task BrowserSnapRoute(IClassicDesktopStyleApplicationLifetime app,SnapWindow win,
        List<SnapBox> own,PixelRect doc,PixelRect button,CancellationToken token)
    {
        var area=new PixelRect(win.Bounds.X-16,win.Bounds.Y-16,win.Bounds.Width+32,win.Bounds.Height+32);
        if (area.Width>4096 || area.Height>4096) throw new IOException("Unexpected browser fixture dimensions");
        PixelRect Local(PixelRect r)=>new(r.X-area.X,r.Y-area.Y,r.Width,r.Height);
        var scene=new SnapTargets(own,area,area.Size,CaptureGuideSettings.Read(Portable.Data).CaptureDetectElements,
            new Dictionary<int,SnapWindow> { [0]=win });
        using var frame=new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
        frame.Erase(SKColors.Teal); // No visual edge can produce the button.
        var middle=new PixelPoint(Local(button).X+button.Width/2,Local(button).Y+button.Height/2);
        var blank=new PixelPoint(Local(doc).X+doc.Width/8,Local(doc).Y+doc.Height/2);
        var fallback=scene.Hit(frame,blank);
        Check(scene.Elements && fallback!=null && !Local(button).Contains(blank) && scene.Hit(frame,middle)!=Local(button),
            $"F01-06 default element mode, native blank target {fallback}, no native HTML button");
        // Two actual clicks with the same UIA cache, no click into the web page.
        foreach (bool onButton in new[]{true,false})
        {
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
            int delivered=0;
            var selection=Select(frame,area,revoked:lifetime.Token,action:_=>delivered++);
            Window? Host()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            try
            {
                await InkUndoCase.Until(()=>Host()?.GetVisualDescendants().OfType<RegionPicker>().Any(p=>p.Bounds.Width>0)==true,
                    "Edge selector missing",token);
                var host=Host()!;
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                picker.targets=scene;
                var root=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing picker root");
                using var pointer=new Pointer(onButton ? 721 : 722,PointerType.Mouse,true);
                Point Move(PixelPoint target)
                {
                    var r=picker.ContentRect();
                    var point=picker.TranslatePoint(new Point(r.X+target.X*r.Width/area.Width,
                        r.Y+target.Y*r.Height/area.Height),root) ?? throw new IOException("Detached picker");
                    picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,root,
                        point,1,new(0,PointerUpdateKind.Other),0));
                    return point;
                }
                var at=Move(middle);
                await InkUndoCase.Until(()=>scene.LatencyQuery==null,"Edge worker did not finish",token);
                Check(scene.LatencyCached(0) && picker.hover==Local(button) && DesktopCapture.BrowserSnapOwner(win),
                    $"F01-06 Edge hovered {picker.hover}, expected UIA button {Local(button)}, cached={scene.LatencyCached(0)}");
                if (!onButton)
                {
                    at=Move(blank);
                    // The native renderer HWND or an MSAA document can cover the blank area.
                    Check(picker.hover!=null && (picker.hover==fallback || picker.hover==Local(doc)) &&
                        picker.hover!=Local(button),$"F01-06 Edge blank hover {picker.hover}, native {fallback}, document {Local(doc)}");
                }
                var highlighted=picker.hover;
                picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,root,at,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,root,at,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                Check(picker.recalled==highlighted && picker.snapHit?.Box==highlighted && host.IsVisible && delivered==0,
                    $"F01-06 Edge {(onButton?"button":"blank")} single click {picker.recalled}, highlight {highlighted}");
                InkUndoCase.KeyPress(host,Key.Escape);
                Check(await selection.WaitAsync(token)==null && delivered==0 && !host.IsVisible,
                    "F01-06 private Edge selector cancelled without delivery");
            }
            finally
            {
                lifetime.Cancel();
                await selection.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
    }
}
#endif
