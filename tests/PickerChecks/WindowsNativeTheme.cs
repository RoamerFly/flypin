using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlyPin.Core;
using Microsoft.Win32;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// This entry point deliberately never calls the synthetic LookDesktopScope.
internal sealed class WindowsNativeTheme : Application
{
    [STAThread]
    public static int Main()
    {
        static string Env(string key)=>Environment.GetEnvironmentVariable(key) ?? "";
        string temp=Env("RUNNER_TEMP");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,26100) || Env("RUNNER_OS")!="Windows" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            !ulong.TryParse(Env("GITHUB_RUN_ID"),out _) || Env("FLYPIN_NATIVE_THEME_CASE")!=Env("GITHUB_RUN_ID") ||
            !Path.IsPathFullyQualified(temp) || !Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(
                Path.Combine(temp,"theme-build","bin","FlyPin.Save","release"),StringComparison.OrdinalIgnoreCase))
            return 2;
        Evidence.Root=Path.Combine(temp,"flypin-theme-proof");
        string session=Path.Combine(temp,"flypin-theme-session");
        if (Path.Exists(session) || !File.Exists(Path.Combine(Evidence.Root,"checks.txt"))) return 2;
        Portable.Data=Directory.CreateDirectory(Path.Combine(session,"env","data")).FullName;
        return AppBuilder.Configure<WindowsNativeTheme>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize()=>Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Windows desktop lifetime required");
        desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                bool captionOnly=Environment.GetEnvironmentVariable("FLYPIN_CAPTION_ONLY")=="1";
                if (!captionOnly) RequireDarkDesktop();
                DesktopTheme.Initialize(this);
                var host=new SaveWindow();
                host.ConfigureWorkbench();
                desktop.MainWindow=host;
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                if (captionOnly) await ObserveCaption(host,desktop,limit.Token).WaitAsync(limit.Token);
                else await host.CheckNativeTheme(this,desktop,limit.Token).WaitAsync(limit.Token);
                Evidence.Check(true,"PASS");
                desktop.Shutdown(0);
            }
            catch (Exception error)
            {
                File.AppendAllText(Path.Combine(Evidence.Root,"checks.txt"),"FAIL "+error.Message+"\n");
                Console.Error.WriteLine(error);
                desktop.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private async Task ObserveCaption(SaveWindow host,IClassicDesktopStyleApplicationLifetime desktop,CancellationToken token)
    {
        if (WindowsCaptionTheme.Applied!=null || PlatformSettings is LookPlatformColors ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Fresh caption case required");
        var writes=new Dictionary<(nint,int),(int rgb,int hr)>();
        WindowsCaptionTheme.Applied=(hwnd,id,color,status)=>writes[(hwnd,id)]=(color,status);
        host.WindowStartupLocation=WindowStartupLocation.Manual;
        host.Width=900; host.Height=590; host.Position=new(38,32);
        nint original=0;
        bool verified=true;
        try
        {
            foreach (bool dark in new[]{true,false})
            {
                writes.Clear();
                DesktopTheme.Apply(this,dark ? ThemePreference.DarkIndex : ThemePreference.LightIndex);
                if (!host.IsVisible) host.Show();
                host.Activate();
                await InkUndoCase.Until(()=>host.IsActive && host.ActualThemeVariant==
                    (dark ? ThemeVariant.Dark : ThemeVariant.Light),"active caption",token);
                await Task.Delay(650,token);
                var hwnd=ThemeWindowProof.Handle(host,dark);
                if ((original!=0 && original!=hwnd) || desktop.Windows.Single(w=>w.IsVisible)!=host)
                    throw new IOException("Expected the same single workbench HWND");
                original=hwnd;
                string name=dark ? "dark" : "light";
                int bg=dark?0x201D07:0xF6F8F3,fg=dark?0xF2FAEF:0x2A2F15;
                Evidence.Check(writes.GetValueOrDefault((hwnd,35))==(bg,0) && writes.GetValueOrDefault((hwnd,36))==(fg,0),
                    $"F10-15 {name} DWM set caption and text S_OK, COLORREF {bg:X6}/{fg:X6}");
                verified &= ThemeWindowProof.Caption(hwnd,name,dark,composed:true);
            }
            Evidence.Check(verified,"F10-15 exact composed native caption background and text colours for both themes");
        }
        finally { WindowsCaptionTheme.Applied=null; host.Hide(); }
    }

    internal void RequireDarkDesktop()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var native=PlatformSettings;
        var platform=native?.GetColorValues().ThemeVariant;
        Evidence.Check(key?.GetValue("AppsUseLightTheme") is 0 && key.GetValue("SystemUsesLightTheme") is 0 &&
            native is not LookPlatformColors && platform==PlatformThemeVariant.Dark,
            $"F10-15 desktop HKCU dark, actual native provider {native?.GetType().Name}, palette={platform}");
    }
}

