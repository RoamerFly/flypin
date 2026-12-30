using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

// A native clipboard offer made after unmapping the focused picker can
// be ignored by the compositor even when SetDataAsync reports success.
// Keep just this window until the normal, single PublishSelection call.
internal sealed class WaylandCopyWindow(Func<bool> requested, CancellationToken cancelled) : IDisposable
{
    private Window? window;
    private bool lost;
    internal bool Retained => window != null;

    internal void Observe(Window host)
    {
        // Register before the layer and picker shortcuts. Ignore additional
        // input only once this exact selection is committed for copying.
        host.AddHandler(InputElement.KeyDownEvent, Block, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.PointerPressedEvent, Block, RoutingStrategies.Tunnel);
    }

    private void Block(object? sender,RoutedEventArgs e)
    {
        if (Retained) e.Handled = true;
    }

    internal bool Retain(Window host)
    {
        if (!requested() || host.PlatformImpl?.GetType().Assembly.GetName().Name != "Avalonia.Wayland")
            return false;
        window = host;
        lost = !host.IsActive;
        host.Deactivated += LoseFocus;
        return true;
    }

    private void LoseFocus(object? sender,EventArgs e) => lost = true;

    internal void CheckFocus()
    {
        if (window == null) return;
        cancelled.ThrowIfCancellationRequested();
        if (lost || !window.IsVisible || !window.IsActive)
            throw new IOException("选区失去焦点，未复制截图。");
    }

    public void Dispose()
    {
        if (window == null) return;
        window.Deactivated -= LoseFocus;
        if (window.IsVisible) window.Close();
        window = null;
    }
}
