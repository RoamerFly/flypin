using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Security.Cryptography;

namespace FlyPin.Desktop;

// An isolated application entry point. The device query, dialog, recording
// controls, microphone capture and export are all normal production code.
internal sealed class WaylandAudioReconnect : Application
{
    internal static Func<Task>? BeforeWorker;
    internal static Func<Task>? BeforeFirstStart;
    internal static Func<Task<Dictionary<string,string>>>? CameraQuery;
    internal static Action<System.Diagnostics.Process,string>? RejectedWorker;
    internal static bool StartupRetry { get; private set; }
    internal static bool StartupExport { get; private set; }
    private static bool loss,x11,output,manual,quick,pipewire,pulseStop,retakeRace,mutedRetake,muteReconnect,quickPaused;
    private static bool VirtualDisplay(string home)
    {
        var display=Environment.GetEnvironmentVariable("DISPLAY");
        var auth=Path.Combine(home,"x11.auth");
        if (!RecordingHost.LocalAudio || DesktopCapture.UsesPortal ||
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")!="x11" ||
            Environment.GetEnvironmentVariable("XAUTHORITY")!=auth || !File.Exists(auth) ||
            display==null || !System.Text.RegularExpressions.Regex.IsMatch(display,@"^:[1-9]\d{1,4}$") ||
            !int.TryParse(File.ReadAllText("/tmp/.X"+display[1..]+"-lock").Trim(),out int pid) || pid<2 ||
            File.ReadAllText($"/proc/{pid}/comm").Trim()!="Xvfb") return false;
        var args=File.ReadAllText($"/proc/{pid}/cmdline").Split('\0');
        return args.Contains(display) && args.Zip(args.Skip(1)).Contains(("-auth",auth)) &&
            args.Zip(args.Skip(1)).Contains(("-nolisten","tcp"));
    }
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        pulseStop=args is ["x11-pulse-stop"];
        retakeRace=args is ["retake-audio-race"];
        mutedRetake=args is ["retake-muted" or "x11-retake-muted"];
        muteReconnect=args is ["mute-reconnect" or "x11-mute-reconnect"];
        quickPaused=args is ["quick-paused-loss"];
        StartupExport=args is ["x11-startup-export" or "weston-startup-export"];
        StartupRetry=StartupExport || args is ["x11-startup-retry" or "weston-startup-retry"];
        x11=args is ["x11-startup-retry" or "x11-startup-export"] || pulseStop || retakeRace || args is ["x11-mute-reconnect" or "x11-retake-muted" or "x11-loss" or "x11-output-stop" or "x11-quick-mix-loss"];
        output=args is ["output-loss" or "x11-output-stop"];
        manual=args is ["paused-loss"];
        quick=quickPaused || args is ["quick-mix-loss" or "x11-quick-mix-loss"];
        pipewire=args is ["pipewire-mix-loss"];
        loss=StartupRetry || x11 || output || manual || quick || pipewire || mutedRetake || muteReconnect || args is ["loss"];
        if (!OperatingSystem.IsLinux() || args.Length!=0 && !loss || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-audio-") ||
            home!=Env("XDG_RUNTIME_DIR") || Env("PULSE_SERVER")!="unix:"+home+"/pulse/native" ||
            pipewire && (Env("PIPEWIRE_RUNTIME_DIR")!=home || !File.Exists(Path.Combine(home,"pipewire-0"))) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Directory.GetCurrentDirectory()!=Path.Combine(home,"FlyPin") || RecordingHost.Fixture ||
            Directory.Exists("env/data") || (x11 ? !VirtualDisplay(home) :
                Env("WAYLAND_DISPLAY")!="flypin-audio" || Env("DISPLAY")!=null ||
                !RecordingHost.PortalAudio || !DesktopCapture.UsesPortal)) return 2;
        var builder=AppBuilder.Configure<WaylandAudioReconnect>().UsePlatformDetect();
        if (!x11) builder.UseWayland();
        return builder.StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize()=>Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var owner=new SaveWindow();
                app.MainWindow=owner;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(48));
                Window? page=null;
                if (x11)
                {
                    page=new Window { Title="FlyPin Xvfb recording source",WindowDecorations=WindowDecorations.None,
                        WindowStartupLocation=WindowStartupLocation.Manual,Position=new PixelPoint(0,0),
                        Width=1600,Height=1000,Background=Brushes.Blue };
                    page.Show();
                }
                try { await owner.CheckAudioReconnect(app,timeout.Token,loss,page,output,manual,quick,pipewire,pulseStop,retakeRace,mutedRetake,muteReconnect,quickPaused); }
                finally { page?.Close(); }
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText("failure.txt",error.ToString());
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    // Supply only video, without opening a desktop grant or any real inputs.
    private sealed class ReconnectVideo : IRecordingCast
    {
        internal int Reads;
        internal volatile int Phase=2;
        public CastMonitor? Monitor=>null;
        public bool HideRecordingControls { get; init; }
        public CancellationToken Revoked=>CancellationToken.None;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        internal SKBitmap Frame()
        {
            var image=new SKBitmap(400,240,SKColorType.Bgra8888,SKAlphaType.Opaque);
            image.Erase(Phase switch { 0=>SKColors.Blue,1=>SKColors.Magenta,_=>SKColors.Lime });
            return image;
        }
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Reads);
            return Task.FromResult<SKBitmap?>(Frame());
        }
    }

    internal async Task CheckAudioReconnect(IClassicDesktopStyleApplicationLifetime app,CancellationToken token,bool loss,
        Window? page,bool output,bool manual,bool quick,bool pipewire,bool pulseStop,bool retakeRace,bool mutedRetake,bool muteReconnect,bool quickPaused)
    {
        static void Step(string step)=>File.WriteAllText("step.txt",step);
        static void Check(bool ok,string reason)
        {
            if (!ok) throw new IOException(reason);
        }
        static void Click(Button button)
        {
            Check(button.IsEffectivelyEnabled && button.IsEffectivelyVisible && button.Bounds.Width>0,
                "unavailable "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        bool x11=page!=null;
        string? removed=Environment.GetEnvironmentVariable("FLYPIN_LATE_DEVICE");
        bool cameraLoss=removed=="camera-mic";
        const string absent="/dev/v4l/by-id/flypin-absent-video-index0";
        if (cameraLoss)
        {
            Check(!File.Exists(absent),"test camera must not exist");
            WaylandAudioReconnect.CameraQuery=()=>Task.FromResult(File.Exists("removed")
                ? new Dictionary<string,string>() : new() { [absent]="Temporary camera" });
        }
        bool switchMic=removed=="switch-mic";
        bool defaultMic=switchMic || removed is "default-mic" or "no-pcm";
        bool lateOutput=removed=="output", lateMic=removed=="mic" || defaultMic || cameraLoss, late=lateOutput || lateMic;
        if (late) Check(WaylandAudioReconnect.StartupExport,"late removal requires startup export");
        bool defaultStream=Environment.GetEnvironmentVariable("FLYPIN_DEFAULT_STREAM_LOSS")=="1";
        if (defaultStream) Check(loss && !x11 && !output && !manual && !pipewire,"private default input test");
        bool defaultMonitor=defaultStream && Environment.GetEnvironmentVariable("FLYPIN_DEFAULT_MONITOR")=="1";
        if (defaultMonitor) output=true;
        bool monitorRetake=defaultMonitor && Environment.GetEnvironmentVariable("FLYPIN_RETAKE_DEFAULT")=="1";
        bool modalLoss=Environment.GetEnvironmentVariable("FLYPIN_MODAL_DEFAULT")=="1";
        if (modalLoss) Check(defaultMonitor && !quick && !monitorRetake,"normal monitor modal loss expected");
        if (monitorRetake)
        {
            Check(!quick,"normal monitor retake expected");
            retakeRace=true;
        }
        Step(x11?"X11 profile":"Wayland profile");
        var folder=Directory.GetCurrentDirectory();
        Check(HasWaylandWindow!=x11 && !IsVisible && !capturing && tray==null &&
            Portable.Data==Path.Combine(folder,"env","data") && !Directory.EnumerateFileSystemEntries(Portable.Data).Any(),
            "expected an empty isolated profile");
        var screen=x11?DesktopCapture.Displays(Screens,false).Areas.Single():new PixelRect(0,0,400,240);
        var region=x11?new PixelRect(50,60,320,128):new PixelRect(32,32,320,128);
        async Task VerifyDesktop(SKColor expected)
        {
            if (page==null) return;
            Check(screen==new PixelRect(0,0,1600,1000) && page.IsVisible && page.RenderScaling==1 &&
                page.PlatformImpl?.GetType().Assembly.GetName().Name=="Avalonia.X11" &&
                new PixelRect(page.PointToScreen(default),PixelSize.FromSize(page.ClientSize,1)).Contains(region),
                "not the private 1600x1000 X11 capture source");
            using var crop=await DesktopCapture.Grab(region,false,token) ?? throw new IOException("missing X11 preview");
            for (int y=0;y<region.Height;y++) for (int x=0;x<region.Width;x++)
                if (crop.GetPixel(x,y)!=expected) throw new IOException($"X11 crop {x},{y} expected {expected}");
        }
        if (x11)
        {
            await Task.Delay(450,token);
            await VerifyDesktop(SKColors.Blue);
        }
        var movie=Path.Combine(folder,"named.mp4");
        var temp=Portable.Workspace("temp");
        await using var video=new ReconnectVideo { Phase=loss ? 0 : 2, HideRecordingControls=quickPaused };
        async Task<string?> Open()
        {
            // The recorder consumes the initial image when capturing starts.
            // Every separate invocation must supply its own fresh frame.
            using var image=x11 ? await DesktopCapture.Grab(screen,false,token) ??
                throw new IOException("missing X11 desktop") : video.Frame();
            return await RecordingToolbar.Run(this,screen,region,1,folder,x11?null:video,image,false);
        }
        T? Visible<T>() where T:Window=>app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
        Window? Controller()=>app.Windows.SingleOrDefault(w=>w.Title==(quick?"FlyPin · 快速 MP4":"FlyPin · 录屏") && w.IsVisible);
        bool Empty()=>Controller()==null && !Directory.EnumerateDirectories(temp,".FlyPin-*").Any();
        Step(output?"enumerate two playback devices":"enumerate two microphones");
        var run=Open();
        async Task Wait(Func<bool> ready)
        {
            while (!ready())
            {
                if (run.IsCompleted) throw new IOException("recorder returned early "+await run);
                await Task.Delay(40,token);
            }
        }
        await Wait(()=>Visible<RecordingOptions>()?.ClientSize.Width>0);
        await Task.Delay(200,token);
        var dialog=Visible<RecordingOptions>()!;
        T Field<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        var toggle=Field<CheckBox>(output?"systemAudio":"microphone");
        var devices=Field<ComboBox>(output?"systemAudioDevice":"microphoneDevice");
        var unused=Field<ComboBox>(output?"microphoneDevice":"systemAudioDevice");
        var hint=Field<TextBlock>("deviceNotice");
        var start=Field<Button>("start");
        var refresh=Field<Button>("refreshDevices");
        string Labels()=>string.Join("|",devices.Items.Select(d=>d?.ToString()));
        string State()=>$"{Labels()} index={devices.SelectedIndex} source={dialog.Source} notice={hint.Text}";
        void Idle()
        {
            Check(Visible<RecordingOptions>()==dialog && !run.IsCompleted && Empty() && video.Reads==0 &&
                toggle.IsChecked==true && dialog.Source==(output?1:2) && devices.IsEffectivelyEnabled &&
                unused.SelectedIndex==0 && !unused.IsEffectivelyEnabled && dialog.Audio==new RecordingAudioSelection(),
                "unexpected activity before confirmation "+State());
        }
        var defaultLabel=output?"跟随系统默认输出":"默认麦克风";
        // PipeWire can localize or disambiguate remapped device descriptions.
        // Resolve the actual option by ID, then verify what Start submitted.
        static int Named(ComboBox field,string id)=>field.Items.Cast<object>().Select((item,i)=>(item,i))
            .Single(pair=>pair.item.GetType().GetProperty("Id")?.GetValue(pair.item) as string==id).i;
        Check(dialog.Source==0 && toggle.IsEffectivelyEnabled && toggle.IsEffectivelyVisible && !devices.IsEffectivelyEnabled &&
            devices.SelectedIndex==0 && (pipewire ? devices.ItemCount==3 && devices.SelectedItem?.ToString()==defaultLabel :
                Labels()==defaultLabel+"|FlyPin-M800|FlyPin-Z1200"),State());
        toggle.IsChecked=true;
        devices.SelectedIndex=defaultStream || defaultMic ? 0 : pipewire?Named(devices,"flypin_selected"):2;
        Idle();
        Check((defaultStream || defaultMic ? devices.SelectedItem?.ToString()==defaultLabel : pipewire ? devices.SelectedIndex>0 : devices.SelectedItem?.ToString()=="FlyPin-Z1200") && start.IsEffectivelyEnabled,State());
        int notices=0,editors=0;
        bool savedOnOpen=false;
        using var observe=quick?Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
            if (w is VideoExportDialog) editors++;
            if (w.Title!="快速 MP4") return;
            notices++;
            savedOnOpen=File.Exists(movie) && new FileInfo(movie).Length>1024;
        },RoutingStrategies.Direct,true):null;
        if (pipewire || mutedRetake || WaylandAudioReconnect.StartupRetry)
        {
            Step(defaultMic?"choose named speaker alongside default microphone":"choose named speaker alongside named microphone");
            Field<CheckBox>("systemAudio").IsChecked=true;
            unused.SelectedIndex=Named(unused,"tone1600");
            Check(dialog.Source==3 && unused.IsEffectivelyEnabled && unused.SelectedIndex>0 &&
                Field<CheckBox>("quick").IsChecked!=true && start.IsEffectivelyEnabled,State());
        }
        if (WaylandAudioReconnect.StartupRetry)
        {
            if (cameraLoss)
            {
                Click(Field<Button>("loadCameras"));
                await Wait(()=>Field<ComboBox>("cameraDevice").IsVisible && start.IsEffectivelyEnabled);
                Field<ComboBox>("cameraDevice").SelectedIndex=1;
                Check(dialog.Camera==absent && start.IsEffectivelyEnabled,"temporary camera selection failed");
            }
            int launches=0,rejected=0;
            var acceptedDialog=dialog;
            var wanted=new RecordingAudioSelection("tone1600",defaultMic ? null : "flypin_selected");
            async Task RemoveSelectedDevice()
            {
                Check(++launches==1 && !acceptedDialog.IsVisible && Visible<RecordingOptions>()==null && acceptedDialog.Audio==wanted &&
                    Controller()!=null,"expected accepted mixed-device options before removal");
                Step(late?"worker ready, awaiting "+removed+" removal":"accepted options, awaiting private mic removal");
                File.WriteAllText("selected","");
                await Wait(()=>File.Exists("removed"));
                Step(late?"start with unavailable "+removed:"launching recorder with unavailable selected mic");
            }
            if (late) WaylandAudioReconnect.BeforeFirstStart=RemoveSelectedDevice;
            else WaylandAudioReconnect.BeforeWorker=RemoveSelectedDevice;
            WaylandAudioReconnect.RejectedWorker=(worker,reply)=>
            {
                Check(++rejected==1 && launches==1 && worker.StartInfo.FileName==RecordingToolbar.Backend &&
                    (defaultMic ? !worker.StartInfo.Environment.ContainsKey(RecordingAudioSelection.MicKey) :
                        worker.StartInfo.Environment[RecordingAudioSelection.MicKey]==wanted.Mic) &&
                    worker.StartInfo.Environment[RecordingAudioSelection.OutputKey]==wanted.Output &&
                    reply==(lateOutput?"NO_MONITOR":lateMic?"NO_MICROPHONE":"NO_AUDIO_DEVICE") && worker.ExitCode==3,"expected actual audio device rejection");
                if (cameraLoss)
                    Check(Controller()!.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="recordingCamera" &&
                        t.IsVisible && t.Text=="摄像头不可用"),"missing worker camera warning before reselect");
                File.WriteAllText("worker.txt",$"pid={worker.Id} reply={reply} exit={worker.ExitCode} output={wanted.Output} mic={wanted.Mic ?? "default"}\n");
            };
            try
            {
                Step("confirm mix before removal");
                Click(start);
                await Wait(()=>Visible<RecordingOptions>() is { } retry && retry!=acceptedDialog && retry.ClientSize.Width>0);
                dialog=Visible<RecordingOptions>()!;
                dialog.UpdateLayout();
                devices=Field<ComboBox>("microphoneDevice");
                unused=Field<ComboBox>("systemAudioDevice");
                start=Field<Button>("start");
                refresh=Field<Button>("refreshDevices");
                hint=Field<TextBlock>("deviceNotice");
                bool Retained()=>Empty() && dialog.Source==3 && (defaultMic ?
                    devices.SelectedIndex==0 && devices.SelectedItem?.ToString()==defaultLabel :
                    devices.SelectedIndex==Named(devices,wanted.Mic!)) &&
                    unused.SelectedIndex==Named(unused,wanted.Output!) && refresh.IsEffectivelyEnabled;
                if (defaultMic)
                {
                    string help=ToolTip.GetTip(hint) as string ?? "";
                    Check(rejected==1 && Retained() && devices.ItemCount==(switchMic || removed=="no-pcm"?2:1) && hint.IsEffectivelyVisible &&
                        hint.Text is { } notice && notice.Contains("麦克风打开失败") && help.Contains("输入设备") &&
                        !new[]{"权限","未授权","拒绝","受限","已断开"}.Any(word=>(notice+help).Contains(word)),State()+" "+help);
                    File.WriteAllText("retry-notice.txt",hint.Text+" / "+help);
                }
                else Check(rejected==1 && Retained() && !start.IsEffectivelyEnabled &&
                    hint.Text?.Contains(lateOutput?"系统声音设备已断开":"麦克风已断开")==true &&
                    (lateOutput?unused:devices).SelectedItem?.ToString()=="原设备不可用，请重新选择",State());
                bool SingleInput()=>Empty() && dialog.Source==(lateOutput?2:1) &&
                    unused.IsEffectivelyEnabled==lateMic && devices.IsEffectivelyEnabled==lateOutput &&
                    (lateOutput ? devices.SelectedIndex==Named(devices,wanted.Mic!) :
                        unused.SelectedIndex==Named(unused,wanted.Output!)) && start.IsEffectivelyEnabled &&
                    hint.Text is { } message && !message.Contains("已断开") && !message.Contains("不可用") &&
                    !message.Contains("系统声音设备") && !message.Contains("打开失败") && ToolTip.GetTip(hint) as string==message;
                if (late && !switchMic)
                {
                    if (cameraLoss)
                    {
                        var camera=Field<ComboBox>("cameraDevice");
                        Check(camera.SelectedItem?.ToString()=="原设备不可用，请重新选择","missing camera placeholder");
                        camera.SelectedIndex=0;
                        Check(dialog.Camera==null && !start.IsEffectivelyEnabled,"mic must still block start");
                    }
                    var lost=Field<CheckBox>(lateOutput?"systemAudio":"microphone");
                    Check(lost.IsEffectivelyEnabled && lost.IsChecked==true,"missing switch: "+removed);
                    lost.IsChecked=false;
                    Check(SingleInput(),State());
                }
                Step(late?"second dialog ready without "+removed:"second dialog blocked, restore same ID with a new name");
                File.WriteAllText("rejected","");
                await Wait(()=>File.Exists("restored"));
                if (switchMic)
                {
                    Step("refresh and switch failed default to named microphone");
                    Click(refresh);
                    await Wait(()=>refresh.IsEffectivelyEnabled && devices.ItemCount==3);
                    Check(Retained() && hint.Text?.Contains("麦克风打开失败")==true,State());
                    devices.SelectedIndex=Named(devices,"flypin_selected");
                    Check(dialog.Source==3 && start.IsEffectivelyEnabled && devices.SelectedIndex>0 &&
                        hint.Text is { } message && !message.Contains("打开失败") &&
                        ToolTip.GetTip(hint) as string==message,State());
                    late=lateMic=false; // expect both named routes after retry
                }
                else if (late) Check(SingleInput(),State());
                else
                {
                    Check(!start.IsEffectivelyEnabled && Retained(),State());
                    Click(refresh);
                    await Wait(()=>refresh.IsEffectivelyEnabled && start.IsEffectivelyEnabled);
                    Check(Retained() && devices.SelectedIndex==1 && devices.SelectedItem?.ToString()=="FlyPin-A1200",State());
                }
                if (!WaylandAudioReconnect.StartupExport)
                {
                    Click(Field<Button>("cancel"));
                    Check(await run.WaitAsync(token)==null && launches==1 && rejected==1 && Empty() &&
                        Visible<RecordingOptions>()==null && Visible<VideoExportDialog>()==null && !File.Exists(movie),
                        "cancel after worker rejection must leave no take");
                    Step("done");
                    return;
                }
            }
            finally
            {
                WaylandAudioReconnect.BeforeWorker=null;
                WaylandAudioReconnect.BeforeFirstStart=null;
                WaylandAudioReconnect.RejectedWorker=null;
            }
        }
        if (quick && defaultStream)
        {
            Step(defaultMonitor?"default playback only and quick MP4":"default microphone only and quick MP4");
            dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            Field<CheckBox>("quick").IsChecked=true;
            Check(dialog.Source==(output?1:2) && !unused.IsEffectivelyEnabled && devices.SelectedIndex==0 &&
                start.IsEffectivelyEnabled && !File.Exists(movie),State());
        }
        else if (quick)
        {
            Step("select both named inputs and quick MP4");
            Field<CheckBox>("systemAudio").IsChecked=true;
            unused.SelectedIndex=unused.Items.Cast<object>().Select((item,i)=>(item,i))
                .Single(pair=>pair.item.ToString()=="FlyPin-S1600").i;
            dialog.ChooseQuickPath=()=>Task.FromResult<string?>(movie);
            Field<CheckBox>("quick").IsChecked=true;
            Check(dialog.Source==3 && unused.IsEffectivelyEnabled && unused.SelectedIndex>0 &&
                devices.SelectedIndex==2 && start.IsEffectivelyEnabled && !File.Exists(movie),State());
        }
        if (!loss)
        {
            Step("remove selected microphone");
            File.WriteAllText("selected","");
            await Wait(()=>File.Exists("removed"));
            Idle();
            Step("Start after unplug");
            Click(start);
            await Wait(()=>!dialog.IsVisible || start.Parent is Control { IsEffectivelyEnabled:true });
            await Task.Delay(120,token);
            Idle();
            const string warning="麦克风已断开，请重新选择或刷新设备。";
            Check(Labels()=="默认麦克风|FlyPin-M800|原设备不可用，请重新选择" && devices.SelectedIndex==2 &&
                !start.IsEffectivelyEnabled && refresh.IsEffectivelyEnabled && hint.IsEffectivelyVisible &&
                hint.Text==warning && ToolTip.GetTip(hint) as string==warning,State());
            Step("restore same ID under changed label");
            File.WriteAllText("rejected","");
            await Wait(()=>File.Exists("restored"));
            Idle();
            Check(!start.IsEffectivelyEnabled && hint.Text==warning,State());
            Step("refresh restores ID and moves it from second to first");
            Click(refresh);
            await Wait(()=>refresh.IsEffectivelyEnabled);
            await Task.Delay(300,token);
            Idle();
            Check(Labels()=="默认麦克风|FlyPin-A1200|FlyPin-M800" && devices.SelectedIndex==1 &&
                start.IsEffectivelyEnabled && hint.Text=="同时勾选可混录两路声音，MP4 保留音轨。",State());
        }
        Step(WaylandAudioReconnect.StartupExport?"start from restored second dialog":defaultMonitor?"Start before moving default output":defaultStream?"Start before default mic stream disconnect":output || pipewire?"Start before playback device removal":loss?"Start before live microphone removal":"explicit Start with reconnected microphone");
        Click(start);
        await Wait(()=>quickPaused ? PauseSharedScreen!=null && Controller()==null && video.Reads>=3 : Controller()!=null);
        var expectedAudio=lateMic?new RecordingAudioSelection("tone1600",null):defaultStream?new RecordingAudioSelection():output?new RecordingAudioSelection("tone1200",null):new RecordingAudioSelection(quick || pipewire || mutedRetake || WaylandAudioReconnect.StartupExport && !lateOutput?"tone1600":null,"flypin_selected");
        Check(!dialog.IsVisible && dialog.Audio==expectedAudio,"wrong named ID");
        var bar=Controller()!;
        bool Recording()=>bar.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="recordingStatus" &&
            t.Text?.Replace(" ","").StartsWith("录制中")==true);
        if (!quickPaused) await Wait(()=>Recording() && (x11 || video.Reads>=3));
        await VerifyDesktop(SKColors.Blue);
        string? first=null,digest=null;
        static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        async Task SignalRecording()
        {
            int before=Volatile.Read(ref video.Reads);
            File.WriteAllText("selected","");
            if (!defaultMonitor || monitorRetake || modalLoss) return;
            Step("default output migration must not pause or save");
            await Wait(()=>
            {
                Check(Controller()==bar && Recording() && notices==0 && editors==0 && !File.Exists(movie),
                    "default route change interrupted a live recording");
                return File.Exists("migrated");
            });
            Check(Volatile.Read(ref video.Reads)>=before+3 &&
                bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
                    !b.IsEffectivelyEnabled && b.Content as string=="系统声音" && !b.Classes.Contains("audioWarning")),
                "audio warning or missing frames after default route change");
            Step("interrupt the migrated default playback stream");
            File.WriteAllText("migration-confirmed","");
        }
        if (quick)
        {
            Check(dialog.FastPath==movie && !File.Exists(movie) && (quickPaused ? PauseSharedScreen!=null :
                bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible && b.Content as string=="停止并保存")),
                "quick MP4 not recording");
            // Fast save deletes the draft before the notice. Observe the worker's
            // atomic rename to obtain the real sealed video length before cleanup.
            var session=Directory.GetDirectories(folder,".FlyPin-*").Single();
            var clips=new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var watch=new FileSystemWatcher(session,"clip-*.mkv") { NotifyFilter=NotifyFilters.FileName };
            watch.Renamed+=(_,e)=>clips.Enqueue(e.Name!);
            watch.Created+=(_,e)=>clips.Enqueue(e.Name!);
            watch.EnableRaisingEvents=true;
            Step(defaultStream?"quick default mic, waiting for stream loss":"quick mixed recording, waiting for microphone loss");
            await SignalRecording();
            if (quickPaused)
            {
                Step("quick pause before selected mic loss");
                Button PauseButton()=>bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="pause");
                await Wait(()=>File.Exists("request-pause"));
                // Quick MP4 only exposes Pause through monitor recall, not
                // the ordinary visible stop-only toolbar.
                Check(Controller()==null && PauseSharedScreen!=null,"expected hidden monitor controls");
                PauseSharedScreen!();
                await Wait(()=>Controller()!=null && PauseSharedScreen==null);
                bar=Controller()!;
                await Wait(()=>PauseButton().Content as string=="继续" && PauseButton().IsEffectivelyEnabled && !clips.IsEmpty);
                File.WriteAllText("manual-paused",clips.Single());
                await Wait(()=>File.Exists("removed"));
                Check(Controller()==bar && !File.Exists(movie) && notices==0 && !Recording() &&
                    PauseButton().Content as string=="继续" && File.Exists(Path.Combine(session,clips.Single())),
                    "premature publication or lost sealed clip");
                Step("quick Continue without selected microphone");
                Click(PauseButton());
            }
            await Wait(()=>File.Exists("removed"));
            Window? Notice()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速 MP4");
            Step("automatic fast save before one notice");
            await Wait(()=>Notice()?.ClientSize.Width>0 && !clips.IsEmpty);
            var notice=Notice()!;
            await Task.Delay(150,token);
            Check(savedOnOpen && notices==1 && editors==0 && !Directory.Exists(session) &&
                notice.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible &&
                    t.Text=="录制设备或编码器中断。已保存仍可读取的画面和声音。"),"expected one notice after quick save, no editor");
            var saved=Hash(movie);
            var clip=clips.Single();
            Check(clip.StartsWith("clip-000000-"),"unexpected sealed slot "+clip);
            File.WriteAllText("segments.txt",Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
            File.WriteAllText("quick-ready","");
            await Wait(()=>File.Exists("verified"));
            Check(Notice()==notice && Hash(movie)==saved,"notice or MP4 changed");
            Click(notice.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="确定"));
            Check(await run.WaitAsync(token)==movie && Notice()==null && notices==1 && editors==0 && Empty() &&
                Directory.GetFiles(folder,"*.mp4").Single()==movie && Hash(movie)==saved,"second output or prompt");
            Step("done");
            return;
        }
        string[] SealedClips(int expected)
        {
            var session=RecordingRecovery.FindAvailable(folder).Single();
            Check(session.Complete==expected && session.Pending==0 && Path.GetDirectoryName(session.Path)==temp,
                $"expected {expected} sealed clips, got {session.Complete}+{session.Pending}");
            return Directory.GetFiles(session.Path,"clip-*.mkv").Order(StringComparer.Ordinal).ToArray();
        }
        async Task StopAndExport(int count)
        {
            Step("stop and export");
            Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="stop"));
            await Wait(()=>Visible<VideoExportDialog>()!=null);
            await Task.Delay(420,token);
            var editor=Visible<VideoExportDialog>()!;
            if (loss)
            {
                var clips=SealedClips(count);
                if (WaylandAudioReconnect.StartupExport)
                {
                    first=clips.Single();
                    digest=Hash(first);
                }
                Check(clips.Length==count && clips[0]==first && Hash(clips[0])==digest,"first clip changed");
                var lengths=clips.Select(path=>int.Parse(Path.GetFileNameWithoutExtension(path).Split('-')[2]));
                File.WriteAllText("segments.txt",string.Join(" ",lengths));
                if (count==1 || pipewire || mutedRetake)
                {
                    Check(editor.Title=="剪辑录屏" && editor.ClientSize.Width>0 && !bar.IsVisible,"missing clip editor");
                    Step(late?"inspect single input after loss of "+removed:WaylandAudioReconnect.StartupExport?"inspect single mixed clip after startup retry":mutedRetake?"inspect muted and unmuted replacement clips":retakeRace?"inspect original after failed retake":pipewire?"inspect two sealed PipeWire clips":pulseStop?"inspect sealed clip with Pulse offline":
                        "inspect single sealed clip in editor without reconnecting playback");
                    File.WriteAllText("editing","");
                    await Wait(()=>File.Exists(pipewire?"clips-checked":"verified"));
                    Check(Visible<VideoExportDialog>()==editor && SealedClips(count).SequenceEqual(clips) &&
                        Hash(clips[0])==digest,"editor or original clip changed");
                }
            }
            await editor.Export(movie);
            Check(await run.WaitAsync(token)==movie && File.Exists(movie) && Empty(),"export or cleanup");
        }
        if (WaylandAudioReconnect.StartupExport)
        {
            void CheckSingleInputBar()
            {
                var buttons=bar.GetVisualDescendants().OfType<Button>().Where(b=>b.IsEffectivelyVisible).ToArray();
                if (cameraLoss)
                    Check(!bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingCamera").IsVisible,
                        "previous camera warning survived the new recording");
                if (lateMic)
                {
                    Check(dialog.Source==1 && dialog.Audio==expectedAudio &&
                        buttons.Any(b=>!b.IsEffectivelyEnabled && b.Content as string=="系统声音" &&
                            ToolTip.GetTip(b) as string=="系统声音") &&
                        !buttons.Any(b=>b.Classes.Contains("audioWarning") ||
                            (b.Content as string)?.Contains("麦克风")==true),"expected only system audio and no microphone");
                    return;
                }
                Check(dialog.Source==2 && dialog.Audio==new RecordingAudioSelection(null,"flypin_selected") &&
                    buttons.Any(b=>b.IsEffectivelyEnabled && b.Content as string=="关闭麦克风" &&
                        ToolTip.GetTip(b) as string=="点击关闭麦克风。") &&
                    !buttons.Any(b=>b.Classes.Contains("audioWarning") || b.Content as string is "系统声音" or "系统和麦克风") &&
                    !bar.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible &&
                        (t.Text?.Contains("已断开")==true || t.Text?.Contains("音源不可用")==true)),
                    "expected live named microphone only, with no stale output warning or mixed-route tooltip");
            }
            Step(late?"inspect live audio without "+removed:"inspect restored live mix");
            if (late) CheckSingleInputBar();
            File.WriteAllText("recording","");
            await Wait(()=>File.Exists("stop-ready"));
            if (late) CheckSingleInputBar();
            Check(Recording() && Controller()==bar && dialog.Audio==expectedAudio &&
                bar.GetVisualDescendants().OfType<Button>().Any(b=>b.Name=="stop" && b.IsEffectivelyEnabled &&
                    b.Content as string=="停止并剪辑"),"restored inputs did not keep recording");
            await StopAndExport(1);
            Step("done");
            return;
        }
        if (loss)
        {
            string Status()=>bar.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Name=="recordingStatus").Text ?? "";
            Button Command(string name)=>bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name==name);
            bool HasCommand(string name,string label)=>Command(name) is { IsEffectivelyVisible:true, IsEffectivelyEnabled:true }
                && Command(name).Content as string==label;
            string paused=manual?"所选音源不可用 · 重连后点继续，也可停止并剪辑":"音频设备中断 · 重连后点继续，也可停止并剪辑";
            Step(defaultStream?"disconnect default mic stream only":manual?"request manual pause before removal":"detach during recording");
            await SignalRecording();
            Window? ExitPrompt()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="退出录屏");
            if (modalLoss)
            {
                Step("request discard while recording default monitor");
                await Wait(()=>File.Exists("request-exit"));
                Check(Controller()==bar && Recording() && HasCommand("pause","暂停"),"not recording before exit");
                Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="×"));
                await Wait(()=>ExitPrompt()?.ClientSize.Width>0);
                var question=ExitPrompt()!;
                var parts=question.GetVisualDescendants().ToArray();
                Check(question.Owner==bar && parts.OfType<TextBlock>().Any(t=>t.Text=="放弃本次录制及所有片段？") &&
                    parts.OfType<Button>().Any(b=>b.Content as string=="是" && b.IsDefault) &&
                    parts.OfType<Button>().Any(b=>b.Content as string=="否" && b.IsCancel) && Recording() &&
                    !HasCommand("pause","暂停"),"missing active modal exit prompt");
                Step("do not answer, disconnect system sound");
                File.WriteAllText("exit-visible","");
                await Wait(()=>File.Exists("removed"));
                await Wait(()=>ExitPrompt()==null);
                Check(!question.IsVisible && Controller()==bar && !File.Exists(movie) && editors==0 && notices==0,
                    "audio loss accepted discard, exported or changed controller");
            }
            if (mutedRetake)
            {
                Step("pause and mute before replacing the recording");
                await Wait(()=>File.Exists("request-pause"));
                Click(Command("pause"));
                await Wait(()=>Status().StartsWith("已暂停") && HasCommand("pause","继续"));
                var oldClip=SealedClips(1).Single();
                Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="关闭麦克风"));
                await Wait(Muted);
                if (page!=null)
                {
                    page.Background=Brushes.Lime;
                    await Task.Delay(350,token);
                    await VerifyDesktop(SKColors.Lime);
                }
                else video.Phase=2;
                File.WriteAllText("manual-paused",Path.GetFileName(oldClip));
                await Wait(()=>File.Exists("request-retake"));
                Click(Command("restart"));
                Window? Prompt()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                await Wait(()=>Prompt()?.ClientSize.Width>0);
                var question=Prompt()!;
                Check(question.Owner==bar && File.Exists(oldClip),"missing previous take before confirmation");
                Step("confirm replacement without enabling microphone");
                Click(question.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="是" && b.IsDefault));
                await Wait(()=>Recording() && HasCommand("pause","暂停") && !File.Exists(oldClip));
                Check(Controller()==bar && Muted(),"successful retake enabled muted microphone");
                await Task.Delay(1700,token);
                Check(Muted() && Recording(),"replacement lost mute");
                Click(Command("pause"));
                await Wait(()=>Status().StartsWith("已暂停") && HasCommand("pause","继续"));
                first=SealedClips(1).Single();
                digest=Hash(first);
                Step("unmute explicitly and resume the replacement");
                Check(first!=oldClip && Muted(),"missing muted replacement");
                Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="开启麦克风"));
                await Wait(()=>bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyEnabled &&
                    b.IsEffectivelyVisible && b.Content as string=="关闭麦克风"));
                Click(Command("pause"));
                await Wait(()=>Recording() && HasCommand("pause","暂停"));
                await Task.Delay(1700,token);
                Check(Controller()==bar && Recording() && !Muted(),"explicit unmute lost");
                await StopAndExport(2);
                Step("done");
                return;
            }
            if (retakeRace)
            {
                Step(monitorRetake?"pause and retake with default output":"pause original, confirm replacement with the same selected microphone");
                await Wait(()=>File.Exists("request-pause"));
                Check(Controller()==bar && Recording() && HasCommand("pause","暂停"),"not recording before pause");
                Click(Command("pause"));
                await Wait(()=>Status().StartsWith("已暂停") && HasCommand("pause","继续"));
                first=SealedClips(1).Single();
                digest=Hash(first);
                var stamp=File.GetLastWriteTimeUtc(first);
                if (monitorRetake) video.Phase=1;
                else page!.Background=Brushes.Magenta;
                await Task.Delay(320,token);
                await VerifyDesktop(SKColors.Magenta);
                File.WriteAllText("manual-paused",Path.GetFileName(first));
                await Wait(()=>File.Exists("request-retake"));
                Click(Command("restart"));
                Window? Confirmation()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="重新录制");
                await Wait(()=>Confirmation()?.ClientSize.Width>0);
                var question=Confirmation()!;
                Check(question.Owner==bar && Hash(first)==digest,"old take lost before confirmation");
                Step(monitorRetake?"interrupt default output before RECORDING":"remove selected microphone during replacement acknowledgement window");
                Environment.SetEnvironmentVariable("FLYPIN_TEST_AUDIO_RACE","1");
                try
                {
                    Click(question.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="是" && b.IsDefault));
                    await Wait(()=>File.Exists("removed"));
                    await Wait(()=>
                    {
                        Check(!Recording() && File.Exists(first),"replacement committed despite input loss");
                        return Status()=="所选音源不可用 · 重连后点继续，也可停止并剪辑" &&
                            HasCommand("pause","继续") && HasCommand("stop","停止并剪辑");
                    });
                }
                finally { Environment.SetEnvironmentVariable("FLYPIN_TEST_AUDIO_RACE",null); }
                Check(Controller()==bar && Visible<RecordingOptions>()==null && !File.Exists(movie) &&
                    SealedClips(1).Single()==first && Hash(first)==digest && File.GetLastWriteTimeUtc(first)==stamp &&
                    Directory.GetDirectories(temp,".FlyPin-*").Single()==Path.GetDirectoryName(first),
                    "original take or retry controls changed after audio loss");
                File.WriteAllText("paused",Path.GetFileName(first));
                await Wait(()=>File.Exists("stop-original"));
                await StopAndExport(1);
                Step("done");
                return;
            }
            if (pipewire)
            {
                Step("PipeWire: mute live microphone before playback loss");
                await Wait(()=>File.Exists("mute"));
                Check(Controller()==bar && Recording() && HasCommand("pause","暂停"),"not recording before mute");
                Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="关闭麦克风"));
                await Wait(()=>Recording() && Muted());
                File.WriteAllText("muted","");
            }
            if (manual)
            {
                await Wait(()=>File.Exists("request-pause"));
                Check(Controller()==bar && Recording() && HasCommand("pause","暂停"),"not recording before pause");
                Step("manually pause and preserve first clip");
                Click(Command("pause"));
                await Wait(()=>Status().StartsWith("已暂停") && HasCommand("pause","继续"));
                video.Phase=1;
                first=SealedClips(1).Single();
                digest=Hash(first);
                File.WriteAllText("manual-paused",Path.GetFileName(first));
            }
            await Wait(()=>File.Exists("removed"));
            if (manual)
            {
                Check(Controller()==bar && Status().StartsWith("已暂停") && HasCommand("pause","继续") &&
                    HasCommand("stop","停止并剪辑") && SealedClips(1).Single()==first && Hash(first!)==digest,
                    "first clip or manual pause lost before failed resume");
                Step("Continue with the selected microphone absent");
                Click(Command("pause"));
            }
            string? previous=null;
            await Wait(()=>
            {
                var current=Status();
                if (previous!=current) Step((manual?"unavailable on Continue, current ":"await automatic pause, current ")+(previous=current));
                if (manual && Recording()) throw new IOException("recording resumed while selected microphone was absent");
                return current==paused && HasCommand("pause","继续");
            });
            if (!manual)
            {
                video.Phase=1;
                if (page!=null) page.Background=Brushes.Magenta;
                first=SealedClips(1).Single();
                digest=Hash(first);
            }
            string warning=manual?"音源不可用·关麦":pipewire?"系统声断开·开麦":output?"系统声断开":"麦克风断开·关麦";
            void CheckPaused()
            {
                Check(Controller()==bar && Status()==paused && HasCommand("pause","继续") && HasCommand("stop","停止并剪辑") &&
                    bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
                        b.Content as string==warning && b.Classes.Contains("audioWarning") &&
                        (!pipewire || ToolTip.GetTip(b) as string=="系统声音断开，请检查所选播放设备的连接。\n点击开启麦克风。") &&
                        (!manual || ToolTip.GetTip(b) as string=="所选音源不可用，重连后点继续。\n点击关闭麦克风。")) &&
                    Visible<RecordingOptions>()==null && SealedClips(1).Single()==first && Hash(first!)==digest,
                    "did not retain paused toolbar and original take "+Status());
            }
            CheckPaused();
            if (muteReconnect)
            {
                async Task ToggleOffline(bool mute)
                {
                    var button=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==warning);
                    Click(button);
                    warning=mute?"麦克风断开·开麦":"麦克风断开·关麦";
                    await Wait(()=>button.IsEffectivelyEnabled && button.Content as string==warning);
                    Check(ToolTip.GetTip(button) is string tip && tip.Contains(mute?"点击开启麦克风。":"点击关闭麦克风。"),
                        "wrong offline mute tooltip");
                    CheckPaused();
                }
                Step("mute disconnected microphone after automatic pause");
                await ToggleOffline(true);
                Step("retry while disconnected and retain mute");
                Click(Command("pause"));
                paused="所选音源不可用 · 重连后点继续，也可停止并剪辑";
                await Wait(()=>
                {
                    Check(!Recording(),"resumed without the selected microphone");
                    return Status()==paused && HasCommand("pause","继续");
                });
                CheckPaused();
                Step("unmute and mute again while offline without a worker");
                await ToggleOffline(false);
                await ToggleOffline(true);
            }
            Step(manual?"verify failed retry and preserved clip":"verify automatic pause and frozen first clip");
            File.WriteAllText("paused",Path.GetFileName(first));
            if (modalLoss)
            {
                await Wait(()=>File.Exists("stop-original"));
                CheckPaused();
                Check(ExitPrompt()==null && !Recording() && notices==0 && editors==0,"unexpected restart or prompt");
                await StopAndExport(1);
                Step("done");
                return;
            }
            if (pulseStop)
            {
                await Wait(()=>File.Exists("retry-offline"));
                CheckPaused();
                await VerifyDesktop(SKColors.Magenta);
                Step("try Continue while private Pulse is offline");
                Click(Command("pause"));
                await Wait(()=>
                {
                    Check(!Recording(),"resumed without the selected microphone");
                    return Status()=="所选音源不可用 · 重连后点继续，也可停止并剪辑" &&
                        HasCommand("pause","继续") && HasCommand("stop","停止并剪辑");
                });
                Check(Controller()==bar && Visible<RecordingOptions>()==null &&
                    SealedClips(1).Single()==first && Hash(first!)==digest && !File.Exists(movie),
                    "offline retry lost the controller, changed the sealed segment or saved prematurely");
                File.WriteAllText("offline-rejected",digest);
                await Wait(()=>File.Exists("stop-offline"));
                Check(Controller()==bar && HasCommand("stop","停止并剪辑") && !Recording(),
                    "offline Stop and edit unavailable");
                await StopAndExport(1);
                Step("done");
                return;
            }
            if (x11 && output)
            {
                await Wait(()=>File.Exists("stop-without-output"));
                CheckPaused();
                await VerifyDesktop(SKColors.Magenta);
                await StopAndExport(1);
                Step("done");
                return;
            }
            await Wait(()=>File.Exists("restored"));
            await Task.Delay(600,token);
            CheckPaused();
            if (manual || pipewire || defaultStream || muteReconnect)
            {
                File.WriteAllText("retry-ready","");
                await Wait(()=>File.Exists("retry-now"));
                CheckPaused();
            }
            await VerifyDesktop(SKColors.Magenta);
            Step(defaultMonitor?"explicit resume with current default output":defaultStream?"explicit resume with default microphone":"explicit resume with retained ID");
            video.Phase=2;
            if (page!=null)
            {
                page.Background=Brushes.Lime;
                await Task.Delay(320,token);
                await VerifyDesktop(SKColors.Lime);
                CheckPaused();
            }
            int reads=Volatile.Read(ref video.Reads);
            Click(Command("pause"));
            await Wait(()=>Recording() && (x11 || Volatile.Read(ref video.Reads)>=reads+3));
            await VerifyDesktop(SKColors.Lime);
            Check(Controller()==bar && HasCommand("pause","暂停") && (pipewire || muteReconnect ? Muted() : !bar.GetVisualDescendants().OfType<Button>()
                .Any(b=>b.IsEffectivelyVisible && b.Classes.Contains("audioWarning"))) && Hash(first!)==digest,
                "lost first clip, controller or selected audio during resume");
            if (muteReconnect)
            {
                Step("selected mic reconnected but still muted");
                await Task.Delay(1550,token);
                Check(Recording() && Muted(),"reconnected microphone enabled without consent");
                Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="开启麦克风"));
                await Wait(()=>Recording() && bar.GetVisualDescendants().OfType<Button>().Any(b=>
                    b.IsEffectivelyEnabled && b.Content as string=="关闭麦克风" && !b.Classes.Contains("audioWarning")));
            }
        }
        bool Muted()=>bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible && b.IsEffectivelyEnabled &&
            b.Content as string=="开启麦克风" && b.Classes.Contains("audioWarning") && ToolTip.GetTip(b) as string=="点击开启麦克风。");
        Step("inspect active capture route");
        File.WriteAllText("recording","");
        await Wait(()=>File.Exists("verified"));
        Check(Recording() && (pipewire ? Muted() : bar.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
            (output ? b.Content as string=="系统声音" && !b.IsEffectivelyEnabled :
                b.Content as string=="关闭麦克风" && b.IsEffectivelyEnabled))),"recording lost the named audio route");
        await StopAndExport(2);
        if (loss) { Step("done"); return; }
        Step("new recording must return to defaults");
        run=Open();
        await Wait(()=>Visible<RecordingOptions>()?.ClientSize.Width>0);
        await Task.Delay(200,token);
        var old=dialog;
        dialog=Visible<RecordingOptions>()!;
        var next=Field<ComboBox>("microphoneDevice");
        Check(old!=dialog && dialog.Source==0 && !next.IsEffectivelyEnabled && next.SelectedIndex==0 &&
            next.SelectedItem?.ToString()=="默认麦克风" && next.ItemCount==3 && Empty(),
            $"selection leaked across takes {dialog.Source} {next.SelectedIndex}/{next.ItemCount} {next.SelectedItem}");
        Step("cancel new recording");
        Click(Field<Button>("cancel"));
        Check(await run.WaitAsync(token)==null && Empty(),"cancel started another take");
        Step("done");
    }
}
