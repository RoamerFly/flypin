using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// A separate foreground process captures its own black/white test image.
// Never fall back to capturing a display or posting events to the session.
public partial class SaveWindow
{
    private async Task MacSelectionInput(IClassicDesktopStyleApplicationLifetime app, string name, CancellationToken stop)
    {
        string workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? "";
        if (!Path.IsPathFullyQualified(workspace) || Root != Path.Combine(workspace, "artifacts", "parity",
            RuntimeInformation.RuntimeIdentifier, "mac-" + name) || Portable.Data != Path.Combine(Root, "env", "data") ||
            canReactivate || capturing || source != null || testCaptureSource != null || testCaptureTray != null ||
            name is not ("native-copy" or "native-enter"))
            throw new IOException("Fresh hosted selection test required");
        if (!MacPointer.DeliveryAuthorized()) throw new IOException("Mac preflight " + MacPointer.TrayTestAccess());
        // We do not need to inspect accessibility controls of any other app.
        new CaptureGuideSettings(CaptureDetectElements: false).Store(Portable.Data);
        await MacClassicInput.AppKit("write-text", "FlyPin before " + name, stop);
        nint previous = MacPointer.PasteboardGeneration();
        await MacClassicInput.AppKit("delivery-source", name, stop, async () =>
        {
            string PathInTest(string file) => Path.Combine(Root, file);
            var identity = File.ReadAllText(PathInTest("active")).Split(' ').Select(int.Parse).ToArray();
            if (identity is not [var pid, var number, var x, var y] || !MacPointer.SourceIsFront(pid, number))
                throw new IOException("Synthetic capture window is not in front");
            using var image = SKBitmap.Decode(PathInTest("source.png"));
            Check(image is { Width: 800, Height: 480 } && image.GetPixel(200,240) == SKColors.Black &&
                image.GetPixel(600,240) == SKColors.White, "F01-25 ScreenCaptureKit sampled the isolated source only");
            int frames = 0;
            var region = new PixelRect(x + 140, y + 100, 520, 240);
            string initial = MacPointer.FixtureFocus(pid), closing = "none", afterClose = "none";
            Window? Selector() => app.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
            testCaptureSource = (area, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (++frames != 1 || area.Position != default || !area.Contains(new PixelRect(x,y,800,480)) ||
                    !MacPointer.SourceIsFront(pid, number)) throw new IOException("Capture target changed");
                // Window pixels in their original position, synthetic padding elsewhere.
                var frame = new SKBitmap(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var draw = new SKCanvas(frame);
                draw.Clear(SKColors.Teal);
                draw.DrawBitmap(image, x, y);
                return Task.FromResult<SKBitmap?>(frame);
            };
            try
            {
                PrimaryTrayClick();
                try
                {
                    await InkUndoCase.Until(() => Selector() is { IsActive:true } candidate &&
                        candidate.GetVisualDescendants().OfType<RegionPicker>().Any(p => p.Bounds.Width >= 900) &&
                        MacPointer.DeliveryTarget(candidate), "Native picker missing foreground", stop);
                }
                catch (IOException)
                {
                    throw new IOException($"Missing foreground picker frames={frames} capturing={capturing} " +
                        $"visible={Selector()?.IsVisible} active={Selector()?.IsActive} source={MacPointer.SourceIsFront(pid, number)}");
                }
                var window = Selector()!;
                window.Closing += (_, e) => { if (!e.Cancel) closing = MacPointer.FixtureFocus(pid); };
                window.Closed += (_, _) => afterClose = MacPointer.FixtureFocus(pid);
                var picker = window.GetVisualDescendants().OfType<RegionPicker>().Single();
                await picker.MacDeliver(window, region, name, stop);
                await InkUndoCase.Until(() => !capturing && !window.IsVisible, "Native copy did not finish", stop);
                Check(frames == 1 && !IsVisible && pinEditor == null && !app.Windows.Any(w => w.IsVisible) &&
                    MacPointer.PasteboardGeneration() != previous, "F01-25 one frame, changed clipboard and no save window");
                File.WriteAllText(PathInTest("delivered"), "delivered");
                var generation = MacPointer.PasteboardGeneration();
                string result = PathInTest("delivery.png");
                await MacClassicInput.AppKit("read-image", result, stop);
                using var rendered = SKBitmap.Decode(result);
                Check(MacPointer.PasteboardGeneration() == generation && rendered is { Width:520, Height:240 },
                    "F01-25 independent NSPasteboard reader received a stable 520x240 image");
                int ink = 0;
                for (int row = 0; row < rendered.Height; row++)
                for (int col = 0; col < rendered.Width; col++)
                {
                    if (rendered.GetPixel(col,row) == (col < 260 ? SKColors.Black : SKColors.White)) continue;
                    if (col < 18 || col >= 500 || Math.Abs(row - 120) > 34)
                        throw new IOException($"Unexpected pixel outside arrow at {col},{row}");
                    ink++;
                }
                Check(ink > 220, "F01-25 arrow retained, edges clean, no toolbar or grips");
                Console.WriteLine($"::notice title=Mac F01-25 {name}::AppKit 520x240, arrow={ink}, frame={frames}, no save window");
                await InkUndoCase.Until(() => File.Exists(PathInTest("refocused")) && MacPointer.SourceIsFront(pid, number),
                    "AppKit source did not regain foreground and key window after copy", stop);
                Check(true, "F01-25 original process and key window regained focus without reactivation by the test");
            }
            finally
            {
                Console.WriteLine($"::notice title=Mac focus {name}::start={initial} closing={closing} closed={afterClose} final={MacPointer.FixtureFocus(pid)}");
                pendingSelection?.Cancel();
                Selector()?.Close();
                testCaptureSource = null;
            }
        });
    }
}

internal sealed partial class RegionPicker
{
    internal async Task MacDeliver(Window window, PixelRect region, string name, CancellationToken stop)
    {
        int down = 0, up = 0, keys = 0;
        window.AddHandler(PointerPressedEvent, (_, _) => down++, RoutingStrategies.Tunnel, true);
        window.AddHandler(PointerReleasedEvent, (_, _) => up++, RoutingStrategies.Tunnel, true);
        window.AddHandler(KeyDownEvent, (_, _) => keys++, RoutingStrategies.Tunnel, true);
        PixelPoint At(int x, int y)
        {
            Rect area = ContentRect();
            return this.PointToScreen(new Point(area.X + area.Width * x / selectionSize.Width,
                area.Y + area.Height * y / selectionSize.Height));
        }
        async Task Drag(PixelPoint start, PixelPoint finish)
        {
            MacPointer.DeliveryMouse(window, 5, start);
            await Task.Delay(110,stop);
            MacPointer.DeliveryMouse(window, 1, start);
            await Task.Delay(100,stop);
            if (start != finish)
            {
                MacPointer.DeliveryMouse(window, 6, new PixelPoint((start.X + finish.X) / 2, (start.Y + finish.Y) / 2));
                await Task.Delay(80,stop);
                MacPointer.DeliveryMouse(window, 6, finish);
                await Task.Delay(90,stop);
            }
            MacPointer.DeliveryMouse(window, 2, finish);
            await Task.Delay(150,stop);
        }
        try
        {
            window.UpdateLayout();
            await Drag(At(region.X,region.Y), At(region.Right,region.Bottom));
            window.UpdateLayout();
            Check(recalled == region && Child is { IsVisible:true } && toolButtons.ContainsKey(RegionAction.Arrow),
                "F01-25 native drag retained exact ordinary selection and toolbar, observed=" + recalled);
            var button = toolButtons[RegionAction.Arrow];
            PixelPoint center = button.PointToScreen(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
            await Drag(center, center);
            await Drag(At(region.X+44,region.Y+120), At(region.X+456,region.Y+120));
            Check(recalled == region && ink?.Marks is [{Tool:PinTool.Arrow}] && down == 3 && up == 3,
                "F01-25 real toolbar click and drag produced one arrow");
            MacPointer.DeliveryKey(window, name == "native-copy");
            await InkUndoCase.Until(() => !window.IsVisible, "Native keyboard command did not close picker", stop);
            Check(keys == 1, "F01-25 single keyboard command reached picker");
        }
        finally
        {
            Console.WriteLine($"::notice title=Mac picker {name}::pressed={down} released={up} keydown={keys} active={window.IsActive}");
        }
    }
}

internal static partial class MacPointer
{
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern Pair LocalEventPoint(nint window, nint selector, Pair point);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern double EventTime(nint process, nint selector);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern nint MouseEvent(nint cls, nint selector, nuint type, Pair point, nuint flags,
        double time, nint number, nint context, nint sequence, nint clicks, float pressure);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern nint KeyEvent(nint cls, nint selector, nuint type, Pair point, nuint flags,
        double time, nint number, nint context, nint characters, nint ignoringModifiers, byte repeat, ushort code);
    [DllImport(Obj, EntryPoint = "objc_msgSend")]
    private static extern void SendWindowEvent(nint window, nint selector, nint evt);

