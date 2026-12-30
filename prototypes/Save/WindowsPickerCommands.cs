using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// The passive picker cannot receive ordinary focused KeyDown events.
// Reserve only the two picker commands while the same full-screen source
// remains in front. No registration survives a change of owner or a close.
internal sealed class WindowsPickerCommands : IDisposable
{
    private readonly Window picker;
    private readonly Func<bool> sourceIsCurrent, ready;
    private readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(40) };
    private IDisposable? enter, escape;
    private bool disposed;

#if CLASSIC_NATIVE
    internal static Func<Key,Action,IDisposable>? BindForCheck;
#endif

    private WindowsPickerCommands(Window picker,Func<bool> sourceIsCurrent,Func<bool> ready)
    {
        this.picker=picker;
        this.sourceIsCurrent=sourceIsCurrent;
        this.ready=ready;
    }

    internal static IDisposable? Listen(Window picker,WindowsSelectionFocus? source,Func<bool> ready)
    {
        if (source==null || !OperatingSystem.IsWindows()) return null;
#if CLASSIC_NATIVE
        if (BindForCheck==null) return null;
#endif
        return Start(picker,() => source.SameForeground() && ForegroundFullscreen.KeepFocus(),ready);
    }

    internal static IDisposable? ListenMac(Window picker,MacPointer.FullscreenSource? source,Func<bool> ready)
    {
#if CLASSIC_NATIVE
        return null;
#else
        if (!OperatingSystem.IsMacOS() || source == null) return null;
        // Switching to another fullscreen window of the very same application
        // must release both shortcuts just like switching applications does.
        return Start(picker,() => MacPointer.FullscreenTarget() == source,ready);
#endif
    }

    private static IDisposable? Start(Window picker,Func<bool> current,Func<bool> ready)
    {
        var scope=new WindowsPickerCommands(picker,current,ready);
        try
        {
            if (!scope.Active())
            {
                if (OperatingSystem.IsMacOS()) MacPointer.PickerCommandStatus("inactive",0,0);
                return null;
            }
            scope.escape=scope.Bind(Key.Escape);
            scope.enter=scope.Bind(Key.Enter);
            picker.Closed+=scope.Close;
            if (OperatingSystem.IsMacOS()) picker.Activated+=scope.Check;
            scope.timer.Tick+=scope.Check;
            scope.timer.Start();
            return scope;
        }
        catch (InvalidOperationException)
        {
            // A conflict must leave the existing owner and mouse actions alone.
            scope.Dispose();
            return null;
        }
        catch { scope.Dispose(); throw; }
    }

    // Clicking the passive picker can set Avalonia's IsActive even while
    // the original fullscreen app still owns keyboard input. Use its native
    // foreground HWND on Windows or frontmost app and window ID on macOS.
    private bool Active() => !disposed && picker.IsVisible && picker.IsEffectivelyEnabled &&
        picker.WindowState!=WindowState.Minimized && ready() && sourceIsCurrent();

    private IDisposable Bind(Key key)
    {
        void Command()
        {
            if (!Active()) { Dispose(); return; }
            picker.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key });
        }
#if CLASSIC_NATIVE
        return BindForCheck!(key,Command);
#else
        return OperatingSystem.IsMacOS()
            ? GlobalShortcut.MacSelectionCommand(key,Command)
            : GlobalShortcut.WindowsSelectionCommand(picker,key,Command);
#endif
    }

    private void Check(object? sender,EventArgs e) { if (!Active()) Dispose(); }
    private void Close(object? sender,EventArgs e) => Dispose();

    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        if (OperatingSystem.IsMacOS()) MacPointer.PickerCommandStatus("released",0,0);
        timer.Stop();
        timer.Tick-=Check;
        picker.Closed-=Close;
        if (OperatingSystem.IsMacOS()) picker.Activated-=Check;
        enter?.Dispose();
        escape?.Dispose();
    }
}
