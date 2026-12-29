using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    private const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CG)] private static extern nint CGWindowListCopyWindowInfo(uint options, uint relativeTo);
    [DllImport(CG)] private static extern byte CGRectMakeWithDictionaryRepresentation(nint dictionary, out Bounds rect);
    [DllImport(Foundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(Foundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(Foundation)] private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(Obj, EntryPoint = "objc_msgSend")] private static extern int GetInteger(nint instance, nint selector);

    private static class WindowKeys
    {
        private static readonly nint Graphics = NativeLibrary.Load(CG);
        private static nint Key(string name) =>
            NativeLibrary.TryGetExport(Graphics, name, out var address) ? Marshal.ReadIntPtr(address) : 0;
        internal static readonly nint Number = Key("kCGWindowNumber");
        internal static readonly nint Owner = Key("kCGWindowOwnerPID");
        internal static readonly nint Layer = Key("kCGWindowLayer");
        internal static readonly nint Frame = Key("kCGWindowBounds");
    }

    internal readonly record struct FullscreenSource(int Process, int Window);

    internal static FullscreenSource? FullscreenTarget() =>
        ForegroundCoversDisplay(null, out var source) && source.Window > 0 ? source : null;

    internal static bool ForegroundCoversDisplay(Avalonia.PixelRect? recording = null) =>
        ForegroundCoversDisplay(recording, out _);

    private static bool ForegroundCoversDisplay(Avalonia.PixelRect? recording, out FullscreenSource source)
    {
        source = default;
        var workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        var app = Send(workspace, sel_registerName("frontmostApplication"));
        int pid = GetInteger(app, sel_registerName("processIdentifier"));
        if (pid <= 0 || pid == Environment.ProcessId || WindowKeys.Owner == 0 ||
            WindowKeys.Layer == 0 || WindowKeys.Frame == 0) return false;

        // On-screen only, excluding desktop elements. Match the frontmost
        // normal window of this application, not a covered one behind it.
        var list = CGWindowListCopyWindowInfo(1 | 16, 0);
        if (list == 0) return false;
        try
        {
            nint count = CFArrayGetCount(list);
            var intValue = sel_registerName("intValue");
            for (nint i = 0; i < count; i++)
            {
                var window = CFArrayGetValueAtIndex(list, i);
                if (GetInteger(CFDictionaryGetValue(window, WindowKeys.Owner), intValue) != pid ||
                    GetInteger(CFDictionaryGetValue(window, WindowKeys.Layer), intValue) != 0) continue;
                var frame = CFDictionaryGetValue(window, WindowKeys.Frame);
                if (frame == 0 || CGRectMakeWithDictionaryRepresentation(frame, out var rect) == 0) return false;
                if (recording is { } target)
                    return rect.Origin.X < target.Right && rect.Origin.Y < target.Bottom &&
                        rect.Origin.X + rect.Size.X > target.X && rect.Origin.Y + rect.Size.Y > target.Y;
                uint[] displays = new uint[64];
                if (CGGetActiveDisplayList((uint)displays.Length, displays, out uint n) != 0) return false;
                for (int j = 0; j < n; j++)
                {
                    var screen = CGDisplayBounds(displays[j]);
                    if (rect.Origin.X <= screen.Origin.X && rect.Origin.Y <= screen.Origin.Y &&
                        rect.Origin.X + rect.Size.X >= screen.Origin.X + screen.Size.X &&
                        rect.Origin.Y + rect.Size.Y >= screen.Origin.Y + screen.Size.Y)
                    {
                        if (WindowKeys.Number != 0)
                            source = new(pid, GetInteger(CFDictionaryGetValue(window, WindowKeys.Number), intValue));
                        return true;
                    }
                }
                return false;
            }
            return false;
        }
        finally { CFRelease(list); }
    }
}
