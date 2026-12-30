#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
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
    // Send the window manager's close command only to this test's own modal.
    // No global pointer movement, desktop capture or clipboard access.
    private static class ScrollOwnerNative
    {
        [DllImport("user32",EntryPoint="PostMessageW")]
        private static extern bool Post(nint window,uint msg,nint command,nint unused);
        [DllImport("user32")] private static extern bool GetWindowRect(nint window,out Bounds rect);
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int Left,Top,Right,Bottom; }
        private const string Obj="/usr/lib/libobjc.A.dylib", X="libX11.so.6";
        [DllImport(Obj)] private static extern nint sel_registerName(string name);
        [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern nint WindowOf(nint view,nint selector);
        [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern void QueueOnMain(
            nint window,nint selector,nint action,nint sender,byte wait);
        [DllImport(X)] private static extern nint XOpenDisplay(nint name);
        [DllImport(X)] private static extern int XCloseDisplay(nint display);
        [DllImport(X)] private static extern nint XInternAtom(nint display,string name,int onlyIfExists);
        [DllImport(X)] private static extern int XSendEvent(nint display,nint window,int propagate,nint mask,nint[] data);

        internal static PixelRect Frame(Window window,double scale)
        {
            if (OperatingSystem.IsWindows())
            {
                if (!GetWindowRect(window.TryGetPlatformHandle()!.Handle,out var rect)) throw new IOException("Test window frame");
                return new(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top);
            }
            var size=window.FrameSize ?? window.ClientSize;
            return new(window.Position.X,window.Position.Y,(int)Math.Round(size.Width*scale),(int)Math.Round(size.Height*scale));
        }

        internal static string RequestClose(Window owner,SaveWindow modal)
        {
            if (!modal.IsVisible || modal.Owner!=owner || !owner.OwnedWindows.Contains(modal))
                throw new IOException("Detached scroll child");
            return CloseOwned(modal);
        }

        internal static string CloseOwned(Window modal)
        {
            if (!modal.IsVisible) throw new IOException("Close target not mapped");
            if (DesktopCapture.UsesPortal)
            {
                modal.Close();
                return "client close only, compositor title bar unverified";
            }
            var handle=modal.TryGetPlatformHandle() ?? throw new IOException("Missing native save window");
            var id=handle.Handle;
            if (id==0) throw new IOException("Missing modal handle");
            if (OperatingSystem.IsWindows())
            {
                if (!Post(id,0x0112,0xF060,0)) throw new IOException("WM_SYSCOMMAND/SC_CLOSE");
                return "SC_CLOSE";
            }
            if (OperatingSystem.IsMacOS())
            {
                if (handle.HandleDescriptor=="NSView") id=WindowOf(id,sel_registerName("window"));
                else if (handle.HandleDescriptor!="NSWindow") throw new IOException("Not an NSWindow");
                if (id==0) throw new IOException("Unmapped modal");
                // As with SC_CLOSE and WM_DELETE_WINDOW, dispatch after this
                // test's callback has unwound. AppKit retains the target until
                // it has processed the original title-bar action.
                QueueOnMain(id,sel_registerName("performSelectorOnMainThread:withObject:waitUntilDone:"),
                    sel_registerName("performClose:"),0,0);
                return "NSWindow performClose:";
            }
            if (handle.HandleDescriptor!="XID" || IntPtr.Size!=8) throw new IOException("Not an X11 test window");
            var display=XOpenDisplay(0);
            if (display==0) throw new IOException("Missing test X display");
            try
            {
                // XClientMessageEvent, LP64. CurrentTime is zero in data.l[1].
                var data=new nint[24];
                data[0]=33; data[2]=1; data[3]=display; data[4]=id;
                data[5]=XInternAtom(display,"WM_PROTOCOLS",1); data[6]=32;
                data[7]=XInternAtom(display,"WM_DELETE_WINDOW",1);
                if (data[5]==0 || data[7]==0 || XSendEvent(display,id,0,0,data)==0) throw new IOException("X11 close");
            }
            finally { XCloseDisplay(display); }
            return "WM_DELETE_WINDOW";
        }
    }

    internal async Task CheckScrollOwner(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=DesktopCapture.UsesPortal ? ["center"] : ["center","edge"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_SCROLL_OWNER")?.Split(',') ?? all;
        string[] allowed=[..all,"caption"];
        if (selected.Except(allowed).Any() || selected.Distinct().Count()!=selected.Length ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            app.MainWindow!=this || tray!=null || source!=null || canReactivate || IsVisible || registered.Count!=0 || pinEditor!=null)
            throw new IOException("Requires an empty isolated scroll desktop");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=deadline.Token;
        Task Wait(Func<bool> ok,string reason)=>InkUndoCase.Until(ok,reason,token);
        using var strip=new SKBitmap(152,1580,SKColorType.Bgra8888,SKAlphaType.Premul);
        strip.Erase(SKColors.Teal);
        strip.SetPixel(99,1237,SKColors.Orange);
        strip.SetImmutable();
        var original=strip.GetPixelSpan().ToArray();
        var root=new Window { Width=300,Height=90,Title="Scroll test",ShowInTaskbar=false };
        Task? preview=null;
        Window? parent=null;
        try
        {
            root.Show();
            preview=ShowScrollPreview(root,strip,false,token);
            await Wait(()=>root.OwnedWindows.Any(w=>w.IsVisible && w.Bounds.Width>300),"preview mapped");
            parent=root.OwnedWindows.Single(w=>w.IsVisible);
            var save=parent.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="编辑并保存…");
            var image=parent.GetVisualDescendants().OfType<Image>().Single(i=>
                i.Source is Avalonia.Media.Imaging.Bitmap bitmap && bitmap.PixelSize==new PixelSize(strip.Width,strip.Height));
            var initial=image.Source;
            if (OperatingSystem.IsWindows())
            {
                var hwnd=parent.TryGetPlatformHandle()!.Handle;
                CaptureFocus.SetActiveWindow(hwnd);
                CaptureFocus.SetFocus(hwnd);
            }
            await Wait(()=>parent.IsActive && save.IsEffectivelyEnabled && initial!=null,"preview active");
            var screen=(DesktopCapture.UsesPortal ? null : parent.Screens.ScreenFromWindow(parent)) ??
                parent.Screens.Primary ?? parent.Screens.All.FirstOrDefault() ?? throw new IOException("Missing display");
            var area=screen.WorkingArea.Intersect(screen.Bounds);
            if (area.Width<=0 || area.Height<=0) area=screen.Bounds;
            double scale=OperatingSystem.IsMacOS() ? 1 : screen.Scaling;
            foreach(var id in selected)
            {
                if (!DesktopCapture.UsesPortal && id!="caption")
                {
                    var outer=ScrollOwnerNative.Frame(parent,scale);
                    int Origin(int start,int span,int size) => start+Math.Max(0,
                        id=="edge" ? span-size-8 : (span-size)/2+Math.Min(64,(span-size)/5));
                    parent.Position=new PixelPoint(Origin(area.X,area.Width,outer.Width),Origin(area.Y,area.Height,outer.Height));
                    await Task.Delay(150,token);
                }
                save.Focus();
                await Wait(()=>save.IsKeyboardFocusWithin,"command focused");
                var editorDraft=Stem.Text;
                var destination=Folder.Text;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>pinEditor is { IsVisible:true } child && child.Stem.IsKeyboardFocusWithin &&
                    child.ClientSize.Width>100,"save dialog and stem");
                var child=pinEditor!;
                await child.pendingPreview.WaitAsync(token);
                if (id=="caption")
                {
                    Check(child.Title=="保存图片" && child.Stem.Text=="长截图" && child.Stem.SelectedText=="长截图",
                        $"F03-02 F06-15 title={child.Title} filename={child.Stem.Text} selection={child.Stem.SelectedText}");
                    child.Close();
                    await Wait(()=>!child.IsVisible && pinEditor==null && save.IsEffectivelyEnabled,"caption close");
                    continue;
                }
                // Openbox adds the title and frame after mapping. Measure the
                // actual decorated X11 surface, never just its client rectangle.
                if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
                    await Wait(()=>child.FrameSize is { } size && size.Height>child.ClientSize.Height,
                        "X11 save window frame extents");
                await Snap(child,"scroll-save-"+id);
                // ShowDialog disables native parent input. The IsEnabled styled
                // property of the top-level can stay true while a modal is open.
                Check(child.Owner==parent && child.IsDialog && !save.IsEffectivelyEnabled && child.Title=="保存图片" &&
                    child.WindowStartupLocation==WindowStartupLocation.CenterOwner && child.CancelExport.IsCancel &&
                    child.Stem.SelectedText==child.Stem.Text && child.Stem.Text=="长截图" &&
                    child.source!=strip && child.source?.Width==strip.Width && child.source.Height==strip.Height,
                    $"F03-02 {id} parent={child.Owner==parent} modal={child.IsDialog} actionEnabled={save.IsEffectivelyEnabled} title={child.Title} startup={child.WindowStartupLocation} cancel={child.CancelExport.IsCancel} selected={child.Stem.SelectedText==child.Stem.Text} pixels={child.source?.Width}x{child.source?.Height} independent={child.source!=strip}");
                if (!DesktopCapture.UsesPortal)
                {
                    var anchor=ScrollOwnerNative.Frame(parent,scale);
                    var frame=ScrollOwnerNative.Frame(child,scale);
                    int x=anchor.X+(anchor.Width-frame.Width)/2;
                    int y=anchor.Y+(anchor.Height-frame.Height)/2;
                    int dx=Math.Clamp(x,area.X,Math.Max(area.X,area.Right-frame.Width));
                    int dy=Math.Clamp(y,area.Y,Math.Max(area.Y,area.Bottom-frame.Height));
                    Check(Math.Abs(dx-frame.X)<=3 && Math.Abs(dy-frame.Y)<=3 &&
                        frame.X>=area.X-1 && frame.Y>=area.Y-1 && frame.Right<=area.Right+1 && frame.Bottom<=area.Bottom+1 &&
                        (id!="edge" || dx!=x || dy!=y),
                        $"F03-02 {id} scale={scale} work={area}, owner={anchor}, frame={frame}, expected={dx},{dy}, client={child.ClientSize}");
                }
                else Check(child.ClientSize.Width*scale<=area.Width+1 && child.ClientSize.Height*scale<=area.Height+1,
                    "F03-02 Wayland client fits available area, absolute frame positioning is compositor-controlled");
                void Mark(string step)=>File.AppendAllText(Path.Combine(Root,"steps.txt"),
                    $"{DateTime.UtcNow:HH:mm:ss.fff} {id} {step}\n");
                child.Closing+=(_,_)=>Mark("Closing");
                child.Closed+=(_,_)=>Mark("Closed");
                Mark("edit name and flip");
                child.Stem.Text="discard-this-name";
                child.Flip(true);
                await child.pendingPreview.WaitAsync(token);
                if (!child.flipX || child.Stem.Text!="discard-this-name") throw new IOException("Child edit was not staged");
                Mark("edit preview ready");
                if (OperatingSystem.IsMacOS())
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                        ()=>Mark("UI idle"), Avalonia.Threading.DispatcherPriority.Background);
                Mark("request close "+child.TryGetPlatformHandle()?.HandleDescriptor);
                string command;
                if (DesktopCapture.UsesPortal && Environment.GetEnvironmentVariable("FLYPIN_TRAY_RESIDENCE")=="scroll")
                {
                    await Wait(()=>child.IsActive && child.IsVisible && child.IsDialog,"active native save");
                    if (child.Owner!=parent || !parent.OwnedWindows.Contains(child))
                        throw new IOException("Detached save dialog");
                    File.WriteAllText(Path.Combine(Root,"close-scroll"),child.Title);
                    command="Mutter Alt+F4";
                }
                else command=ScrollOwnerNative.RequestClose(parent,child);
                Mark("queued "+command);
                await Wait(()=>!child.IsVisible && pinEditor==null && parent.IsEnabled && save.IsEffectivelyEnabled &&
                    parent.IsActive && save.IsKeyboardFocusWithin,"owner focus after "+command);
                Mark("focus restored, check strip");
                Check(child.closed && child.exportedPath==null && !preparingPin && source==null &&
                    Stem.Text==editorDraft && Folder.Text==destination && ReferenceEquals(initial,image.Source) &&
                    strip.GetPixelSpan().SequenceEqual(original) && parent.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t=>t.Text=="已取消，仍可预览或保存。"),
                    $"F03-02 {id} {command}: command refocused, original stitch and host draft intact");
                await Snap(parent,"scroll-restored-"+id);
            }
        }
        finally
        {
            if (pinEditor?.IsVisible==true) pinEditor.Close();
            if (parent?.IsVisible==true) parent.Close();
            if (preview!=null && !token.IsCancellationRequested) await preview.WaitAsync(token);
            if (root.IsVisible) root.Close();
        }
    }
}
#endif
