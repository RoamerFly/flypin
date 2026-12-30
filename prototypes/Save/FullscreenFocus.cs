using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Keep the page in front when an overlay opens above a fullscreen source.
// Only this FlyPin window is affected. Input remains with the foreground app.
internal sealed class FullscreenFocus : IDisposable
{
    private const int ExtendedStyle = -20;
    private const int NoActivate = 0x08000000;
    [DllImport("user32",EntryPoint="GetWindowLongW")] private static extern int Style(nint hwnd,int index);
    [DllImport("user32",EntryPoint="SetWindowLongW")] private static extern int Style(nint hwnd,int index,int flags);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window,nint after,int x,int y,int w,int h,uint flags);

    private readonly Window window;
    private readonly Action<bool> changed;
    private readonly Func<bool>? blockText;
    private readonly Func<bool> fullscreen;
    private readonly DispatcherTimer watcher = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private MacPointer.PickerPanel? panel;
    private uint x11ChatParent;
    private bool? state;
    private bool disposed;
    internal bool Passive => state == true;
    internal bool HasMacPicker => panel?.OwnsView == true;

    internal FullscreenFocus(Window window,Action<bool> changed,Func<bool>? blockText = null,Func<bool>? fullscreen = null)
    {
        this.window = window;
        this.changed = changed;
        this.blockText = blockText;
        this.fullscreen = fullscreen ?? ForegroundFullscreen.KeepFocus;
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWindowStylesCallback(window,Styles);
            Win32Properties.AddWndProcHookCallback(window,MouseActivate);
        }
        window.PropertyChanged += Visibility;
        window.Opened += Opened;
        window.Closed += Closed;
        watcher.Tick += Check;
        Prepare();
    }

    // A chat window can outlive several fullscreen sessions. Do not take
    // focus automatically when fullscreen ends. The next click can edit.
    internal void Prepare()
    {
        if (disposed) return;
        bool passive = panel?.SourceIsCurrent ?? fullscreen();
        if (state == passive)
        {
            if (passive) SyncQuestionLayer(true);
            return;
        }
        state = passive;
        window.ShowActivated = !passive;
        if (!passive) ReleasePanel(showOriginal:true);
        NativeState();
        changed(passive);
        Watch();
    }

    // Attach only after Avalonia has shown the picker and applied the full
    // display rectangle. A regular window would activate the app on mouse up.
    internal void ShowMacPicker(PixelRect display, MacPointer.FullscreenSource? source)
    {
        if (!OperatingSystem.IsMacOS() || disposed || !Passive || blockText != null ||
            panel != null || source == null || !window.IsVisible) return;
        panel = MacPointer.PickerPanel.Attach(window,display,source.Value);
        if (panel != null) window.Closing += Closing;
    }

    private void Closing(object? sender,WindowClosingEventArgs e)
    {
        if (!e.Cancel) ReleasePanel(showOriginal:false);
    }

    private void ReleasePanel(bool showOriginal)
    {
        if (panel == null) return;
        window.Closing -= Closing;
        var active = panel;
        panel = null;
        active.Restore(showOriginal && window.IsVisible);
    }

    private void Watch()
    {
        if (!disposed && window.IsVisible && (Passive || blockText != null) && !DesktopCapture.UsesPortal)
            watcher.Start();
        else watcher.Stop();
    }

    private void Visibility(object? sender,AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty) return;
        if (!window.IsVisible && x11ChatParent != 0) SyncQuestionLayer(false);
        Watch();
    }
    private void SyncQuestionLayer(bool passive)
    {
        if (OperatingSystem.IsLinux() && window is QuestionWindow && !DesktopCapture.UsesPortal &&
            window.TryGetPlatformHandle() is { HandleDescriptor:"XID", Handle:var handle })
            x11ChatParent = X11Fullscreen.UpdateQuestionHint((uint)handle,x11ChatParent,passive);
    }
    private void Check(object? sender,EventArgs e) => Prepare();
    private void Opened(object? sender,EventArgs e)
    {
        NativeState();
        Watch();
    }
    private void Closed(object? sender,EventArgs e) => Dispose();

    private (uint style,uint extended) Styles(uint style,uint extended) =>
        (style,Passive ? extended | NoActivate : extended);

    private void NativeState()
    {
        if (window.TryGetPlatformHandle() is not { } info || info.Handle == 0) return;
        if (OperatingSystem.IsWindows() && info.HandleDescriptor == "HWND")
        {
            int old = Style(info.Handle,ExtendedStyle);
            var next = Passive ? old | NoActivate : old & ~NoActivate;
            if (next != old) Style(info.Handle,ExtendedStyle,next);
            if (Passive && window.IsVisible && window.Topmost)
                SetWindowPos(info.Handle,-1,0,0,0,0,0x0013); // no activation, no move or resize
        }
        else if (OperatingSystem.IsMacOS())
            MacPointer.PrepareOverlay(window, picker: blockText == null);
        else if (OperatingSystem.IsLinux() && info.HandleDescriptor == "XID" && !DesktopCapture.UsesPortal)
        {
            X11Fullscreen.SetInputHint((uint)info.Handle,!Passive);
            SyncQuestionLayer(Passive);
        }
    }

    private nint MouseActivate(nint hwnd,uint message,nint wParam,nint lParam,ref bool handled)
    {
        if (message != 0x21) return 0; // WM_MOUSEACTIVATE
        Prepare();
        if (!Passive) return 0;
        handled = true;
        return blockText?.Invoke() == true ? 4 : 3; // MA_NOACTIVATEANDEAT / MA_NOACTIVATE
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (x11ChatParent != 0) SyncQuestionLayer(false);
        ReleasePanel(showOriginal:window.IsVisible);
        watcher.Stop();
        watcher.Tick -= Check;
        window.Opened -= Opened;
        window.Closed -= Closed;
        window.PropertyChanged -= Visibility;
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.RemoveWndProcHookCallback(window,MouseActivate);
            Win32Properties.RemoveWindowStylesCallback(window,Styles);
        }
    }
}
