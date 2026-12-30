using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// This entry point is linked only by linux_feedback.targets. There is no
// CLASSIC_NATIVE clipboard override. A second process must finish pasting
// before the selection owner exits, especially on Wayland.
internal sealed class LinuxFeedback : Application
{
    internal static string Env(string name)=>Environment.GetEnvironmentVariable(name) ?? "";
    [STAThread]
    public static int Main()
    {
        if (OperatingSystem.IsMacOS()) return StartMac();
        string home=Env("HOME");
        bool wayland=Env("XDG_SESSION_TYPE")=="wayland";
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || !Path.IsPathFullyQualified(home) ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-feedback-") ||
            Env("XDG_RUNTIME_DIR")!=home || !Env("XAUTHORITY").Contains("xvfb-run.") ||
            (wayland ? Env("WAYLAND_DISPLAY")!="flypin-feedback" || Env("DISPLAY")!="" :
                !Env("DISPLAY").StartsWith(':') || Env("WAYLAND_DISPLAY")!="") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            !int.TryParse(Env("FLYPIN_FEEDBACK_RECEIVER_PID"),out int pid) || pid==Environment.ProcessId)
            return 2;
        Portable.Data=Directory.CreateDirectory(Path.Combine(home,"FlyPin","env","data")).FullName;
        if (Directory.EnumerateFileSystemEntries(Portable.Data).Any()) return 2;
        var builder=AppBuilder.Configure<LinuxFeedback>().UsePlatformDetect();
        if (wayland) builder.UseWayland();
        return builder.StartWithClassicDesktopLifetime([]);
    }

    private static int StartMac()
    {
        var root=Env("FLYPIN_FEEDBACK_ROOT");
        if (Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("RUNNER_OS")!="macOS" || !ulong.TryParse(Env("GITHUB_RUN_ID"),out _) ||
            !Path.IsPathFullyQualified(root) || Path.GetDirectoryName(root)!=Env("RUNNER_TEMP") ||
            !Path.GetFileName(root).StartsWith("flypin-feedback-") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(root,"FlyPin") ||
            !int.TryParse(Env("FLYPIN_FEEDBACK_RECEIVER_PID"),out int peer) || peer==Environment.ProcessId ||
            !File.Exists(Path.Combine(root,"receiver")) || File.ReadAllText(Path.Combine(root,"receiver"))!=peer.ToString())
            return 2;
        Portable.Data=Directory.CreateDirectory(Path.Combine(root,"FlyPin","env","data")).FullName;
        if (Directory.EnumerateFileSystemEntries(Portable.Data).Any()) return 2;
        return AppBuilder.Configure<LinuxFeedback>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new InvalidOperationException("Desktop lifetime required");
        var host=new SaveWindow();
        desktop.MainWindow=host;
        // ActivateEditor can remap a Wayland toplevel. A second Opened
        // notification must not start another copy or signal ready twice.
        bool started=false;
        host.Opened += (_,_) => Dispatcher.UIThread.Post(async () => {
            if (started) return;
            started=true;
            try
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
                var root=Env(OperatingSystem.IsMacOS() ? "FLYPIN_FEEDBACK_ROOT" : "HOME");
                await host.LinuxFeedbackCase(root,Env("FLYPIN_FEEDBACK_MODE"),stop.Token).WaitAsync(stop.Token);
                desktop.Shutdown(0);
            }
            catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task LinuxFeedbackCase(string directory,string mode,CancellationToken stop)
    {
        string backend=PlatformImpl?.GetType().Assembly.GetName().Name ?? "";
        if (backend!=(OperatingSystem.IsMacOS() ? "Avalonia.Native" :
            LinuxFeedback.Env("XDG_SESSION_TYPE")=="wayland" ? "Avalonia.Wayland" : "Avalonia.X11"))
            throw new IOException("Unexpected native backend: "+backend);
        int format=mode switch { "both"=>0, "image"=>1, "text"=>2, _=>throw new ArgumentException("Unknown case") };
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
        DesktopTheme.Initialize(Application.Current!);
        DesktopTheme.Appearance=DesktopTheme.Appearance with { FeedbackFormat=format };
        ConfigureWorkbench();

        // S165 sample, staged directly in the editor. This transfer test
        // does not require the Windows archive save/reopen round trip.
        using var baseline=new SKBitmap(240,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        baseline.Erase(new SKColor(20,60,90));
        PinMark[] marks=[new(PinTool.Cover,0xffca2430,5,[new(40,34),new(60,54)])];
        using var rendered=EditorInkRenderer.Render(baseline,marks);
        LoadSelection(rendered,baseline,marks,null,null);
        await pendingPreview.WaitAsync(stop);
        baselineTime=new DateTime(2023,3,2,14,36,0);
        repeatedAt=new DateTime(2023,3,3,14,45,0);
        workbenchNote!.Text=$"复核 {mode} 甲与乙";
        var original=EditorInkRenderer.Png(baseline);
        using var second=baseline.Copy();
        if (mode!="text") second.Erase(new SKColor(64,150,90));
        workbenchAfter=EditorInkRenderer.Png(second);
        ActivateEditor(false);
        await ShowComparison(original,workbenchAfter,marks,stop);
        if (OperatingSystem.IsMacOS() && mode!="image")
        {
            string change=mode=="text" ? "未检出显著差异" : "橙色区域发生变化";
            File.WriteAllText(Path.Combine(directory,"expected.txt"),
                $"前后对照  ·  240 × 120 px\n基准 {baselineTime:g}  /  复拍 {repeatedAt:g}  /  {change}\n复核 {mode} 甲与乙");
        }
        if (mode!="text")
        {
            // Reference uses the known fixture and its caption, never data
            // copied from the clipboard or the workbench copy operation.
            var diff=new ReviewDiff(original,workbenchAfter,marks,repeatedAt,stop);
            byte[] right=PinWindow.Flatten(diff.Highlight(diff.Regions([],stop)),marks);
            string label=$"前后对照  ·  240 × 120 px\r\n基准 {baselineTime:g}  /  复拍 {repeatedAt:g}  /  橙色区域发生变化\r\n复核 {mode} 甲与乙";
            File.WriteAllBytes(Path.Combine(directory,"expected.png"),
                LegacyReview.Compare(PinWindow.Flatten(original,marks),right,label));
        }

        var command=workbenchCommands["复制图文反馈"];
        command.BringIntoView();
        while (!command.IsEffectivelyEnabled || !command.IsEffectivelyVisible || comparisonView==null ||
               backend=="Avalonia.Wayland" && !IsActive) await Task.Delay(25,stop);
        command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string done=mode switch { "image"=>"反馈图已复制。", "text"=>"反馈文字已复制。", _=>"已复制图片与文字，粘贴格式取决于目标应用。" };
        while (Message.Text!=done)
        {
            if (Message.Text?.StartsWith("无法复制反馈。")==true) throw new IOException(Message.Text);
            await Task.Delay(20,stop);
        }
        File.WriteAllText(Path.Combine(directory,"ready.tmp"),backend+" "+Environment.ProcessId);
        File.Move(Path.Combine(directory,"ready.tmp"),Path.Combine(directory,"ready"));
        while (!File.Exists(Path.Combine(directory,"pasted"))) await Task.Delay(20,stop);
    }
}