    private static double AppKitTime() => EventTime(Send(objc_getClass("NSProcessInfo"),
        sel_registerName("processInfo")), sel_registerName("systemUptime"));

    private static void DeliverToPicker(nint window, nint evt)
    {
        if (evt == 0 || Send(evt, sel_registerName("window")) != window)
            throw new IOException("AppKit could not address the selection window");
        SendWindowEvent(window, sel_registerName("sendEvent:"), evt);
    }

    internal static bool DeliveryAuthorized() =>
        CGPreflightScreenCaptureAccess() != 0 && CGPreflightPostEventAccess() != 0 && CanReadControls();

    internal static nint PasteboardGeneration() =>
        Send(Send(objc_getClass("NSPasteboard"), sel_registerName("generalPasteboard")), sel_registerName("changeCount"));

    private static int FrontPid() => GetInteger(Send(Send(objc_getClass("NSWorkspace"),
        sel_registerName("sharedWorkspace")), sel_registerName("frontmostApplication")), sel_registerName("processIdentifier"));

    internal static string FixtureFocus(int source)
    {
        int pid = FrontPid();
        string foreground = pid <= 0 ? "none" : pid == source || pid == Environment.ProcessId ? "test" : "other";
        var app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        return $"{foreground}(source={pid == source},active={pid == Environment.ProcessId},key={Send(app, sel_registerName("keyWindow")) != 0})";
    }