public partial class SaveWindow
{
    internal async Task CheckNativeTheme(WindowsNativeTheme app,IClassicDesktopStyleApplicationLifetime desktop,
        CancellationToken token)
    {
        Evidence.Check(workbench && !IsVisible && !canReactivate && tray==null && registered.Count==0 &&
            !Directory.EnumerateFileSystemEntries(Portable.Data).Any() && DesktopTheme.Index==ThemePreference.SystemIndex &&
            app.RequestedThemeVariant==ThemeVariant.Default && app.ActualThemeVariant==ThemeVariant.Dark,
            $"F10-15 fresh first start follows system, requested={app.RequestedThemeVariant} resolved={app.ActualThemeVariant}");
        var editor=new PreferenceEditor(this,new ClassicPreferences());
        await editor.ObserveNativeTheme(app,desktop,token);
    }

    private sealed partial class PreferenceEditor
    {
        internal async Task ObserveNativeTheme(WindowsNativeTheme app,IClassicDesktopStyleApplicationLifetime desktop,
            CancellationToken token)
        {
            PrepareLookPage("外观");
            host.WindowStartupLocation=view.WindowStartupLocation=WindowStartupLocation.Manual;
            // Keep both decorated windows within the hosted 1024x768
            // work area, with the workbench title above the settings page.
            host.Width=900; host.Height=590; host.Position=new(20,24);
            view.Width=800; view.Height=540; view.Position=new(140,102);
            host.Show();
            view.Show();
            ContextMenu? menu=null;
            var windows=new[]{host,(Window)view};
            var handles=new Dictionary<Window,nint>();
            try
            {
                await InkUndoCase.Until(()=>view.Rows.GetVisualDescendants().OfType<ComboBox>().Any() &&
                    host.Bounds.Width>0,"native appearance page",token);
                var picker=view.Rows.GetVisualDescendants().OfType<ComboBox>().Single();
                var target=host.GetVisualDescendants().OfType<Button>().Single(b=>
                    b.Content as string=="打开图片为贴图…" && b.ContextMenu!=null);
                host.Activate();
                await InkUndoCase.Until(()=>host.IsActive,"native workbench activation",token);
                // The native popup may open at the runner cursor, even over
                // the title. Sample that strip outside the popup's lifetime.
                await Task.Delay(400,token);
                handles[host]=ThemeWindowProof.Handle(host,true);
                ThemeWindowProof.Caption(handles[host],"dark",true);
                menu=target.ContextMenu!;
                menu.Open(target);
                var item=menu.Items.OfType<MenuItem>().First();
                await InkUndoCase.Until(()=>menu.IsOpen && item.Bounds.Width>0,"native menu",token);
                var popup=TopLevel.GetTopLevel(menu);
                async Task Observe(bool dark)
                {
                    var theme=dark ? ThemeVariant.Dark : ThemeVariant.Light;
                    await InkUndoCase.Until(()=>windows.All(w=>w.IsVisible && w.ActualThemeVariant==theme) &&
                        menu.ActualThemeVariant==theme && item.ActualThemeVariant==theme,"palette "+theme,token);
                    await Task.Delay(400,token);
                    bool Match(IBrush? brush,string day,string night)=>
                        brush is ISolidColorBrush color && color.Color==Color.Parse(dark?night:day);
                    Evidence.Check(desktop.Windows.Where(w=>w.IsVisible).ToHashSet().SetEquals(windows) &&
                        windows.All(w=>Match(w.Background,"#F3F8F6","#071D20")) &&
                        Match(host.Message.Foreground,"#152F2A","#EFFAF2") &&
                        menu.IsOpen && target.ContextMenu==menu && item.IsEffectivelyVisible &&
                        popup!=null && TopLevel.GetTopLevel(menu)==popup &&
                        Match(menu.Background,"#EAF4EF","#102E30") && Match(menu.BorderBrush,"#9AB9AE","#39635F") &&
                        Match(item.Foreground,"#152F2A","#EFFAF2"),
                        $"F10-15 {theme} both live windows {host.Background}/{view.Background}, same open popup "+
                        $"{menu.Background}/{menu.BorderBrush}/{item.Foreground}");
                    foreach (var window in windows)
                    {
                        var hwnd=ThemeWindowProof.Handle(window,dark);
                        if (handles.TryGetValue(window,out var before) && before!=hwnd)
                            throw new IOException("A window was recreated during the theme switch");
                        handles[window]=hwnd;
                    }
                    string name=dark?"dark":"light";
                    await Evidence.Snap(host,name+"-workbench");
                    await Evidence.Snap(view,name+"-preferences");
                    using var rendered=new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(menu.Bounds.Width),
                        (int)Math.Ceiling(menu.Bounds.Height)),new Vector(96,96));
                    rendered.Render(menu);
                    rendered.Save(Path.Combine(Evidence.Root,name+"-popup.png"),new PngBitmapEncoderOptions());
                }
                await Observe(true);
                if (picker.SelectedIndex!=0 || !picker.Items.Cast<string>().SequenceEqual(["跟随系统","浅色","深色"]))
                    throw new IOException("Unexpected theme choices");
                picker.SelectedIndex=1;
                if (draft.Theme!=ThemePreference.LightIndex || DesktopTheme.Index!=ThemePreference.SystemIndex)
                    throw new IOException("The selection did not remain pending");
                // Use the same production preference commit as S116, keeping
                // the open settings page and menu alive across the change.
                await CommitPreferences(_=>throw new IOException("Unexpected startup change"));
                await Observe(false);
                app.RequireDarkDesktop();
                Evidence.Check(ThemePreference.Read(Data)==ThemePreference.LightIndex &&
                    app.RequestedThemeVariant==ThemeVariant.Light && app.ActualThemeVariant==ThemeVariant.Light,
                    "F10-15 light saved with Windows still dark, same workbench, preferences and expanded menu");
                menu.Close();
                host.Activate();
                await InkUndoCase.Until(()=>!menu.IsOpen && host.IsActive,"light workbench activation",token);
                await Task.Delay(400,token);
                if (ThemeWindowProof.Handle(host,false)!=handles[host]) throw new IOException("Workbench replaced");
                ThemeWindowProof.Caption(handles[host],"light",false);
            }
            finally { menu?.Close(); view.Close(); host.Hide(); }
        }
    }
}

