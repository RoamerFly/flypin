using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;

namespace FlyPin.Desktop;

// AuroraWindow.ApplyCaption (1.0.1). Only set attributes of this application's
// own decorated HWNDs. Windows 10 supports dark frames but not custom colours.
internal static class WindowsCaptionTheme
{
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private static IDisposable? opened;
#if CLASSIC_NATIVE
    // Observe the actual Win32 result, without substituting a test renderer.
    internal static Action<nint,int,int,int>? Applied { get; set; }
#endif

    internal static void Initialize()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)) return;
        opened ??= Window.WindowOpenedEvent.AddClassHandler<Window>((window,_) =>
        {
            if (window.WindowDecorations != WindowDecorations.Full) return;
            window.ActualThemeVariantChanged -= Refresh;
            window.ActualThemeVariantChanged += Refresh;
            Refresh(window,EventArgs.Empty);
        },RoutingStrategies.Direct|RoutingStrategies.Bubble);
    }

    private static void Refresh(object? sender,EventArgs args)
    {
        if (sender is not Window window || window.WindowDecorations != WindowDecorations.Full ||
            window.TryGetPlatformHandle() is not { HandleDescriptor:"HWND", Handle:var hwnd } || hwnd == 0 ||
            GetWindowThreadProcessId(hwnd,out uint pid) == 0 || pid != Environment.ProcessId ||
            Application.Current is not { } app) return;
        try
        {
            int dark = window.ActualThemeVariant == ThemeVariant.Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd,20,ref dark,sizeof(int));
            if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)) return;
            void ColorAttribute(int attribute,string key)
            {
                if (!app.TryGetResource(key,window.ActualThemeVariant,out var value) ||
                    value is not ISolidColorBrush brush) return;
                var c = brush.Color;
                int rgb = c.R | (c.G << 8) | (c.B << 16);
                int hr = DwmSetWindowAttribute(hwnd,attribute,ref rgb,sizeof(int));
#if CLASSIC_NATIVE
                Applied?.Invoke(hwnd,attribute,rgb,hr);
#endif
            }
            ColorAttribute(35,"FlyPinNight");
            ColorAttribute(36,"FlyPinLight");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // A desktop without DWM keeps its normal system frame.
        }
    }
}