    internal static bool SourceIsFront(int pid, int window) => pid > 0 && window > 0 && FrontPid() == pid &&
        VisibleWindows().TryGetValue((uint)window, out var owner) && owner.Pid == pid && owner.W == 800 && owner.H == 480;

    internal static bool DeliveryTarget(Window host)
    {
        if (!host.IsVisible || !host.IsActive || host.Title != "选择截图区域" || FrontPid() != Environment.ProcessId)
            return false;
        nint window = NativeWindow(host);
        return window != 0 && Send(Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication")),
            sel_registerName("keyWindow")) == window;
    }

    internal static void DeliveryMouse(Window host, uint type, PixelPoint point)
    {
        if (!DeliveryTarget(host) || !DeliveryAuthorized() || type is not (1 or 2 or 5 or 6))
            throw new IOException("Refused mouse event outside the foreground picker");
        var location = new Pair { X = point.X, Y = CGDisplayBounds(CGMainDisplayID()).Size.Y - point.Y };
        var target = AtPoint(objc_getClass("NSWindow"),
            sel_registerName("windowNumberAtPoint:belowWindowWithWindowNumber:"), location, 0);
        var window = NativeWindow(host);
        if (target <= 0 || target != Send(window, sel_registerName("windowNumber")))
            throw new IOException("Picker does not own target point " + point);
        // A PID-only CGEvent does not identify an NSWindow. Construct a real
        // AppKit event for this window's coordinates and address it directly.
        var local = LocalEventPoint(window, sel_registerName("convertPointFromScreen:"), location);
        var evt = MouseEvent(objc_getClass("NSEvent"),
            sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            type, local, 0, AppKitTime(), target, 0, 0, type == 5 ? 0 : 1, type is 1 or 6 ? 1f : 0f);
        DeliverToPicker(window, evt);
    }

    internal static void DeliveryKey(Window host, bool copy)
    {
        if (!DeliveryTarget(host) || !DeliveryAuthorized())
            throw new IOException("Refused keyboard event outside the foreground picker");
        nint text = CFStringCreateWithCString(0, copy ? "c" : "\r", 0x08000100);
        if (text == 0) throw new IOException("Missing key text");
        try
        {
            var window = NativeWindow(host);
            var number = Send(window, sel_registerName("windowNumber"));
            foreach (nuint type in new nuint[] { 10, 11 })
            {
                // Enter and Cmd+C can destroy the window on key-down.
                if (type == 11 && !DeliveryTarget(host)) break;
                var evt = KeyEvent(objc_getClass("NSEvent"),
                    sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
                    type, default, copy ? 1u << 20 : 0, AppKitTime(), number, 0, text, text, 0, (ushort)(copy ? 8 : 36));
                DeliverToPicker(window, evt);
            }
        }
        finally { CFRelease(text); }
    }
}
