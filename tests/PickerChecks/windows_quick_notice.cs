using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// No CLASSIC_NATIVE, no simulated icon, callbacks or Explorer process.
internal sealed class QuickNoticeJob : Application
{
    internal static string Session="";
    internal static bool Native;
    internal static void Log(string message)=>Console.WriteLine("FP "+message);

    [STAThread]
    public static int Main(string[] args)
    {
        static string Env(string key)=>Environment.GetEnvironmentVariable(key) ?? "";
        string temp=Env("RUNNER_TEMP");
        if (!OperatingSystem.IsWindows() || Environment.OSVersion.Version.Build is not (20348 or 26100) || Env("RUNNER_OS")!="Windows" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            !ulong.TryParse(Env("GITHUB_RUN_ID"),out _) || !Path.IsPathFullyQualified(temp) ||
            args is not ["native" or "fallback"] || !Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
                .Equals(Path.Combine(temp,"flypin-quick-publish"),StringComparison.OrdinalIgnoreCase)) return 2;
        Native=args[0]=="native";
        Session=Path.Combine(temp,"flypin-quick-session",args[0]);
        if (Path.Exists(Session) || !File.Exists(Path.Combine(temp,"flypin-quick-proof","checks.txt"))) return 2;
        Portable.Data=Directory.CreateDirectory(Path.Combine(Session,"env","data")).FullName;
        return AppBuilder.Configure<QuickNoticeJob>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }
    public override void Initialize()=>Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new IOException("Missing desktop lifetime");
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var owner=new SaveWindow();
                owner.ConfigureWorkbench();
                app.MainWindow=owner;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(38));
                await owner.ObserveQuickNotice(timeout.Token).WaitAsync(timeout.Token);
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                Log("error "+e.GetType().Name+" "+e.Message);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

internal static partial class WindowsQuickReveal
{
    static partial void Observe(string status) => QuickNoticeJob.Log("reveal "+status);
}

internal sealed partial class WindowsTrayNotice
{
    // Listen passively for the shell's actual NIN_* events for this ID.
    // Forward every message to the production listener without synthesizing any.
    private static readonly SubclassProc noticeObserver=Observe;
    private static nint Observe(nint hwnd,uint message,nuint w,nint l,nuint listener,nuint id)
    {
        if (message==TrayMessage && w==id && l is >=0x402 and <=0x405)
            QuickNoticeJob.Log(l switch
            {
                0x402=>"shell show", BalloonHide=>"shell hide", BalloonTimeout=>"shell timeout", _=>"shell click"
            });
        return DefSubclassProc(hwnd,message,w,l);
    }
    internal static Action ObserveIcon(TrayIcon icon)
    {
        if (Address(icon) is not { } slot || GetWindowThreadProcessId(slot.Window,out uint pid)!=GetCurrentThreadId() ||
            pid!=Environment.ProcessId || !SetWindowSubclass(slot.Window,noticeObserver,17,slot.Id))
            throw new IOException("No test-owned tray address");
        QuickNoticeJob.Log($"tray {slot.Window} {slot.Id}");
        return ()=>RemoveWindowSubclass(slot.Window,noticeObserver,17);
    }
}

public partial class SaveWindow
{
    internal async Task ObserveQuickNotice(CancellationToken token)
    {
        string session=QuickNoticeJob.Session;
        if (!workbench || IsVisible || tray!=null || registered.Count!=0 || canReactivate ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Expected a fresh hidden host");
        bool opened=false;
        Opened+=(_,_)=>opened=true;
        Action? detach=null;
        try
        {
            if (QuickNoticeJob.Native)
            {
                InstallTray();
                if (tray is not { IsVisible:true }) throw new IOException("Tray installation failed");
                detach=WindowsTrayNotice.ObserveIcon(tray);
            }
            else QuickNoticeJob.Log("no-tray");
            while (!File.Exists(Path.Combine(session,"save"))) await Task.Delay(20,token);
            string folder=Path.Combine(session,"快存 "+Environment.GetEnvironmentVariable("GITHUB_RUN_ID"));
            const string name="复拍, 确认 02.png";
            string path=Path.Combine(folder,name);
            Directory.CreateDirectory(folder);
            // A similar earlier item defeats false positives from the default
            // initial focus when /select merely opens the containing directory.
            using var frame=new SKBitmap(64,48,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(SKColors.Orange);
            File.WriteAllBytes(Path.Combine(folder,"复拍, 确认 01.png"),EditorInkRenderer.Png(frame));
            frame.Erase(SKColors.Teal);
            frame.SetPixel(13,18,SKColors.White);
            new QuickOptions(folder,name,false,true).Store();
            if (!await QuickWrite(this,frame,new(64,48,0,"",92,false,true)) || opened || IsVisible ||
                Message.Text!="已保存："+path || quickLocation!=path)
                throw new IOException("Wrong quick-save destination or main window opened");
            using var saved=SKBitmap.Decode(path);
            if (saved.Width!=64 || saved.Height!=48 || saved.GetPixel(13,18)!=SKColors.White ||
                saved.GetPixel(0,0)!=SKColors.Teal) throw new IOException("Wrong saved fixture");
            if (quickBalloon!=null && quickNotice==null)
                QuickNoticeJob.Log("native accepted pending="+quickBalloon.Pending);
            else if (quickBalloon==null && quickNotice is { IsVisible:true,Content:Button locate } popup &&
                AutomationProperties.GetHelpText(locate)==path && locate.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t=>t.Text==path && t.IsEffectivelyVisible))
            {
                popup.UpdateLayout();
                var center=locate.PointToScreen(new Point(locate.Bounds.Width/2,locate.Bounds.Height/2));
                if (popup.TryGetPlatformHandle() is not { HandleDescriptor:"HWND",Handle:var hwnd } ||
                    !locate.IsEffectivelyEnabled || locate.Bounds.Width<80 || locate.Bounds.Height<25)
                    throw new IOException("No live locate button");
                locate.AddHandler(Button.ClickEvent,(_,_)=>QuickNoticeJob.Log(
                    $"button click closed={!popup.IsVisible} reveal-error={Message.Text!="已保存："+path}"),
                    RoutingStrategies.Bubble,true);
                popup.Closed+=(_,_)=>QuickNoticeJob.Log("button popup closed");
                QuickNoticeJob.Log($"popup {hwnd} {center.X} {center.Y}");
            }
            else throw new IOException("No verifiable native or product notice");
            while (!File.Exists(Path.Combine(session,"done"))) await Task.Delay(25,token);
            if (opened || IsVisible || !File.Exists(path) || !QuickNoticeJob.Native && quickBalloon!=null)
                throw new IOException("Unexpected host or file state");
            QuickNoticeJob.Log("finished saved=true editor-opened=false");
        }
        finally { detach?.Invoke(); RemoveTray(); }
    }
}
