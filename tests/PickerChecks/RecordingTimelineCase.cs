#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard
{
    internal void PlacePendingRing(int x,int y)
    {
        if (!InsertingCue) throw new IOException("Pending click lost");
        using var mouse=new ShapePointer(board,p=>new Point(p.X,p.Y));
        mouse.Start(x,y,x,y);
        mouse.End(x,y);
        if (InsertingCue) throw new IOException("Click not consumed");
    }
}

public partial class SaveWindow
{
    // F09-11 & F09-17: let the production worker seal and encode the movie.
    // Each vertical stripe is one bit of a frame ID, independent of the clip clock.
    internal async Task CheckRecordingTimeline(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        string operation=Env("FLYPIN_CHECK_INCREMENT")!;
        bool encoder=operation is "capture-x11-encoder" or "capture-x11-encoder-quick";
        bool layout=operation is "capture-x11-layout" or "capture-x11-layout-quick";
        bool interrupt=encoder || layout;
        bool quick=operation is "capture-quick" or "capture-quick-output" or "capture-x11-layout-quick" or "capture-x11-encoder-quick";
        bool mac=OperatingSystem.IsMacOS(), portal=DesktopCapture.UsesPortal;
        bool pauses=operation is "capture-pauses" or "capture-pauses-mic" or "capture-pauses-both" or "capture-pauses-silent" or "capture-pauses-switch" or "capture-pauses-monitor";
        int audioMode=operation switch { "capture-pauses" or "capture-pauses-monitor"=>1, "capture-pauses-mic"=>2, "capture-pauses-both" or "capture-pauses-switch"=>3, _=>0 };
        string suffix=operation switch { "capture-pauses-switch"=>"-switch","capture-pauses-monitor"=>"-monitor",_=>"" };
        string? rid=Env("RID");
        string target=mac?rid!:portal?"wayland":"x11";
        string workspace=Env("GITHUB_WORKSPACE") ?? "";
        if (Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            (interrupt ? mac || portal : operation is not ("capture-retake" or "capture-quick" or "capture-quick-output" or "capture-pauses" or "capture-pauses-mic" or "capture-pauses-both" or "capture-pauses-silent" or "capture-pauses-switch" or "capture-pauses-monitor")) || !Path.IsPathFullyQualified(workspace) ||
            (mac ? rid is not ("osx-x64" or "osx-arm64") :
                !OperatingSystem.IsLinux() || rid!="linux-x64" ||
                portal && (Env("WAYLAND_DISPLAY")!="flypin-check" || Env("DISPLAY")!=null)) ||
            Root!=Path.Combine(workspace,"artifacts","parity",target,operation) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || TestRecordDialog || !RecordingToolbar.Available ||
            RecordingHost.Fixture || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Isolated native recording session required");
        if (pauses && !mac && (Env("PULSE_SERVER")!="unix:"+Path.Combine(Path.GetDirectoryName(Root)!,"pa"+audioMode+suffix,"native") ||
            !(portal?RecordingHost.PortalAudio:RecordingHost.LocalAudio))) throw new IOException("Private Pulse source required");
        bool x11=!mac && !portal;
        using var screen=mac && pauses ? new MacPauseScreen(this) : null;
        var area=screen?.Display ?? (x11 ? new PixelRect(0,0,1600,1000) : new PixelRect(0,0,960,540));
        if (x11)
        {
            RequirePinXvfb();
            if (DesktopCapture.Displays(Screens,false).Areas.Single()!=area) throw new IOException("Unexpected X11 desktop");
        }
        string helper=Path.Combine(AppContext.BaseDirectory,"env","recorder","FlyPin.Capture");
        bool boardMic=portal && operation=="capture-pauses-mic" && Env("FLYPIN_BOARD_MIC")=="1";
        bool closeOnly=boardMic || operation=="capture-retake" && Env("FLYPIN_CHECK_CLOSE")=="1";
        bool cameraAuth=Env("FLYPIN_MAC_CAMERA_AUTH")=="1";
        bool cameraWaitPause=Env("FLYPIN_CAMERA_WAIT_PAUSE")=="1";
        if (cameraWaitPause && !cameraAuth) throw new IOException("Camera pause requires the isolated Mac fixture");
        bool macPrompt=Env("FLYPIN_MAC_PROMPT_INTERRUPT")=="1";
        if (macPrompt && (!mac || operation!="capture-retake" || cameraAuth ||
            Env("FLYPIN_MAC_MULTI_ROUTE")!="encoderchange" || Env("FLYPIN_MAC_QUICK_LOSS")=="1"))
            throw new IOException("Expected private Mac encoder timer for the live prompt");
        if (cameraAuth)
        {
            string cameraPath=Path.Combine(AppContext.BaseDirectory,"env","recorder","FlyPin.Camera");
            if (!mac || operation!="capture-retake" || new FileInfo(cameraPath).LinkTarget!=null ||
                File.ReadAllBytes(cameraPath).AsSpan().IndexOf("FLYPIN_TEST_CAMERA_OPEN"u8)<0 ||
                Env("FLYPIN_TEST_CAMERA_LIST")!=null || Env("FLYPIN_TEST_DROP")!=null)
                throw new IOException("Isolated Mac camera fixture required");
        }
        if (mac && !pauses && (new FileInfo(helper).LinkTarget!=null || !File.ReadAllBytes(helper).SequenceEqual(
            File.ReadAllBytes(Path.Combine(workspace,"tests","PickerChecks","record_stop_frames.py")))))
            throw new IOException("Missing synthetic input");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var token=timeout.Token;
        string output=Directory.CreateDirectory(Path.Combine(Root,"录屏 输出")).FullName;
        string movie=Path.Combine(output,"新 时间线.mp4"), scratch=Portable.Workspace("temp");
        bool unconfirmed=x11 && Env("FLYPIN_UNCONFIRMED")=="1";
        string[] Sessions()=>Directory.GetDirectories(quick?output:scratch,".FlyPin-*");
        string ffmpeg=Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg");
        int pick=0;
        string? codec=null;
        static void Press(Button b)
        {
            if (!b.IsEffectivelyEnabled || !b.IsEffectivelyVisible) throw new IOException("Hidden button: "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        using var peer=x11?Process.Start(new ProcessStartInfo("/usr/bin/python3"){
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
            ArgumentList={"-I","-u","-c",TimelineScreen}}):null;
        await using var cast=portal?new StopCast():null;
        async Task Source(int marker)
        {
            if (cast!=null) cast.Marker=marker;
            if (screen!=null) await screen.Paint(marker,token);
            else if (mac) File.WriteAllText(Path.Combine(Root,"frame-id"),marker.ToString());
            if (peer!=null)
            {
                await peer.StandardInput.WriteLineAsync(marker.ToString());
                if (await peer.StandardOutput.ReadLineAsync(token)!=marker.ToString()) throw new IOException("X11 source did not repaint");
            }
        }
        using var first=screen?.Preview ?? (x11 ? new SKBitmap(area.Width,area.Height) : StopCast.Frame(0,quick?37:42));
        if (x11)
        {
            first.Erase(SKColors.Black);
            if (RecordingToolbar.Layout(area,area.Size,new(40,40,320,180),1).Placement==null)
                throw new IOException("The 1600x1000 X11 source must allow a visible toolbar");
        }
        async Task<string?> Run(bool cancel)
        {
            var running=RecordingToolbar.Run(this,area,screen?.Crop ?? new(40,40,320,180),1,output,cast,first,false,v=>codec=v);
            var options=await ChooseRecordingFixture(app,running,audioMode,cameraAuth ? 1 : 0,0,token);
            options.ChooseQuickPath=()=>{
                if (!options.IsVisible || Sessions().Length!=0 || File.Exists(movie))
                    throw new IOException("Output path requested after the worker started");
                pick++;
                return Task.FromResult<string?>(cancel?null:movie);
            };
            T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            if (pauses)
                Check(options.Source==audioMode && Field<CheckBox>("systemAudio").IsChecked==((audioMode&1)!=0) &&
                    Field<CheckBox>("microphone").IsChecked==((audioMode&2)!=0) &&
                    (screen!=null ? screen.SystemRoute(Field<ComboBox>("systemAudioDevice")) :
                        Field<ComboBox>("systemAudioDevice").IsEnabled==((audioMode&1)!=0)) &&
                    Field<ComboBox>("microphoneDevice").IsEnabled==((audioMode&2)!=0),
                    "F09-06 toggles and devices match mode "+audioMode+(screen!=null ? ", system via screen sharing" : ""));
            Field<CheckBox>("quick").IsChecked=quick;
            if (cameraAuth)
            {
                // Pick fixture one (red/magenta) regardless of JSON dictionary order.
                if (options.Camera!="av:b25l") Field<ComboBox>("cameraDevice").SelectedIndex=2;
                Check(options.Camera=="av:b25l" && options.Source==0,"F09-08 simulated camera one, silent");
                Environment.SetEnvironmentVariable("FLYPIN_TEST_CAMERA_DELAY","1");
                Environment.SetEnvironmentVariable("FLYPIN_TEST_CAMERA_OPEN",cameraWaitPause ? null : "denied");
            }
            screen?.CheckSource();
            Press(Field<Button>("start"));
            if (cancel) return await running.WaitAsync(token);
            Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==(quick?"FlyPin · 快速 MP4":"FlyPin · 录屏"));
            Button? ButtonFor(string name)=>Bar()?.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b=>b.IsEffectivelyEnabled && b.IsEffectivelyVisible && b.Content as string==name);
            string stop=quick?"停止并保存":"停止并剪辑";
            async Task Wait(Func<bool> ready,string step)
            {
                File.AppendAllText(Path.Combine(Root,"steps.txt"),step+"\n");
                for (int attempt=0;!ready();attempt++)
                {
                    if (attempt==200)
                    {
                        string state=string.Join(" / ",app.Windows.Select(w=>w.Title+" visible="+w.IsVisible+" "+
                            string.Join(" ",w.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsVisible).Take(6).Select(t=>t.Text))));
                        throw new IOException($"{step} sessions={Sessions().Length}, {state}");
                    }
                    if (running.IsCompleted) throw new IOException(step+" closed with "+await running);
                    await Task.Delay(35,token);
                }
            }
            if (closeOnly)
            {
                await Wait(()=>ButtonFor("×")!=null && ButtonFor("暂停")!=null && ButtonFor(stop)!=null,"live close button");
                await Task.Delay(350,token);
                if (boardMic || Env("FLYPIN_BOARD_HINT")=="1")
                {
                    Check(portal && Bar()!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible &&
                        t.Text=="点“标注”打开实时标注画布"),"F09-09 window share names the live board");
                    await ClassicDesktopCheck.Snap(Bar()!,"board-hint");
                    Press(ButtonFor("标注")!);
                    RecordingInkBoard? Board()=>app.Windows.OfType<RecordingInkBoard>().SingleOrDefault(w=>w.IsVisible);
                    await Wait(()=>Board()?.ClientSize.Width>0,"open live board");
                    Check(ButtonFor("暂停")!=null,"F09-09 recording remains live with board open");
                    await ClassicDesktopCheck.Snap(Board()!,"live-board");
                    if (boardMic)
                    {
                        var original=Board()!;
                        var ring=original.GetVisualDescendants().OfType<Button>().Single(x=>x.Content as string=="右键提示");
                        Press(ring);
                        Check(original.InsertingCue && ring.Classes.Contains("accent"),"F09-14 right cue selected");
                        bool closing=false;
                        original.PropertyChanged+=(_,e)=>{ if (e.Property==Visual.IsVisibleProperty && !original.IsVisible) closing=true; };
                        foreach (bool mute in new[]{true,false})
                        {
                            Press(ButtonFor(mute?"关闭麦克风":"开启麦克风") ?? throw new IOException("mic action unavailable"));
                            await Wait(()=>ButtonFor(mute?"开启麦克风":"关闭麦克风")!=null,"microphone switched");
                            Check(!closing && Board()==original && original.InsertingCue &&
                                ring.Classes.Contains("accent") && ButtonFor("暂停")!=null,
                                "F09-09 same board remains visible, muted="+mute);
                            await ClassicDesktopCheck.Snap(Bar()!,mute?"muted":"unmuted");
                        }
                    }
                    if (boardMic)
                    {
                        await Task.Delay(600,token);
                        Board()!.PlacePendingRing(134,80);
                        await ClassicDesktopCheck.Snap(Board()!,"placed-ring");
                        await Task.Delay(1250,token);
                    }
                    Board()!.Close();
                    await Wait(()=>Board()==null && ButtonFor("×")!=null,"return to controller");
                }
                if (boardMic)
                {
                    Press(ButtonFor(stop)!);
                    await Wait(()=>app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),"edit ring recording");
                    var export=app.Windows.OfType<VideoExportDialog>().Single(w=>w.IsVisible);
                    await export.ClipReady(token);
                    await export.Export(movie).WaitAsync(token);
                    Check(export.LastExport==movie,"F09-14 pending ring exported");
                    return await running.WaitAsync(token);
                }
                var close=ButtonFor("×")!;
                await ClassicDesktopCheck.Snap(Bar()!,"recording-close");
                var glyph=close.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Text=="×");
                var mid=glyph.TranslatePoint(new Point(glyph.Bounds.Width/2,glyph.Bounds.Height/2),close);
                Check(mid.HasValue && Math.Abs(mid.Value.X-close.Bounds.Width/2)<=1 &&
                    Avalonia.Automation.AutomationProperties.GetName(close)=="放弃本次录制",
                    $"F09-09 close center {mid} in {close.Bounds.Size}, accessible name");
                Press(close);
                Window? Dialog()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="退出录屏");
                await Wait(()=>Dialog()?.ClientSize.Width>0,"close prompts before discard");
                Press(Dialog()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="是"));
                return await running.WaitAsync(token);
            }
            async Task Live(string stage,int repaired=0)
            {
                await Wait(()=>ButtonFor(stop)!=null && Sessions().Length==1 &&
                    Bar()!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="recordingStatus" &&
                        t.Text?.StartsWith("录制中")==true) && (!quick || ButtonFor("重录")==null),stage);
                await Task.Delay(1150,token);
                screen?.CheckSource();
                Check(!File.Exists(movie) && Directory.GetFiles(Sessions().Single(),"pending-*.part.mkv").Length==1+repaired,
                    stage+" pending segment, no output");
            }
            if (cameraAuth)
            {
                TextBlock? Notice()=>Bar()?.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingCamera");
                bool Active()=>ButtonFor("暂停")!=null && ButtonFor(stop)!=null &&
                    Bar()!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="recordingStatus" && t.Text?.StartsWith("录制中")==true);
                async Task Observe(string? message,string label)
                {
                    await Wait(()=>Active() && Notice() is { } t && (message==null ? !t.IsEffectivelyVisible :
                        t.IsEffectivelyVisible && t.Text==message && t.Bounds.Width>0 && t.Bounds.Height>0),label);
                    await ClassicDesktopCheck.Snap(Bar()!,label);
                    Check(Active(),"F09-08 "+label+" "+(message??"camera connected, warning hidden")+" pause and edit enabled");
                }
                async Task Replace(string? mode)
                {
                    Press(ButtonFor("暂停")!);
                    await Wait(()=>ButtonFor("继续")!=null && ButtonFor("重录")!=null,"camera pause");
                    var previous=Sessions().Single();
                    Press(ButtonFor("重录")!);
                    Window? Question()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                    await Wait(()=>Question()?.ClientSize.Width>0,"camera retake confirmation");
                    Environment.SetEnvironmentVariable("FLYPIN_TEST_CAMERA_OPEN",mode);
                    Press(Question()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="是" && b.IsDefault));
                    await Wait(()=>!Directory.Exists(previous) && Active(),"live replacement "+(mode??"restore"));
                }
                await Observe("正在连接摄像头","waiting");
                string? pausedClip=null;
                byte[]? pausedBytes=null;
                DateTime pausedTime=default;
                int pausedFrames=0;
                if (cameraWaitPause)
                {
                    // Keep both segment markers visible while the first camera open
                    // is still pending. Pause must cancel that open, not the take.
                    var controller=Bar();
                    await Task.Delay(500,token);
                    Check(Active() && Notice() is { IsEffectivelyVisible:true, Text:"正在连接摄像头" },
                        "F09-08 pause before camera first frame");
                    Press(ButtonFor("暂停")!);
                    await Wait(()=>ButtonFor("继续")!=null && ButtonFor(stop)!=null,"camera paused while waiting");
                    bool Paused()=>Bar()==controller && Notice() is { IsEffectivelyVisible:true, Text:"摄像头未连接" } t &&
                        ToolTip.GetTip(t) as string=="请检查摄像头权限和连接。点继续可重试原摄像头。";
                    Check(Paused(),"F09-08 stopped waiting, retry hint available");
                    await ClassicDesktopCheck.Snap(controller!,"camera-paused");
                    var folder=Sessions().Single();
                    pausedClip=Directory.GetFiles(folder,"clip-*.mkv").Single();
                    pausedBytes=File.ReadAllBytes(pausedClip);
                    pausedTime=File.GetLastWriteTimeUtc(pausedClip);
                    pausedFrames=await Decode(pausedClip,42);
                    await Source(37);
                    await Task.Delay(1200,token);
                    Check(Paused() && !Directory.EnumerateFiles(folder,"*.part.mkv").Any(),
                        "F09-08 no late camera transition or automatic restart");
                    Press(ButtonFor("继续")!);
                }
                else
                {
                    await Observe("摄像头未授权","denied");
                    await Replace("restricted");
                    await Observe("摄像头受限","restricted");
                    await Source(37);
                    await Replace(null);
                }
                await Observe("正在连接摄像头","reconnecting");
                await Observe(null,"connected");
                await Task.Delay(1150,token);
                Press(ButtonFor(stop)!);
                await Wait(()=>app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),"camera editor");
                var editor=app.Windows.OfType<VideoExportDialog>().Single(w=>w.IsVisible);
                await editor.ClipReady(token);
                int[]? cameraIds=null;
                if (cameraWaitPause)
                {
                    var clips=Directory.GetFiles(Sessions().Single(),"clip-*.mkv").Order().ToArray();
                    Check(clips.Length==2 && clips[0]==pausedClip && File.GetLastWriteTimeUtc(clips[0])==pausedTime &&
                        File.ReadAllBytes(clips[0]).SequenceEqual(pausedBytes!),"F09-08 same session and unchanged first clip");
                    int resumed=await Decode(clips[1],37);
                    cameraIds=[..Enumerable.Repeat(42,pausedFrames),..Enumerable.Repeat(37,resumed)];
                }
                await editor.Export(movie).WaitAsync(token);
                await Decode(movie,37,cameraIds);
                return await running.WaitAsync(token);
            }
            await Live("start");
            if (!mac && Env("FLYPIN_EMPTY_RESUME")=="1")
            {
                if (operation!="capture-retake") throw new IOException("Expected isolated empty-resume route");
                string folder=Sessions().Single();
                var originalBar=Bar();
                string[] Sealed()=>Directory.GetFiles(folder,"clip-*.mkv").Order().ToArray();
                string State()=>Bar()?.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(t=>t.Name=="recordingStatus")?.Text ?? "";
                Press(ButtonFor("暂停")!);
                await Wait(()=>State().StartsWith("已暂停") && ButtonFor("继续")!=null,"seal original");
                string original=Sealed().Single();
                var bytes=File.ReadAllBytes(original);
                var stamp=File.GetLastWriteTimeUtc(original);
                int count=await Decode(original,42);
                await Source(unconfirmed ? 37 : 0);
                await Task.Delay(300,token);
                Press(ButtonFor("继续")!);
                await Wait(()=>State().StartsWith("续录未开始") && (ButtonFor("继续")!=null)!=unconfirmed &&
                    ButtonFor(stop)!=null,"keep controls after empty resume");
                await Task.Delay(450,token);
                string fault=File.ReadAllText(Path.Combine(Root,"empty-resume.txt"));
                string[] pending=Directory.GetFiles(folder,"pending-*.part.mkv");
                byte[]? saved=unconfirmed ? File.ReadAllBytes(pending.Single()) : null;
                if (unconfirmed)
                    Check(await Decode(pending.Single(),37)==8 && ButtonFor("重录")==null,
                        "F09-15 unacknowledged complete frames stay recoverable, no slot reuse");
                Check(fault==(unconfirmed?"pending":x11?"zero":"eof") && State().StartsWith("续录未开始") && Bar()==originalBar &&
                    Sessions().Single()==folder && Sealed().Single()==original && !File.Exists(movie) &&
                    pending.Length==(unconfirmed?1:0),
                    $"F09-15 {target} {fault} retained the paused controller and sealed take, no automatic retry");
                await ClassicDesktopCheck.Snap(originalBar!,"empty-resume");
                if (x11 && !unconfirmed)
                {
                    await Source(37);
                    Press(ButtonFor("继续")!);
                    await Live("manual retry after frame=0");
                }
                Press(ButtonFor(stop)!);
                VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>Editor()!=null,"edit after empty resume");
                var editor=Editor()!;
                await editor.ClipReady(token);
                Check(Sealed().Length==(x11 && !unconfirmed?2:1) && stamp==File.GetLastWriteTimeUtc(original) &&
                    File.ReadAllBytes(original).SequenceEqual(bytes),"F09-15 original bytes and mtime intact");
                int resumed=x11 && !unconfirmed ? await Decode(Sealed()[1],37) : 0;
                await editor.Export(movie).WaitAsync(token);
                if (unconfirmed)
                    Check(File.ReadAllBytes(pending.Single()).SequenceEqual(saved!) &&
                        File.ReadAllBytes(original).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(original)==stamp,
                        "F09-15 both original and unacknowledged take intact after export");
                int[] ids=[..Enumerable.Repeat(42,count),..Enumerable.Repeat(37,resumed)];
                Check(editor.LastExport==movie && await Decode(movie,-1,ids)==ids.Length,
                    $"F09-15 {target} {fault} export IDs 42/37 {count}+{resumed}, no failed take pixels");
                return await running.WaitAsync(token);
            }
            if (interrupt || macPrompt)
            {
                var session=Sessions().Single();
                string[] Clips()=>Directory.GetFiles(session,"clip-*.mkv").Order().ToArray();
                string[] Originals()=>Directory.GetFiles(session,"pending-*.part.mkv").Order().ToArray();
                string Status()=>Bar()?.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(t=>t.Name=="recordingStatus")?.Text ?? "";
                async Task RandR(bool split)
                {
                    RequirePinXvfb();
                    async Task Command(params string[] args)
                    {
                        var info=new ProcessStartInfo("/usr/bin/xrandr") { UseShellExecute=false };
                        foreach (string arg in args) info.ArgumentList.Add(arg);
                        using var cmd=Process.Start(info) ?? throw new IOException("No xrandr");
                        await cmd.WaitForExitAsync(token);
                        if (cmd.ExitCode!=0) throw new IOException("RandR "+string.Join(" ",args));
                    }
                    if (split)
                    {
                        await Command("--setmonitor","left","800/212x1000/265+0+0","screen");
                        await Command("--setmonitor","right","800/212x1000/265+800+0","none");
                    }
                    else
                    {
                        await Command("--delmonitor","right");
                        await Command("--delmonitor","left");
                    }
                    var native=DesktopCapture.Displays(Screens,false).Areas;
                    PixelRect[] expected=split ? [new(0,0,800,1000),new(800,0,800,1000)] : [area];
                    Check(native.SequenceEqual(expected),"F09-15 RandR "+string.Join(" / ",native.Select(r=>r.ToString()))+
                        " framework="+string.Join(" / ",Screens.All.Select(r=>r.Bounds.ToString())));
                }
                if (quick)
                {
                    if (layout) await RandR(true);
                    else if (!File.Exists(Path.Combine(output,"armed-"+Path.GetFileName(Originals().Single()))))
                        throw new IOException("Expected private X11 encoder timer");
                    Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
                    await Wait(()=>Notice()!=null,"interrupted quick MP4 automatic save");
                    var notice=Notice()!;
                    string message=layout ? "屏幕布局已变化。已保存仍可读取的画面和声音。" :
                        "录制设备或编码器中断。已保存仍可读取的画面和声音。";
                    Check(notice.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==message) &&
                        app.Windows.OfType<VideoExportDialog>().All(w=>!w.IsVisible) && File.Exists(movie) &&
                        Sessions().Length==0,"F09-15 quick MP4 published before notice: "+message);
                    var bytes=File.ReadAllBytes(movie);
                    var stamp=File.GetLastWriteTimeUtc(movie);
                    Press(notice.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"确定")));
                    var result=await running.WaitAsync(token);
                    Check(Notice()==null && bytes.SequenceEqual(File.ReadAllBytes(movie)) &&
                        File.GetLastWriteTimeUtc(movie)==stamp,"F09-15 no second write after confirmation");
                    return result;
                }
                if (macPrompt)
                {
                    // The staged FFmpeg child arms its own one-shot timer before
                    // exec. Never enumerate or signal the host's processes.
                    var active=Originals().Single();
                    var armed=Path.Combine(Root,"armed-"+Path.GetFileName(active));
                    Check(File.Exists(armed) && Clips().Length==0,"F09-15 live encoder armed on the initial take");
                    var originalBar=Bar();
                    Press(ButtonFor("重录")!);
                    Window? Prompt()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                    await Wait(()=>Prompt()?.ClientSize.Width>0,"live retake question");
                    Check(Prompt()!.Owner==originalBar && Status().StartsWith("录制中") &&
                        Originals().Single()==active && Clips().Length==0 &&
                        Prompt()!.GetVisualDescendants().OfType<Button>().Any(b=>b.IsDefault && Equals(b.Content,"是")),
                        "F09-15 unanswered live prompt before encoder exit");
                    await Wait(()=>Prompt()==null && ButtonFor("继续")!=null && ButtonFor(stop)!=null &&
                        Status()=="编码器中断 · 重连后点继续，也可停止并剪辑","automatic prompt cancellation and repair");
                    var repaired=Clips().Single();
                    Check(Bar()==originalBar && Sessions().Single()==session && Originals().Single()==active &&
                        new FileInfo(active).Length>0 && !File.Exists(movie) &&
                        Directory.GetFiles(Root,"armed-*.part.mkv").Single()==armed,
                        "F09-11 old take automatically retained, no replacement encoder");
                    int frames=await Decode(repaired,42);
                    Check(frames>=6 && frames==int.Parse(Path.GetFileNameWithoutExtension(repaired).Split('-')[2]),
                        "F09-15 recovered frames "+frames);
                    var retained=Originals().Concat(Clips()).Select(p=>(p,time:File.GetLastWriteTimeUtc(p),
                        data:File.ReadAllBytes(p))).ToArray();
                    Press(ButtonFor(stop)!);
                    await Wait(()=>app.Windows.OfType<VideoExportDialog>().Any(w=>w.IsVisible),"edit retained original");
                    var editor=app.Windows.OfType<VideoExportDialog>().Single(w=>w.IsVisible);
                    await editor.ClipReady(token);
                    Check(retained.All(v=>File.GetLastWriteTimeUtc(v.p)==v.time &&
                        File.ReadAllBytes(v.p).SequenceEqual(v.data)),"F09-15 pending and recovered MKV unchanged at edit");
                    await editor.Export(movie).WaitAsync(token);
                    Check(editor.LastExport==movie && await Decode(movie,42)==frames,
                        "F09-15 all retained frames exported after prompt interruption");
                    return await running.WaitAsync(token);
                }
                async Task<int> Interrupted(int index,int id)
                {
                    if (layout) await RandR(true);
                    string expected=layout ? "屏幕布局已变化 · 恢复原布局后可继续，也可停止并剪辑" :
                        "编码器中断 · 重连后点继续，也可停止并剪辑";
                    await Wait(()=>Status()==expected && ButtonFor(stop)!=null,"automatic pause "+index);
                    if ((ButtonFor("继续")!=null)!=encoder || layout && ButtonFor("重录")!=null ||
                        Clips().Length!=index || Originals().Length!=(encoder?index:0) || File.Exists(movie))
                        throw new IOException("Unexpected controls/session after "+expected);
                    if (encoder && Originals().Any(p=>new FileInfo(p).Length==0 ||
                        !File.Exists(Path.Combine(scratch,"armed-"+Path.GetFileName(p)))))
                        throw new IOException("Unverified private FFmpeg exit");
                    var clip=Clips().Last();
                    int n=await Decode(clip,id);
                    Check(n==int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]),
                        $"F09-15 {expected} clip={index} frames={n}");
                    return n;
                }
                int a=await Interrupted(1,42);
                var saved=Clips().Concat(Originals()).Select(p=>(p,stamp:File.GetLastWriteTimeUtc(p),
                    data:File.ReadAllBytes(p))).ToArray();
                await Source(0);
                await Task.Delay(450,token);
                if (layout)
                {
                    await RandR(false);
                    await Wait(()=>Status().StartsWith("屏幕布局已恢复") && ButtonFor("继续")!=null,"restore");
                }
                await Source(37);
                await Task.Delay(300,token);
                Check(ButtonFor("继续")!=null && Clips().Length==1 && Originals().Length==(encoder?1:0),
                    "F09-15 waits for manual resume");
                Press(ButtonFor("继续")!);
                await Live("resume",encoder?1:0);
                int b=await Interrupted(2,37);
                Check(saved.All(v=>File.GetLastWriteTimeUtc(v.p)==v.stamp && File.ReadAllBytes(v.p).SequenceEqual(v.data)),
                    "F09-15 first MKV bytes and mtime intact");
                Press(ButtonFor(stop)!);
                VideoExportDialog? Cut()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>Cut()!=null,"edit interrupted segments");
                var cut=Cut()!;
                await cut.ClipReady(token);
                await cut.Export(movie).WaitAsync(token);
                int[] expected=[..Enumerable.Repeat(42,a),..Enumerable.Repeat(37,b)];
                Check(cut.LastExport==movie && await Decode(movie,-1,expected)==a+b,
                    $"F09-15 export 42/37 IDs {a}+{b}, no paused frames");
                return await running.WaitAsync(token);
            }
            if (pauses)
            {
                var counts=new List<int>();
                int[] markers=[42,37,18];
                for (int i=0;i<2;i++)
                {
                    Press(ButtonFor("暂停") ?? throw new IOException("Missing pause"));
                    await Wait(()=>ButtonFor("继续")!=null &&
                        Bar()!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.StartsWith("已暂停")==true),
                        "pause "+i);
                    string[] clips=Directory.GetFiles(Sessions().Single(),"clip-*.mkv").Order().ToArray();
                    if (clips.Length!=i+1) throw new IOException("Pause did not seal a single new segment");
                    counts.Add(await Decode(clips[i],markers[i]));
                    if (operation=="capture-pauses-switch")
                    {
                        var disable=i==0;
                        Press(ButtonFor(disable?"关闭麦克风":"开启麦克风") ?? throw new IOException("Missing mic mute"));
                        await Wait(()=>ButtonFor(disable?"开启麦克风":"关闭麦克风")!=null &&
                            ButtonFor("继续")!=null,"switch microphone while paused");
                    }
                    await Source(0);
                    await Task.Delay(410,token);
                    await Source(markers[i+1]);
                    if (ButtonFor("继续")==null || Directory.GetFiles(Sessions().Single(),"pending-*.part.mkv").Length!=0)
                        throw new IOException("Capture active while paused");
                    screen?.CheckSource();
                    Press(ButtonFor("继续")!);
                    await Live("resume "+i);
                }
                Press(ButtonFor(stop)!);
                VideoExportDialog? Cut()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>Cut()!=null,"edit three segments");
                var cutter=Cut()!;
                await cutter.ClipReady(token);
                string[] all=Directory.GetFiles(Sessions().Single(),"clip-*.mkv").Order().ToArray();
                if (all.Length!=3) throw new IOException("Expected three segments");
                counts.Add(await Decode(all[2],markers[2]));
                if (mac && (operation=="capture-pauses-switch" ||
                    operation=="capture-pauses-mic" && Env("FLYPIN_MIC_STEREO_TEST")=="1"))
                    foreach (string file in all) File.Copy(file,Path.Combine(Root,Path.GetFileName(file)));
                await cutter.Export(movie).WaitAsync(token);
                if (cutter.LastExport!=movie) throw new IOException("Pause output missing");
                int[] wanted=markers.SelectMany((m,i)=>Enumerable.Repeat(m,counts[i])).ToArray();
                await Decode(movie,-1,wanted);
                Check(true,"F09-10 decoded markers 42/37/18 without paused frames: "+string.Join("+",counts));
                await File.WriteAllTextAsync(Path.Combine(Root,"segments.txt"),string.Join(" ",counts),token);
                return await running.WaitAsync(token);
            }
            if (!quick)
            {
                string old=Sessions().Single();
                var status=Bar()!.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus");
                string[] SealedClips()=>Directory.GetFiles(old,"clip-*.mkv");
                string[] Pending()=>Directory.GetFiles(old,"pending-*.part.mkv");
                bool SameTake(string pending,int count)=>Sessions().Single()==old && SealedClips().Length==count &&
                    Pending().Single()==pending && status.Text?.StartsWith("录制中")==true;
                async Task Switch(Button action,string stage,bool replace)
                {
                    // The worker can acknowledge a transition between two polling ticks.
                    bool processing=false;
                    void Observe(object? sender,AvaloniaPropertyChangedEventArgs change)
                    {
                        if (change.Property==TextBlock.TextProperty && status.Text=="正在处理录制片段…" &&
                            status.IsEffectivelyVisible && ButtonFor("暂停")==null && ButtonFor("继续")==null &&
                            ButtonFor("重录")==null && ButtonFor(stop)==null) processing=true;
                    }
                    status.PropertyChanged+=Observe;
                    try
                    {
                        Press(action);
                        await Wait(()=>ButtonFor("暂停")!=null && ButtonFor("重录")!=null && ButtonFor(stop)!=null &&
                            status.Text?.StartsWith("录制中")==true && (!replace || !Directory.Exists(old)),stage);
                        Check(processing,"F09-09 "+stage+" processing label and disabled controls");
                    }
                    finally { status.PropertyChanged-=Observe; }
                    await Live(stage+" live");
                }
                async Task Confirm(bool discard,bool yes)
                {
                    string pending=Pending().Single();
                    string title=discard?"退出录屏":"重新录制";
                    string prompt=discard?"放弃本次录制及所有片段？":"从头录制并放弃前面的片段？";
                    Press(ButtonFor(discard?"×":"重录")!);
                    Window? Question()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title==title);
                    await Wait(()=>Question()?.ClientSize.Width>0,title);
                    var contents=Question()!.GetVisualDescendants().ToArray();
                    Check(contents.OfType<TextBlock>().Any(t=>t.Text==prompt) &&
                        contents.OfType<Button>().Any(b=>b.Content as string=="否" && !b.IsDefault && b.IsCancel) &&
                        contents.OfType<Button>().Any(b=>b.Content as string=="是" && b.IsDefault && !b.IsCancel),
                        "F09-11 "+title+" original question and default Yes");
                    await Task.Delay(350,token);
                    Check(SameTake(pending,yes?1:0),"F09-11 "+title+" no pause while awaiting the answer");
                    var answer=contents.OfType<Button>().Single(b=>b.Content as string==(yes?"是":"否"));
                    if (yes)
                    {
                        await Source(37);
                        await Switch(answer,"confirmed retake",true);
                        Check(Question()==null && Sessions().Single()!=old && !Directory.Exists(old),
                            "F09-11 old take replaced only after confirmation");
                        return;
                    }
                    Press(answer);
                    await Wait(()=>Question()==null && ButtonFor("暂停")!=null && ButtonFor("重录")!=null &&
                        ButtonFor(stop)!=null,"cancel "+title);
                    Check(SameTake(pending,0),"F09-11 old take still recording in same segment after cancelling "+title);
                }
                await Confirm(discard:false,yes:false);
                await Confirm(discard:true,yes:false);
                Press(ButtonFor("暂停")!);
                await Wait(()=>ButtonFor("继续")!=null && status.Text?.StartsWith("已暂停")==true,"explicit pause");
                string original=SealedClips().Single();
                Check(Pending().Length==0 && await Decode(original,42)>=6,"F09-11 old take sealed once on explicit pause");
                await Switch(ButtonFor("继续")!,"resume",false);
                Check(SealedClips().Single()==original,"F09-11 resume preserves original clip");
                await Confirm(discard:false,yes:true);
            }
            Press(ButtonFor(stop)!);
            if (!quick)
            {
                VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
                await Wait(()=>Editor()!=null,"edit replacement only");
                var editor=Editor()!;
                await editor.ClipReady(token);
                var clip=Directory.GetFiles(Sessions().Single(),"clip-*.mkv").Single();
                int frames=int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
                Check(await Decode(clip,37)==frames,"F09-11 replacement sealed length "+frames);
                await editor.Export(movie).WaitAsync(token);
                if (editor.LastExport!=movie) throw new IOException("Unexpected editor output");
                if (await Decode(movie,37)!=frames) throw new IOException("Old take leaked into the final timeline");
            }
            return await running.WaitAsync(token);
        }
        async Task<int> Decode(string file,int expected,int[]? wanted=null)
        {
            var info=new ProcessStartInfo(ffmpeg) { UseShellExecute=false,RedirectStandardError=true,
                RedirectStandardOutput=true,ArgumentList={"-nostdin","-v","info","-protocol_whitelist","file","-i",file,
                    "-an","-fps_mode","passthrough","-pix_fmt","gray","-f","rawvideo","pipe:1"} };
            info.Environment.Remove("FFREPORT");
            using var process=Process.Start(info) ?? throw new IOException("No decoder");
            var log=process.StandardError.ReadToEndAsync(token);
            using var data=new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(data,token);
            await process.WaitForExitAsync(token);
            var metadata=await log;
            if (process.ExitCode!=0 || !metadata.Contains("320x180")) throw new IOException("Decode error "+metadata[^Math.Min(210,metadata.Length)..]);
            if (pauses && audioMode==0 && metadata.Contains("Audio:")) throw new IOException("Unexpected silent audio track");
            if (pauses && audioMode!=0 && wanted==null)
            {
                var sound=new ProcessStartInfo(ffmpeg) { UseShellExecute=false, RedirectStandardOutput=true,
                    ArgumentList={"-nostdin","-v","error","-i",file,"-vn","-ac","1","-ar","48000","-f","s16le","pipe:1"} };
                using var audio=Process.Start(sound) ?? throw new IOException("Missing PCM decoder");
                using var pcm=new MemoryStream();
                await audio.StandardOutput.BaseStream.CopyToAsync(pcm,token);
                await audio.WaitForExitAsync(token);
                var samples=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,short>(pcm.ToArray()).ToArray();
                if (audio.ExitCode!=0 || samples.Length==0) throw new IOException("Invalid sealed audio");
                int lead=Array.FindIndex(samples,s=>Math.Abs((int)s)>=400);
                int end=Array.FindLastIndex(samples,s=>Math.Abs((int)s)>=400);
                string detail=$"F09-10 id={expected} quiet samples {lead}/{samples.Length-end-1}";
                if (mac) detail+=MacPauseScreen.CutMetrics(samples);
                Check(lead>=0,detail);
                File.AppendAllText(Path.Combine(Root,"pulse.txt"),detail+"\n");
            }
            var raw=data.GetBuffer();
            int frames=(int)data.Length/(320*180);
            Check(frames>=6 && frames*320*180==data.Length,"timeline frames="+frames);
            if (cameraAuth)
            {
                // A bright source stripe at this inset becomes red or magenta
                // only after the delayed fixture starts returning actual frames.
                int[] levels=Enumerable.Range(0,frames).Select(n=>(int)raw[(n*180+155)*320+290]).ToArray();
                bool firstOnly=cameraWaitPause && wanted==null && expected==42;
                int before=firstOnly ? frames : (wanted?.TakeWhile(id=>id==42).Count() ?? 0)+1;
                Check(levels.Take(before).All(value=>value>190) && (firstOnly || levels.TakeLast(5).All(value=>value<150)),
                    $"F09-08 camera absent for first {before} frames, restored={!firstOnly}, gray levels {string.Join(",",levels)}");
            }
            if (wanted!=null && wanted.Length!=frames) throw new IOException("Frame count mismatch "+frames+" vs "+wanted.Length);
            for (int n=0;n<frames;n++)
            for (int bit=0;bit<6;bit++)
            {
                int x=(2*bit+1)*320/12;
                int value=raw[(n*180+90)*320+x];
                if (wanted!=null) expected=wanted[n];
                if (((expected>>bit)&1)==1 ? value<180 : value>70)
                    throw new IOException($"Frame {n}/{frames} stripe {bit} level {value}, expected ID {expected}");
            }
            if (quick)
            {
                string tag=codec switch {
                    "软件编码 x264"=>"libx264", "Apple VideoToolbox"=>"h264_videotoolbox",
                    "NVIDIA NVENC"=>"h264_nvenc","Intel Quick Sync"=>"h264_qsv","AMD AMF"=>"h264_amf",
                    _=>throw new IOException("Unrecognized encoder "+codec)
                };
                Check(metadata.Contains("Video: h264") && metadata.Contains(tag),
                    $"F09-17 H264 label={codec} tag={tag} metadata="+
                    string.Join(" / ",metadata.Split('\n').Where(s=>s.Contains("encoder")).Take(3)));
            }
            Check(true,$"decoded {Path.GetFileName(file)} {frames} frames "+(wanted==null?$"all ID={expected}":"all markers matched"));
            return frames;
        }
        Show();
        try
        {
            await Source(quick?37:42);
            if (operation=="capture-quick")
            {
                Check(await Run(true)==null && pick==1 && !Directory.EnumerateFileSystemEntries(output).Any() &&
                      !Directory.EnumerateFileSystemEntries(scratch).Any(),"F09-17 cancel before creating output");
                if (!IsVisible) Show();
            }
            string? result=await Run(false);
            if (closeOnly && !boardMic)
            {
                Check(result==null && !File.Exists(movie) && Sessions().Length==0 && pick==0,
                    "F09-09 close confirmed, no movie or scratch session");
                return;
            }
            Check(result==movie && pick==(operation=="capture-quick"?2:quick?1:0) && !editingVideo && File.Exists(movie) &&
                  (unconfirmed ? Sessions().Length==1 :
                   Sessions().Length==0 && !Directory.EnumerateDirectories(scratch,".FlyPin-*").Any()),
                  $"published selected path only, picker={pick}, result={result}, encoder={codec}");
            if (quick)
            {
                int count=await Decode(movie,37);
                if (interrupt) Check(true,$"F09-15 quick MP4 all {count} frames ID 37");
            }
        }
        finally
        {
            if (cameraAuth)
            {
                Environment.SetEnvironmentVariable("FLYPIN_TEST_CAMERA_DELAY",null);
                Environment.SetEnvironmentVariable("FLYPIN_TEST_CAMERA_OPEN",null);
            }
            Hide();
            if (peer!=null && !peer.HasExited) { peer.StandardInput.Close(); await peer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        }
    }

    private const string TimelineScreen="""
        import sys, tkinter as tk
        app=tk.Tk()
        app.overrideredirect(True)
        app.geometry('320x180+40+40')
        image=tk.Canvas(app,bd=0,highlightthickness=0)
        image.pack(fill='both',expand=True)
        app.update()
        def swap(stream,mask):
            line=stream.readline()
            if not line:
                app.destroy()
                return
            value=int(line)
            for i in range(6):
                color='#e8e8e8' if value>>i&1 else '#181818'
                image.create_rectangle(i*320//6,0,(i+1)*320//6,180,fill=color,outline='')
            app.lift()
            app.after(100,lambda: print(value,flush=True))
        app.tk.createfilehandler(sys.stdin,tk.READABLE,swap)
        app.mainloop()
        """;
}
#endif
