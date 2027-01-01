using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static class SnapTestEntry
{
    [STAThread]
    public static int Main(string[] args) =>
        args is ["--snap-controls"] ? DesktopCapture.RunControlWorker() : DesktopCase.Main(args);
}

public partial class SaveWindow
{
    [DllImport("user32", CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateWindowExW(uint extended,string name,string text,uint style,
        int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32", CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint SendMessageW(nint handle,uint message,nint arg,string text);
    [DllImport("user32", ExactSpelling=true)]
    private static extern nint SendMessageW(nint handle,uint message,nint arg,out ItemBox item);
    [StructLayout(LayoutKind.Sequential)]
    private struct ItemBox { public int Left,Top,Right,Bottom; }
    [DllImport("user32")] private static extern bool DestroyWindow(nint handle);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint handle,int index,System.Text.StringBuilder name,int size,out int needed);

    internal Task<string> RunDesktopCase(string directory,CancellationToken stop)
    {
        var desktop = new System.Text.StringBuilder(256);
        if (!OperatingSystem.IsWindows() || !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,desktop,512,out _) ||
            !desktop.ToString().StartsWith("FlyPin-",StringComparison.Ordinal))
            throw new IOException("Private Windows desktop required");
        Hide();
        return TestNewControls(stop);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<string> TestNewControls(CancellationToken stop)
    {
        static (nint Handle,PixelRect Row) MakeList(int x)
        {
            nint hwnd = CreateWindowExW(0x08000080,"LISTBOX","",0x90000140,x,80,300,140,0,0,0,0);
            if (hwnd == 0) throw new IOException("Cannot create test list");
            foreach (var item in new[] {"假数据甲","测试条目","假数据丙"})
                if (SendMessageW(hwnd,0x180,0,item) < 0) throw new IOException("Cannot append list row");
            if (SendMessageW(hwnd,0x198,1,out ItemBox row)<0) throw new IOException("Cannot measure native row");
            return (hwnd,new PixelRect(x+row.Left,80+row.Top,row.Right-row.Left,row.Bottom-row.Top));
        }
        var (first,a) = MakeList(80);
        var (second,b) = MakeList(420);
        var area = new PixelRect(0,0,1024,640);
        var overlay = CreateWindowExW(0x08000080,"STATIC","",0x90000000,0,0,1024,640,0,0,0,0);
        try
        {
            var legacy = await Task.Run(() => DesktopCapture.LegacyControlBoxes(first),stop);
            if (!legacy.Contains(a))
                throw new IOException($"Missing MSAA row {a}, actual {string.Join(" / ",legacy)}");
            using var pixels = new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
            pixels.Erase(SKColors.Teal);
            var targets = await Task.Run(() => SnapTargets.Read(area,area.Size,stop,true,overlay),stop);
            var p = new PixelPoint(a.X+6,a.Y+5);
            var q = new PixelPoint(b.X+6,b.Y+5);
            int stale = 0, visible = 0;
            var old = targets.LoadControls(p,()=>stale++);
            await Task.Delay(20,stop);
            var fresh = targets.LoadControls(q,()=>visible++);
            await Task.WhenAll(old,fresh).WaitAsync(stop);
            var row = targets.Hit(pixels,q);
            if (stale!=0 || visible!=1 || row!=b)
                throw new IOException($"List switch and transparent overlay expected {b}, actual {row}, refreshes {stale}/{visible}");
            await RegionPicker.CheckRefreshTargets(pixels,area,targets,b,stop);
            return "F01-06 F01-38 real Win32 list / MSAA row, isolated UIA+MSAA worker, pending hover superseded, transparent refresh overlay ignored, F2 bound to replacement frame, Esc";
        }
        finally
        {
            if (overlay!=0) DestroyWindow(overlay);
            DestroyWindow(first);
            DestroyWindow(second);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckRefreshTargets(SKBitmap image,PixelRect area,SnapTargets refreshed,
        PixelRect row,CancellationToken stop)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Expected a desktop application");
        var selection = Select(image,area,desktop:area,revoked:stop,action:_=>{});
        Window? Host() => desktop.Windows.SingleOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
        while (Host()==null && !selection.IsCompleted) await Task.Delay(20,stop);
        var host = Host() ?? throw new IOException("Selector missing");
        await Task.Delay(80,stop);
        var picker = host.GetVisualDescendants().OfType<RegionPicker>().Single();
        if (picker.targets?.Elements != true) throw new IOException("Control detection must default to enabled");
        picker.targets = refreshed;
        var rect = picker.ContentRect();
        var point = new Point(rect.X+(row.X+6)*rect.Width/area.Width,rect.Y+(row.Y+5)*rect.Height/area.Height);
        picker.Hover(point);
        if (picker.hover!=row) throw new IOException("Full picker lost control on replacement frame");
        void Press(Key key) => host.RaiseEvent(new KeyEventArgs { Key=key,RoutedEvent=KeyDownEvent });
        Press(Key.F2);
        if (refreshed.Elements || picker.hover!=new PixelRect(420,80,300,140))
            throw new IOException("F2 did not switch refreshed frame to window-only targeting");
        Press(Key.F2);
        if (!refreshed.Elements || picker.hover!=row) throw new IOException("F2 failed to restore row targeting");
        Press(Key.Escape);
        if (await selection.WaitAsync(stop)!=null) throw new IOException("Escape committed a capture");
    }
}