internal static class ThemeWindowProof
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X,Y; }
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int value,int size);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd,ref Pt point);
    [DllImport("user32")] private static extern nint GetWindowDC(nint window);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern nint WindowFromPoint(Pt point);
    [DllImport("user32")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("dwmapi")] private static extern int DwmFlush();
    [DllImport("user32")] private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleBitmap(nint dc,int w,int h);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("gdi32")] private static extern bool BitBlt(nint dc,int x,int y,int w,int h,nint src,int sx,int sy,int op);

    internal static nint Handle(Window window,bool dark)
    {
        if (window.TryGetPlatformHandle() is not { HandleDescriptor:"HWND",Handle:var hwnd } || hwnd==0 ||
            GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid!=Environment.ProcessId ||
            DwmGetWindowAttribute(hwnd,20,out int frame,sizeof(int))!=0 || (frame!=0)!=dark)
            throw new IOException("Unexpected native caption for "+window.GetType().Name);
        if (!GetWindowRect(hwnd,out var bounds)) throw new IOException("Missing native window geometry");
        Evidence.Check(true,$"F10-15 {window.GetType().Name} DWM dark attribute={frame} "+
            $"bounds={bounds.L},{bounds.T}..{bounds.R},{bounds.B}");
        return hwnd;
    }

    // Only the title strip of our own process. Client screenshots above
    // are rendered separately and never used to infer system frame colours.
    internal static bool Caption(nint hwnd,string name,bool dark,bool composed=false)
    {
        Pt client=default;
        if (!GetWindowRect(hwnd,out var rect) || !ClientToScreen(hwnd,ref client))
            throw new IOException("No native workbench title rectangle");
        // The original mode uses window-local coordinates. Only the separate
        // foreground-only probe below may sample the composited title strip.
        int left=client.X-rect.L+28,top=10,width=284,height=client.Y-rect.T-top-2;
        if (height is <8 or >64 || left<0 || left+width>rect.R-rect.L ||
            GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid!=Environment.ProcessId)
            throw new IOException($"Unexpected workbench title strip {left},{top} {width}x{height}, client {client.X},{client.Y}");
        void ConfirmVisible()
        {
            if (GetForegroundWindow()!=hwnd || !GetWindowRect(hwnd,out var current) || !current.Equals(rect))
                throw new IOException("Workbench moved or is no longer foreground");
            for (int y=top;y<top+height;y++)
            for (int x=left;x<left+width;x++)
            {
                nint hit=WindowFromPoint(new Pt { X=x,Y=y });
                if (hit==hwnd) continue;
                if (hit==0 || GetAncestor(hit,2)!=hwnd || GetWindowThreadProcessId(hit,out uint owner)==0 ||
                    owner!=Environment.ProcessId) throw new IOException($"Workbench title obscured at {x},{y}");
            }
        }
        if (composed)
        {
            left+=rect.L; top+=rect.T;
            Marshal.ThrowExceptionForHR(DwmFlush());
            ConfirmVisible();
        }
        nint screen=composed ? GetDC(0) : GetWindowDC(hwnd);
        nint memory=CreateCompatibleDC(screen), image=CreateCompatibleBitmap(screen,width,height);
        nint previous=SelectObject(memory,image);
        try
        {
            if (screen==0 || memory==0 || image==0 || previous==0 ||
                !BitBlt(memory,0,0,width,height,screen,left,top,composed ? 0x40cc0020 : 0x00cc0020))
                throw new IOException("Cannot read workbench title strip");
            if (composed) ConfirmVisible();
            using var pixels=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque);
            int background=0,foreground=0,nearText=0,nearest=256;
            var colors=new Dictionary<uint,int>();
            uint text=dark?0xF2FAEFu:0x2A2F15u;
            for (int y=0;y<height;y++)
            for (int x=0;x<width;x++)
            {
                uint rgb=GetPixel(memory,x,y);
                if (rgb==(dark?0x201D07:0xF6F8F3)) background++;
                if (rgb==text) foreground++;
                colors[rgb]=colors.GetValueOrDefault(rgb)+1;
                int delta=Math.Max(Math.Abs((byte)rgb-(byte)text),Math.Max(
                    Math.Abs((byte)(rgb>>8)-(byte)(text>>8)),Math.Abs((byte)(rgb>>16)-(byte)(text>>16))));
                nearest=Math.Min(nearest,delta);
                if (delta<=8) nearText++;
                pixels.SetPixel(x,y,new SKColor((byte)rgb,(byte)(rgb>>8),(byte)(rgb>>16)));
            }
            using var png=pixels.Encode(SKEncodedImageFormat.Png,100);
            File.WriteAllBytes(Path.Combine(Evidence.Root,name+"-caption.png"),png.ToArray());
            File.AppendAllText(Path.Combine(Evidence.Root,"checks.txt"),
                $"F10-15 observed {name} native title exact background={background}, text={foreground} of {width*height}\n");
            bool confirmed=background>width*height/2 && foreground>0;
            if (composed)
            {
                string dominant=string.Join(", ",colors.OrderByDescending(entry=>entry.Value).Take(4).Select(entry=>
                    $"#{(byte)entry.Key:X2}{(byte)(entry.Key>>8):X2}{(byte)(entry.Key>>16):X2}={entry.Value}"));
                string result=confirmed ? "exact colours confirmed" : background<=width*height/2 ?
                    "DWM accepted colour but composed background differs" : "exact glyph colour unconfirmed";
                File.AppendAllText(Path.Combine(Evidence.Root,"checks.txt"),
                    $"F10-15 {name} foreground title {left},{top} {width}x{height}, top RGB {dominant}, "+
                    $"within 8 of text={nearText}, minimum channel distance={nearest}, {result}\n");
            }
            return confirmed;
        }
        finally
        {
            SelectObject(memory,previous);
            DeleteObject(image);
            DeleteDC(memory);
            ReleaseDC(composed ? 0 : hwnd,screen);
        }
    }
}
