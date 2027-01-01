using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    // On macOS CGDisplayBounds, NSWindow positions and Avalonia screen
    // rectangles use points. RenderScaling still applies to the bitmap.
    internal static double DesktopScale(double scaling) => OperatingSystem.IsMacOS() ? 1 : scaling;

    private static nint NativeWindow(Window host)
    {
        var handle = host.TryGetPlatformHandle();
        return handle?.HandleDescriptor switch
        {
            "NSWindow" => handle.Handle,
            "NSView" => Send(handle.Handle, sel_registerName("window")),
            _ => 0
        };
    }

    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern void SetWindowInteger(nint window, nint selector, nint value);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern void OrderFront(nint window, nint selector);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern byte OverlayVisible(nint window, nint selector);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern void SetWindowAlpha(nint window, nint selector, double value);
    [DllImport(CG)] private static extern int CGWindowLevelForKey(int key);

    internal static void KeepRecordingControlsAbove(Window controller, Window surface)
    {
        static PixelRect Bounds(Window window) =>
            new(window.PointToScreen(default), PixelSize.FromSize(window.ClientSize, 1));
        if (!OperatingSystem.IsMacOS() || controller == surface || !controller.IsVisible || !surface.IsVisible ||
            !Bounds(controller).Intersects(Bounds(surface))) return;
        var controls = NativeWindow(controller);
        var ink = NativeWindow(surface);
        var visible = sel_registerName("isVisible");
        if (controls == 0 || ink == 0 || controls == ink ||
            OverlayVisible(controls, visible) == 0 || OverlayVisible(ink, visible) == 0) return;

        // The fullscreen canvas sits above the menu bar. A later click on
        // the canvas must not cover the paused controls or make them key.
        var level = sel_registerName("level");
        var drawingLevel = Send(ink, level);
        if (Send(controls, level) <= drawingLevel)
            SetWindowInteger(controls, sel_registerName("setLevel:"), drawingLevel + 1);
        OrderFront(controls, sel_registerName("orderFrontRegardless"));
    }

    // Avalonia visual opacity leaves the opaque AppKit backing surface in
    // front of the source. Keep the key window in place during live refresh.
    internal static void SetPickerOpacity(Window host, double value)
    {
        MacPickerScreens.SyncOpacity(host,value);
        if (host.TryGetPlatformHandle() is not IMacOSTopLevelPlatformHandle handle) return;
        var original = handle.NSWindow;
        var drawing = Send(handle.NSView,sel_registerName("window"));
        var selector = sel_registerName("setAlphaValue:");
        if (original != 0) SetWindowAlpha(original,selector,value);
        // A passive picker draws in a temporary panel. Its view may return
        // to the original NSWindow before the pending refresh is finished.
        if (drawing != 0 && drawing != original) SetWindowAlpha(drawing,selector,value);
    }

    private const int JoinAll = 1, MoveToActive = 2, Primary = 1 << 7, Auxiliary = 1 << 8, None = 1 << 9;
    private const int SpaceMask = JoinAll | MoveToActive | Primary | Auxiliary | None;

    internal static nint? PrepareOverlay(Window host, bool picker = false)
    {
        var window = NativeWindow(host);
        if (window == 0) return null;
        // Use a normal auxiliary window on the active Space. A picker holds
        // a frozen screen and must not follow the user to other Spaces.
        // Persistent pins and chat stay available when the source changes.
        var behavior = Send(window, sel_registerName("collectionBehavior"));
        var next = (behavior & ~SpaceMask) | Auxiliary | (picker ? MoveToActive : JoinAll);
        if (next != behavior)
            SetWindowInteger(window, sel_registerName("setCollectionBehavior:"), next);
        if (picker)
        {
            // Cover the menu bar without entering AppKit's fullscreen mode.
            int level = CGWindowLevelForKey(8 /* kCGMainMenuWindowLevelKey */) + 1;
            if (Send(window, sel_registerName("level")) < level)
                SetWindowInteger(window, sel_registerName("setLevel:"), level);
        }
        if (!host.ShowActivated && host.IsVisible && host.Topmost)
            OrderFront(window, sel_registerName("orderFrontRegardless"));
        // The initial Avalonia size can be constrained to the work area.
        // Restore a full-display recording canvas in screen points after
        // ordering it in, before stacking the paused controls above it.
        if (picker && host.IsVisible && host is RecordingInkBoard board &&
            board.MacRecordingArea is { Width: > 0, Height: > 0 } area &&
            new PixelRect(host.PointToScreen(default), PixelSize.FromSize(host.ClientSize, 1)) != area &&
            ActiveDisplays().Contains(area))
            CoverDisplay(host, area);
        return behavior & SpaceMask;
    }

    internal static nint? BeginPinResize(Window host)
    {
        var window = NativeWindow(host);
        if (window == 0) return null;
        var behavior = Send(window, sel_registerName("collectionBehavior"));
        // Keep the drag in the active Space. A pin joined to all Spaces
        // can be rebased to the new display origin as its backing changes.
        if ((behavior & JoinAll) == 0) return null;
        SetWindowInteger(window, sel_registerName("setCollectionBehavior:"), (behavior & ~JoinAll) | MoveToActive);
        return behavior & SpaceMask;
    }

    internal static void RestoreSpaces(Window host, nint original)
    {
        var window = NativeWindow(host);
        if (window == 0) return;
        var behavior = Send(window, sel_registerName("collectionBehavior"));
        SetWindowInteger(window, sel_registerName("setCollectionBehavior:"), (behavior & ~SpaceMask) | original);
    }
}

internal sealed partial class RecordingInkBoard
{
    internal PixelRect MacRecordingArea => overlay;
}

internal sealed partial class PinWindow
{
    private nint? originalSpaces;

    private void UpdateMacPinSpaces()
    {
        if (Topmost)
        {
            var original = MacPointer.PrepareOverlay(this);
            originalSpaces ??= original;
        }
        else if (originalSpaces is { } previous)
        {
            MacPointer.RestoreSpaces(this, previous);
            originalSpaces = null;
        }
    }
}
