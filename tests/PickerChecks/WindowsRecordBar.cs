using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Observe the production controller and export through the real editor.
// Never show or hide the bar or set its native display affinity here.
public partial class SaveWindow
{
    static SaveWindow()
    {
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        string? mode=Env("FLYPIN_RECORD_BAR");
        if (!OperatingSystem.IsWindows() || mode is not ("ink" or "standard" or "confirm" or "confirm-full" or "full" or "narrow" or
            "private-full" or "fallback-full" or "fallback-narrow" or
            "layout-modal" or "layout-stop" or "layout-resume" or "layout-both-stop" or "layout-both-resume" or "encoder-stop" or "encoder-resume" or "quick-encoder" or "quick-layout" or "quick-combined") ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_OS")!="Windows" || !long.TryParse(Env("GITHUB_RUN_ID"),out _)) return;
        string run=Path.Combine(Env("RUNNER_TEMP")!,"flypin-bar-"+Env("FLYPIN_RECORD_BAR"));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),Path.Combine(run,"app"),
                           StringComparison.OrdinalIgnoreCase)) return;
        string movie=Path.Combine(run,"output","控制条 实录.mp4");
        bool quick=mode.StartsWith("quick-");
        int notices=0;
        string? sealedName=null;
        FileSystemWatcher? quickWatcher=null;
        if (quick)
        {
            quickWatcher=new FileSystemWatcher(Path.GetDirectoryName(movie)!,"clip-*.mkv")
                { IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName };
            quickWatcher.Created+=(_,e)=>Volatile.Write(ref sealedName,Path.GetFileName(e.Name));
            quickWatcher.Renamed+=(_,e)=>Volatile.Write(ref sealedName,Path.GetFileName(e.Name));
            quickWatcher.EnableRaisingEvents=true;
        }
        bool compact=mode.EndsWith("full") || mode.EndsWith("narrow");
        bool fallback=mode.StartsWith("fallback-");
        // Reproduce the actual hook left installed after a user switched
        // privacy on, then off. The saved preference stays at its default.
        if (fallback) CapturePrivacy.InstallForCurrentThread();
        bool trayRequested=false;
        FileSystemWatcher? boundary=null,limits=null;
        int trims=0,tagged=0,limit=0;
        if (mode is "layout-modal" or "layout-stop" or "layout-resume" or "layout-both-stop" or "layout-both-resume" or "quick-combined")
        {
            boundary=new FileSystemWatcher(Path.Combine(run,"app","env"),"*.layout.mkv")
                { IncludeSubdirectories=true, NotifyFilter=NotifyFilters.FileName };
            boundary.Created+=(_,_)=>Interlocked.Increment(ref trims);
            boundary.EnableRaisingEvents=true;
            limits=new FileSystemWatcher(quick ? Path.GetDirectoryName(movie)! : Path.Combine(run,"app","env"),"*.part.mkv")
                { IncludeSubdirectories=true, NotifyFilter=NotifyFilters.FileName };
            limits.Renamed+=(_,entry)=>{
                string old=Path.GetFileName(entry.OldName)??"";
                string name=Path.GetFileName(entry.Name)??"";
                if (!name.Contains("-limit",StringComparison.Ordinal)) return;
                var match=System.Text.RegularExpressions.Regex.Match(name,
                    @"^(pending-000000-[0-9a-f]{32})-limit([0-9]{10})\.part\.mkv\z");
                int count=match.Success && old==match.Groups[1].Value+".part.mkv" &&
                    int.TryParse(match.Groups[2].Value,out int n) ? n : -1;
                Interlocked.Exchange(ref limit,count);
                Interlocked.Increment(ref tagged);
            };
            limits.EnableRaisingEvents=true;
        }
        var seen=new Dictionary<string,string>();
        void Emit(string name,string value)
        {
            if (seen.TryGetValue(name,out var last) && last==value) return;
            RegionPicker.InputLog($"real {name} {value}");
            seen[name]=value;
        }
        static string PointOf(Control? c)
        {
            if (c is not { IsEffectivelyVisible:true, IsEffectivelyEnabled:true, Bounds.Width:>0, Bounds.Height:>0 })
                return "-";
            var p=c.PointToScreen(new Point(c.Bounds.Width/2,c.Bounds.Height/2));
            return $"{p.X},{p.Y}";
        }
        static T? Element<T>(Window w,string name) where T:Control =>
            w.GetVisualDescendants().OfType<T>().SingleOrDefault(b=>b.Name==name);
        bool exporting=false;
        async Task Export(VideoExportDialog editor)
        {
            try
            {
                await Task.Delay(360);
                if (!editor.IsVisible || !Directory.Exists(Path.GetDirectoryName(movie)) || File.Exists(movie))
                    throw new IOException("Expected isolated video editor");
                Emit("editing","opened");
                await editor.Export(movie);
                Emit("export",(editor.LastExport==movie).ToString());
            }
            catch (Exception ex) { Emit("failure",ex.Message); }
        }
        Window? bar=null;
        TextBlock? clock=null;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
            if (quick && w.Title=="快速 MP4")
                Emit("notice",$"{++notices} published={File.Exists(movie)}");
            if (w.Title!=(quick ? "FlyPin · 快速 MP4" : "FlyPin · 录屏")) return;
            if (bar!=null && bar!=w) Emit("failure","controller replaced");
            bar=w;
        },RoutingStrategies.Direct | RoutingStrategies.Bubble);
        DispatcherTimer.Run(()=>{
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow board) return true;
            try
            {
                if (board.tray is { IsVisible:true } && board.shortcut!=null) Emit("resident","ready");
                if (boundary!=null) Emit("boundaries",Volatile.Read(ref trims).ToString());
                if (limits!=null) Emit("limits",$"{Volatile.Read(ref tagged)} {Volatile.Read(ref limit)}");
                if (compact || mode=="ink")
                {
                    var layer=app.Windows.OfType<RecordingInkBoard>().SingleOrDefault(w=>w.IsVisible);
                    Emit("overlay",layer==null ? "hidden" :
                        $"{layer.TryGetPlatformHandle()?.Handle} {layer.ObservedTool()} hit={layer.IsHitTestVisible} "+
                        $"active={layer.IsActive} marks={layer.HasMarks}");
                }
                foreach (var window in app.Windows.Where(w=>w.IsVisible))
                {
                    if (window.Title=="选择截图区域")
                    {
                        var picker=window.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
                        if (picker!=null) Emit("picker",picker.BarSourceStatus());
                    }
                    else if (window is RecordingOptions options)
                    {
                        if (mode.EndsWith("narrow") && options.Screens.Primary is { } monitor)
                        {
                            var area=monitor.WorkingArea;
                            Emit("work",$"{area.X},{area.Y},{area.Width},{area.Height}");
                        }
                        if (quick)
                        {
                            options.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
                            var check=Element<CheckBox>(options,"quick");
                            Emit("fast",$"{PointOf(check)} {check?.IsChecked}");
                        }
                        var hint=Element<TextBlock>(options,"deviceNotice");
                        Emit("options",$"{PointOf(Element<Button>(options,"start"))} "+
                            $"ready={options.Source==0 && options.Camera==null && !options.Clicks &&
                                Element<CheckBox>(options,"quick")?.IsChecked==false} "+
                            $"notice={hint?.Text?.Contains("按 F8 暂停并调出控制条")==true && PointOf(hint)!="-"}");
                        Emit("hint",hint?.Text?.ReplaceLineEndings(" ")??"-");
                    }
                    else if ((mode is "confirm" or "confirm-full" or "layout-modal") && window.Title is ("重新录制" or "退出录屏"))
                    {
                        var buttons=window.GetVisualDescendants().OfType<Button>().ToArray();
                        var no=buttons.SingleOrDefault(b=>b.Content as string=="否" && b.IsCancel);
                        var yes=buttons.SingleOrDefault(b=>b.Content as string=="是" && b.IsDefault);
                        string prompt=window.Title=="重新录制" ? "从头录制并放弃前面的片段？" : "放弃本次录制及所有片段？";
                        bool exact=window.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible && t.Text==prompt);
                        Emit("question",$"{window.Title} {window.TryGetPlatformHandle()?.Handle} {PointOf(no)} {PointOf(yes)} {exact} {window.ClientSize.Width}x{window.ClientSize.Height}");
                    }
                    else if (quick && window.Title=="快速 MP4")
                    {
                        string expected=mode is "quick-layout" or "quick-combined" ? "屏幕布局已变化。" : "录制设备或编码器中断。";
                        bool exact=window.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible &&
                            t.Text==expected+"已保存仍可读取的画面和声音。");
                        var ok=window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.Content as string=="确定");
                        Emit("confirm",$"{window.TryGetPlatformHandle()?.Handle} {PointOf(ok)} {exact} {Volatile.Read(ref sealedName)??"-"}");
                    }
                    else if (window is VideoExportDialog editor && !exporting)
                    {
                        exporting=true;
                        _=Export(editor);
                    }
                }
                if (bar!=null && bar.TryGetPlatformHandle() is { Handle:var hwnd } && hwnd!=0)
                {
                    // WindowOpened may fire before the banner body joins the visual tree.
                    if (clock == null && Element<TextBlock>(bar,"recordingStatus") is { } attached)
                    {
                        clock=attached;
                        if (mode is "confirm" or "confirm-full" or "layout-modal")
                            attached.PropertyChanged+=(_,change)=>{
                                if (change.Property==TextBlock.TextProperty)
                                    Emit("caption",attached.Text?.Replace(" ","")??"-");
                            };
                    }
                    string state=clock?.Text?.Replace(" ","")??"-";
                    if (compact)
                    {
                        Emit("protection",$"{hwnd} affinity={RecordingBarObservation.Affinity(hwnd)} "+
                            $"global={DesktopWindowPrivacy.State().Enabled} hook={fallback}");
                        if (!trayRequested && mode=="fallback-narrow" && !bar.IsVisible &&
                            state.StartsWith("录制中",StringComparison.Ordinal) && board.recordingPause!=null &&
                            File.Exists(Path.Combine(run,"request-tray-pause")))
                        {
                            trayRequested=true;
                            Emit("tray","primary-callback");
                            board.PrimaryTrayClick();
                        }
                    }
                    Emit("state",$"{hwnd} {state} shown={bar.IsVisible} f8={board.recordingPause!=null}");
                    if (bar.IsVisible)
                    {
                        if (compact || mode=="ink")
                        {
                            var panel=Element<Canvas>(bar,"recordingInkTools");
                            Button? Tool(string caption)=>panel?.Children.OfType<Button>()
                                .SingleOrDefault(b=>Equals(b.Content,caption));
                            var active=panel?.Children.OfType<Button>().Where(b=>b.Classes.Contains("accent"))
                                .Select(b=>b.Content?.ToString()).ToArray();
                            Emit("tools",$"{PointOf(Tool("操作桌面"))} {PointOf(Tool("画笔"))} {PointOf(Tool("箭头"))} "+
                                (active?.Length==1 ? active[0] : "-"));
                            var hints=bar.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>Equals(b.Content,"提示…"));
                            if (hints!=null)
                                Emit("tip",$"{PointOf(hints)} local={ToolTip.GetShouldUseOverlayLayer(hints)} open={ToolTip.GetIsOpen(hints)}");
                        }
                        if (Env("FLYPIN_RECORD_BAR") is "layout-modal" or "layout-stop" or "layout-resume" or "layout-both-stop" or "layout-both-resume")
                        {
                            string Available(string id)=>Element<Button>(bar,id) is { IsEffectivelyVisible:true } b
                                ? $"{b.Content}={b.IsEffectivelyEnabled}" : "-";
                            var screen=bar.Screens.Primary?.Bounds;
                            Emit("layout",$"{screen?.Width}x{screen?.Height} {Available("pause")} {Available("restart")} {Available("stop")}");
                        }
                        var buttons=bar.GetVisualDescendants().OfType<Button>()
                            .Where(b=>b.Content is string && PointOf(b)!="-").ToArray();
                        string Action(string id)=>PointOf(buttons.SingleOrDefault(b=>b.Name==id));
                        if ((mode is "confirm" or "confirm-full" or "layout-modal"))
                            Emit("change",$"{Action("restart")} {PointOf(buttons.SingleOrDefault(b=>Equals(b.Content,"×")))}");
                        Emit("buttons",$"{Action("pause")} {Action("stop")} "+
                            string.Join(",",buttons.Select(b=>(string)b.Content!)));
                    }
                }
                if (!board.capturing && board.lastRecording==movie)
                    Emit("complete",$"saved f8={board.recordingPause!=null}");
                if (!board.capturing && board.Message.Text is { Length:>0 } status)
                    Emit("status",status.ReplaceLineEndings(" ").Replace(run,"<test>"));
                GC.KeepAlive(quickWatcher);
                GC.KeepAlive(boundary);
                GC.KeepAlive(limits);
                return true;
            }
            catch (Exception e)
            {
                Emit("failure",e.GetType().Name+" "+e.Message.ReplaceLineEndings(" "));
                return false;
            }
        },TimeSpan.FromMilliseconds(40));
    }
}

internal static class RecordingBarObservation
{
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint window,out uint affinity);
    internal static string Affinity(nint handle) =>
        GetWindowDisplayAffinity(handle,out uint value) ? $"0x{value:x}" : "unavailable";
}

internal sealed partial class RegionPicker
{
    internal string BarSourceStatus()=>$"snapped={snapHit!=null} hover={hover?.X},{hover?.Y},{hover?.Width},{hover?.Height}";
}

internal sealed partial class RecordingInkBoard
{
    internal string ObservedTool()=>drawing ? tool.ToString() : "-";
}
