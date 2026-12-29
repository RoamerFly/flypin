using System.Runtime.CompilerServices;
using Avalonia.Controls;

namespace FlyPin.Desktop;

// The Windows composition lifetime can start before a presenter has any
// preedit text. Observe just its boundaries on the focused editor's own
// Avalonia window. No composition data, keystrokes or input context needed.
internal sealed partial class WindowsImeSession
{
    private const uint Start = 0x010D, End = 0x010E, KillFocus = 0x0008;
    private static readonly ConditionalWeakTable<TextBox,WindowsImeSession> editors = new();
    private readonly TextBox field;
    private Window? owner;
    private bool composing;

    internal static void Watch(TextBox field)
    {
        if (OperatingSystem.IsWindows()) editors.GetValue(field,static input => new WindowsImeSession(input));
    }

    internal static bool Active(TextBox input) => editors.TryGetValue(input,out var state) &&
        state.composing && state.owner != null && input.IsFocused;

    private WindowsImeSession(TextBox input)
    {
        field = input;
        field.GotFocus += (_,_) => Attach();
        field.LostFocus += (_,_) => Detach();
        field.DetachedFromVisualTree += (_,_) => Detach();
        if (field.IsFocused) Attach();
    }

    private void Attach()
    {
        if (owner != null || !field.IsFocused || field.IsReadOnly ||
            TopLevel.GetTopLevel(field) is not Window window ||
            window.TryGetPlatformHandle() is not { HandleDescriptor:"HWND" }) return;
        owner = window;
        window.Deactivated += Clear;
        window.Closed += Closed;
        Win32Properties.AddWndProcHookCallback(window,Observe);
    }

    private void Clear(object? sender,EventArgs e) => composing = false;
    private void Closed(object? sender,EventArgs e) => Detach();

    private void Detach()
    {
        composing = false;
        if (owner is not { } window) return;
        owner = null;
        window.Deactivated -= Clear;
        window.Closed -= Closed;
        Win32Properties.RemoveWndProcHookCallback(window,Observe);
    }

    private nint Observe(nint hwnd,uint message,nint wParam,nint lParam,ref bool handled)
    {
        if (message is not (Start or End or KillFocus) || hwnd == 0 ||
            owner?.TryGetPlatformHandle()?.Handle != hwnd) return 0;
        composing = message == Start && field.IsFocused;
        return 0;
    }
}
