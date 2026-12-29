#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckThemeFlyout(Application program,Window owner,CancellationToken token)
    {
        using var image = new RenderTargetBitmap(new(900,580),new Vector(96,96));
        var picker = new RegionPicker(image,_ => throw new IOException("Unexpected capture"))
        {
            regionAction = _ => throw new IOException("Unexpected action"), recalled = new(40,40,770,318)
        };
        var window = new Window { Content=picker, Width=900, Height=580, Title="标注菜单" };
        window.Show(owner);
        try
        {
            var button = picker.toolButtons[RegionAction.Annotate];
            await InkUndoCase.Until(() => button.Bounds.Width > 0,"theme annotation button",token);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = picker.inkMenu ?? throw new IOException("No annotation menu");
            var items = menu.ItemsSource!.OfType<MenuItem>().ToArray();
            var normal = items.Single(i => Equals(i.Header,"箭头"));
            var disabled = items.Single(i => Equals(i.Header,"编辑选中样式"));
            var divider = menu.ItemsSource!.OfType<Separator>().First();
            await InkUndoCase.Until(() => menu.IsOpen && normal.Bounds.Width > 0 && divider.Bounds.Width > 0,
                "live annotation flyout",token);
            var panel = normal.GetVisualAncestors().OfType<MenuBase>().First();
            async Task Palette(bool dark)
            {
                var wanted = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                await InkUndoCase.Until(() => panel.ActualThemeVariant == wanted && divider.ActualThemeVariant == wanted,
                    "annotation flyout theme",token);
                bool Match(IBrush? brush,string day,string night) =>
                    brush is ISolidColorBrush color && color.Color == Color.Parse(dark ? night : day);
                Evidence.Check(menu.IsOpen && picker.inkMenu == menu && normal.IsEffectivelyVisible &&
                    normal.IsEffectivelyEnabled && !disabled.IsEffectivelyEnabled &&
                    Match(panel.Background,"#EAF4EF","#102E30") && Match(panel.BorderBrush,"#9AB9AE","#39635F") &&
                    Match(normal.Foreground,"#152F2A","#EFFAF2") && Match(disabled.Foreground,"#506B62","#9DB9B2") &&
                    Match(divider.Background,"#9AB9AE","#39635F"),
                    $"F10-15 {wanted} live annotation flyout {panel.Background}/{panel.BorderBrush}, " +
                    $"normal {normal.Foreground}, disabled {disabled.Foreground}, separator {divider.Background}");
            }
            await Palette(true);
            DesktopTheme.Apply(program,ThemePreference.LightIndex);
            await Palette(false);
        }
        finally { picker.inkMenu?.Hide(); window.Close(); picker.ReleasePreview(); }
    }
}

