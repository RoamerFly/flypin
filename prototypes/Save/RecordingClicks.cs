using Avalonia;
using Avalonia.Threading;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Enabled only on request, during active capture. Also routes explicitly
// enabled presentation commands through the fixed shortcut list.
internal static partial class DesktopCapture
{
    internal sealed partial class RecordingClicks : IDisposable
    {
        [DllImport("user32")] private static extern short GetAsyncKeyState(int button);

        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(28) };
        private readonly PixelRect area, region;
        private readonly PixelSize frame;
        private readonly Action<PixelPoint, bool> clicked;
        private readonly Action<string> shortcut;
        private readonly Action<string> failed;
        private PixelRect? shortcutTarget;
        private X11Fullscreen? x11Cues;
        private nint display, root;
        private int previous;
        private bool primed;

        internal RecordingClicks(PixelRect area, PixelRect region, PixelSize frame,
            Action<PixelPoint, bool> clicked, Action<string> shortcut, Action<string> failed)
        {
            this.area = area;
            this.region = region;
            this.frame = frame;
            this.clicked = clicked;
            this.shortcut = shortcut;
            this.failed = failed;
            timer.Tick += (_, _) => Sample();
        }

        internal static PixelPoint? Map(PixelRect area, PixelRect region, PixelSize frame, PixelPoint at)
        {
            // Avalonia rectangle hit testing includes the far edge. Pixel indices do not.
            if (area.Width <= 0 || area.Height <= 0 || at.X < area.X || at.Y < area.Y ||
                at.X >= area.Right || at.Y >= area.Bottom) return null;
            int x = (int)(((long)at.X - area.X) * frame.Width / area.Width);
            int y = (int)(((long)at.Y - area.Y) * frame.Height / area.Height);
            if (x < region.X || y < region.Y || x >= region.Right || y >= region.Bottom) return null;
            return new PixelPoint(x - region.X, y - region.Y);
        }

        internal void Start(PixelRect? commandsIn)
        {
            if (timer.IsEnabled) return;
            shortcutTarget = commandsIn != null && SupportsShortcuts() ? commandsIn : null;
            primed = false;
            timer.Start();
            Sample();
        }

        private void Sample()
        {
            try
            {
                PixelPoint? pointer = null;
                int buttons;
                if (OperatingSystem.IsWindows())
                {
                    buttons = (GetAsyncKeyState(1) < 0 ? 1 : 0) | (GetAsyncKeyState(2) < 0 ? 2 : 0);
                    if ((buttons & ~previous) != 0 && GetCursorPos(out var p)) pointer = new(p.X, p.Y);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    buttons = MacPointer.PressedMouseButtons();
                    if ((buttons & ~previous) != 0) pointer = MacPointer.CurrentMousePoint();
                }
                else if (OperatingSystem.IsLinux() && RecordingHost.LocalX11 && !UsesPortal)
                {
                    if (display == 0)
                    {
                        display = XOpenDisplay(0);
                        if (display == 0) throw new IOException("无法连接 X11 桌面。");
                        root = XDefaultRootWindow(display);
                    }
                    if (XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out uint state) == 0)
                    {
                        primed = false;
                        commands.Reset();
                        return;
                    }
                    buttons = ((state & 256) != 0 ? 1 : 0) | ((state & 1024) != 0 ? 2 : 0);
                    pointer = new(x, y);
                }
                else throw new IOException("此共享方式请在标注面板手动添加。");
                int pressed = primed ? buttons & ~previous : 0;
                primed = true;
                previous = buttons;
                if (shortcutTarget is { } target && CommandCue(target) is string label) shortcut(label);
                if (pressed == 0) return;
                if (pointer == null) throw new IOException("未取得鼠标位置。");
                if (Map(area, region, frame, pointer.Value) is PixelPoint point)
                    clicked(point, (pressed & 2) != 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException
                or EntryPointNotFoundException or InvalidOperationException)
            {
                Stop();
                failed(e is IOException ? e.Message : "系统无法显示点击位置，请在标注面板手动添加。");
            }
        }

        internal void Stop()
        {
            timer.Stop();
            shortcutTarget = null;
            commands.Reset();
            x11Cues?.Dispose();
            x11Cues = null;
            if (display != 0)
            {
                XCloseDisplay(display);
                display = 0;
            }
        }

        public void Dispose() => Stop();
    }
}

internal static partial class MacPointer
{
    [DllImport(CG)] private static extern byte CGEventSourceButtonState(int source, uint button);

    internal static int PressedMouseButtons() =>
        (CGEventSourceButtonState(0, 0) != 0 ? 1 : 0) | (CGEventSourceButtonState(0, 1) != 0 ? 2 : 0);

    internal static PixelPoint? CurrentMousePoint()
    {
        var evt = CGEventCreate(0);
        if (evt == 0) return null;
        try
        {
            var pos = CGEventGetLocation(evt);
            return new((int)Math.Floor(pos.X), (int)Math.Floor(pos.Y));
        }
        finally { CFRelease(evt); }
    }
}
