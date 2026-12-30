using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Only the file picker is replaced. All capture, menu and recorder operations
// come from the normal Windows entry point and the private VM's mouse/keyboard.
public partial class SaveWindow
{
    static SaveWindow()
    {
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsWindows() || Env("FLYPIN_RECORD_WIN") is not ("move" or "closed" or "covered" or "fresh") ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_OS")!="Windows" || !long.TryParse(Env("GITHUB_RUN_ID"),out _) ||
            !nint.TryParse(Env("FLYPIN_DOCUMENT"),out var original) || original==0 ||
            !uint.TryParse(Env("FLYPIN_CLIENT"),out var client) || client==0) return;
        string run=Path.Combine(Env("RUNNER_TEMP")!,"flypin-origin-"+Env("FLYPIN_RECORD_WIN"));
        if (Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(run,"app")) return;
        string output=Path.Combine(run,"output"),movie=Path.Combine(output,"录制 样图.mp4");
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
            var center=c.PointToScreen(new Point(c.Bounds.Width/2,c.Bounds.Height/2));
            return $"{center.X},{center.Y}";
        }
        MenuItem? command=null;
        Control.LoadedEvent.AddClassHandler<MenuItem>((item,_)=>{
            if (item.Header is "录制 MP4 / GIF / WebP") command=item;
        },RoutingStrategies.Direct | RoutingStrategies.Bubble);
        int sessions=0;
        var observer=new FileSystemWatcher(output,".FlyPin-*") { NotifyFilter=NotifyFilters.DirectoryName };
        observer.Created+=(_,_)=>Interlocked.Increment(ref sessions);
        observer.EnableRaisingEvents=true;
        Window.WindowOpenedEvent.AddClassHandler<RecordingOptions>((options,_)=>{
            options.ChooseQuickPath=()=>{
                if (!options.IsVisible || options.Source!=0 || options.Camera!=null || options.Clicks ||
                    Directory.EnumerateFileSystemEntries(output).Any())
                    throw new IOException("Expected silent isolated quick capture");
                Emit("destination","isolated");
                return Task.FromResult<string?>(movie);
            };
            options.Closed+=(_,_)=>Emit("confirmed",(options.FastPath==movie).ToString());
        },RoutingStrategies.Direct | RoutingStrategies.Bubble);
        DispatcherTimer.Run(()=>{
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow board) return true;
            try
            {
                if (board.tray is { IsVisible:true } && board.shortcut!=null) Emit("resident","ready");
                if (command?.IsAttachedToVisualTree()==true) Emit("menu",PointOf(command));
                if (!board.capturing && board.source is { } image)
                {
                    var anchor=board.CurrentReviewAnchor();
                    bool same=anchor?.ActiveWindow is { } bound && bound.Window.Handle==original && bound.Window.Process==client;
                    var rect=anchor?.Selection;
                    var color=image.GetPixel(25,25);
                    var at=board.IsVisible ? PointOf(board.workbenchCommands["长截图 / 录屏…"]) : "-";
                    Emit("board",$"{at} bound={same} "+
                        $"box={rect?.X},{rect?.Y},{rect?.Width},{rect?.Height} color={color.Red},{color.Green},{color.Blue}");
                    bool blocked=board.Message.Text?.Contains("遮挡")==true && board.Message.Text.Contains("重新框选");
                    Emit("return",$"blocked={blocked} saved={board.lastRecording==movie} sessions={Volatile.Read(ref sessions)}");
                }
                foreach (var view in app.Windows.Where(w=>w.IsVisible))
                {
                    if (view.Title=="选择截图区域")
                    {
                        var picker=view.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
                        if (picker!=null) Emit("picker",picker.WinOriginStatus(PointOf));
                    }
                    else if (view is RecordingOptions options)
                    {
                        var quick=options.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(c=>c.Name=="quick");
                        var begin=options.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.Name=="start");
                        Emit("options",$"{PointOf(quick)} {PointOf(begin)} quick={quick?.IsChecked} "+
                            $"silent={options.Source==0 && options.Camera==null && !options.Clicks}");
                    }
                    else if (view.Title is "FlyPin · 快速 MP4" or "FlyPin · 录屏")
                    {
                        var label=view.GetVisualDescendants().OfType<TextBlock>()
                            .FirstOrDefault(t=>t.Name=="recordingStatus")?.Text;
                        var stop=view.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.Name=="save");
                        Emit("bar",$"{PointOf(stop)} active={label?.StartsWith("录制中")==true} "+
                            $"at={view.Position.X},{view.Position.Y}");
                    }
                }
                if (!board.capturing && board.Message.Text is { Length:>0 } message)
                    Emit("status",message.ReplaceLineEndings(" ").Replace(run,"<test>"));
                GC.KeepAlive(observer);
                return true;
            }
            catch (Exception e)
            {
                Emit("failure",e.GetType().Name+" "+e.Message.ReplaceLineEndings(" "));
                return false;
            }
        },TimeSpan.FromMilliseconds(65));
    }
}

internal sealed partial class RegionPicker
{
    internal string WinOriginStatus(Func<Control?,string> point)
    {
        var edit=this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>b.Tag is RegionAction.Edit);
        return $"{point(edit)} snapped={snapHit!=null} hover={hover?.X},{hover?.Y},{hover?.Width},{hover?.Height}";
    }
}