public partial class SaveWindow
{
    internal async Task CheckThemeFlowWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["caption","flyout"];
        string[] groups = Environment.GetEnvironmentVariable("FLYPIN_THEME_FLOW_WIN")?.Split(',') ?? all;
        if (groups.Except(all).Any() || groups.Distinct().Count() != groups.Length ||
            !OperatingSystem.IsWindows() || app.MainWindow != this || !workbench || IsVisible || tray != null ||
            closed || capturing || source != null || registered.Count != 0 || canReactivate ||
            Portable.Data != Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Application.Current is not { } program || program.PlatformSettings is LookPlatformColors ||
            DesktopTheme.Index != ThemePreference.SystemIndex || program.RequestedThemeVariant != ThemeVariant.Default)
            throw new IOException("Private, clean Windows theme host required");
        // This observes the native initial value. Never request a platform
        // colour change or substitute the platform service in this case.
        if (program.ActualThemeVariant == ThemeVariant.Dark &&
            program.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark)
            Evidence.Check(true,"F10-15 native dark first start before any in-app theme selection");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var writes = new Dictionary<(nint,int),(int Color,int HResult)>();
        if (WindowsCaptionTheme.Applied != null) throw new IOException("Another caption observer is active");
        if (groups.Contains("caption"))
            WindowsCaptionTheme.Applied = (handle,attribute,color,hr) => writes[(handle,attribute)] = (color,hr);
        try
        {
            Show();
            foreach (string group in groups)
            {
                DesktopTheme.Apply(program,ThemePreference.DarkIndex);
                if (group == "flyout") await RegionPicker.CheckThemeFlyout(program,this,limit.Token);
                else await CheckClassicCaptions(program,writes,limit.Token);
            }
        }
        finally
        {
            WindowsCaptionTheme.Applied = null;
            DesktopTheme.Apply(program,ThemePreference.SystemIndex);
            if (IsVisible) Hide();
        }
        Evidence.Check(!Directory.EnumerateFileSystemEntries(Portable.Data).Any(),
            "F10-15 transient application theme, no settings written");
    }

    private async Task CheckClassicCaptions(Application program,
        Dictionary<(nint,int),(int Color,int HResult)> writes,CancellationToken token)
    {
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int value,int size);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            throw new PlatformNotSupportedException("Windows 11 caption colour attributes are required");
        using var sample = new SKBitmap(144,68,SKColorType.Bgra8888,SKAlphaType.Premul);
        sample.Erase(SKColors.Teal);
        var chat = new QuestionWindow();
        var translate = new LanguageWindow("",() => sample.Copy(),this,null,LanguageTask.Overlay);
        Window[] windows = [this,chat,translate];
        var handles = new Dictionary<Window,nint>();
        try
        {
            chat.Show(this);
            translate.Show(this);
            var input = chat.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "Draft");
            var send = translate.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "sendTranslation");
            async Task Palette(bool dark)
            {
                var wanted = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                await InkUndoCase.Until(() => windows.All(w => w.IsVisible && w.ActualThemeVariant == wanted &&
                    w.Bounds.Width > 0) && input.Bounds.Width > 0 && send.Bounds.Width > 0,"live translation and question",token);
                bool Match(IBrush? brush,string day,string night) =>
                    brush is ISolidColorBrush color && color.Color == Color.Parse(dark ? night : day);
                Evidence.Check(Match(chat.Background,"#F3F8F6","#071D20") &&
                    Match(input.Background,"#FFFFFF","#123436") && Match(input.Foreground,"#152F2A","#EFFAF2") &&
                    Match(translate.Background,"#F3F8F6","#071D20") && Match(send.Background,"#14684F","#7CEEC0") &&
                    Match(send.Foreground,"#FFFFFF","#082920"),
                    $"F10-15 {wanted} chat {chat.Background}/{input.Background}/{input.Foreground}, " +
                    $"translation {translate.Background}/{send.Background}/{send.Foreground}");
                foreach (var window in windows)
                {
                    if (window.TryGetPlatformHandle() is not { HandleDescriptor:"HWND",Handle:var hwnd } ||
                        hwnd == 0 || GetWindowThreadProcessId(hwnd,out uint pid) == 0 || pid != Environment.ProcessId ||
                        handles.TryGetValue(window,out var saved) && saved != hwnd)
                        throw new IOException("F10-15 expected same application-owned caption");
                    handles[window] = hwnd;
                    var writeOnly = new List<int>();
                    int Read(int attribute)
                    {
                        int hr = DwmGetWindowAttribute(hwnd,attribute,out int value,sizeof(int));
                        if (attribute is 35 or 36)
                        {
                            if (!writes.TryGetValue((hwnd,attribute),out var set))
                                throw new IOException($"No DWM colour write for {window.GetType().Name} attribute {attribute}");
                            if (set.HResult != 0)
                                throw new IOException($"DWM colour write {attribute} failed, HRESULT 0x{set.HResult:X8}");
                            // Some desktops accept caption colours but reject the getter.
                            // Keep evidence of a successful native write separate from readback.
                            if (hr == unchecked((int)0x80070057))
                            {
                                writeOnly.Add(attribute);
                                return set.Color;
                            }
                            if (hr == 0 && value != set.Color)
                                throw new IOException($"DWM {attribute} read {value:X6} after writing {set.Color:X6}");
                        }
                        if (hr != 0) throw new IOException($"DWM title attribute {attribute} unavailable, HRESULT 0x{hr:X8}");
                        return value;
                    }
                    int frame = Read(20), background = Read(35), foreground = Read(36);
                    Evidence.Check((frame != 0) == dark && background == (dark ? 0x201D07 : 0xF6F8F3) &&
                        foreground == (dark ? 0xF2FAEF : 0x2A2F15),
                        $"F10-15 {wanted} {window.GetType().Name} DWM frame read={frame}, COLORREF {background:X6}/{foreground:X6} " +
                        (writeOnly.Count == 0 ? "set/read OK" : $"set S_OK, read E_INVALIDARG for {string.Join(",",writeOnly)}"));
                }
            }
            await Palette(true);
            writes.Clear();
            DesktopTheme.Apply(program,ThemePreference.LightIndex);
            await Palette(false);
        }
        finally
        {
            if (translate.IsVisible) translate.Close();
            if (chat.IsVisible) chat.Close();
        }
    }
}
#endif
