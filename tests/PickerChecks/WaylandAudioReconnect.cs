using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

// An isolated application entry point. The device query, dialog, recording
// controls, microphone capture and export are all normal production code.
internal sealed class WaylandAudioReconnect : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || args.Length!=0 || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-audio-") ||
            home!=Env("XDG_RUNTIME_DIR") || Env("PULSE_SERVER")!="unix:"+home+"/pulse/native" ||
            Env("WAYLAND_DISPLAY")!="flypin-audio" || Env("DISPLAY")!=null ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Directory.GetCurrentDirectory()!=Path.Combine(home,"FlyPin") || RecordingHost.Fixture ||
            !RecordingHost.PortalAudio || !DesktopCapture.UsesPortal || Directory.Exists("env/data")) return 2;
        return AppBuilder.Configure<WaylandAudioReconnect>().UsePlatformDetect().UseWayland()
            .StartWithClassicDesktopLifetime([]);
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
                await owner.CheckAudioReconnect(app,timeout.Token);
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
        public CastMonitor? Monitor=>null;
        public bool HideRecordingControls=>false;
        public CancellationToken Revoked=>CancellationToken.None;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        internal static SKBitmap Frame()
        {
            var image=new SKBitmap(400,240,SKColorType.Bgra8888,SKAlphaType.Opaque);
            image.Erase(SKColors.Lime);
            return image;
        }
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Reads);
            return Task.FromResult<SKBitmap?>(Frame());
        }
    }

    internal async Task CheckAudioReconnect(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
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
        Step("Wayland profile");
        var folder=Directory.GetCurrentDirectory();
        Check(HasWaylandWindow && !IsVisible && !capturing && tray==null &&
            Portable.Data==Path.Combine(folder,"env","data") && !Directory.EnumerateFileSystemEntries(Portable.Data).Any(),
            "expected an empty isolated profile");
        var movie=Path.Combine(folder,"named.mp4");
        var temp=Portable.Workspace("temp");
        await using var video=new ReconnectVideo();
        async Task<string?> Open()
        {
            // The recorder consumes the initial image when capturing starts.
            // Every separate invocation must supply its own fresh frame.
            using var image=ReconnectVideo.Frame();
            return await RecordingToolbar.Run(this,new(0,0,400,240),new(32,32,320,128),1,folder,video,image,false);
        }
        T? Visible<T>() where T:Window=>app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
        Window? Controller()=>app.Windows.SingleOrDefault(w=>w.Title=="FlyPin · 录屏" && w.IsVisible);
        bool Empty()=>Controller()==null && !Directory.EnumerateDirectories(temp,".FlyPin-*").Any();
        Step("enumerate two microphones");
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
        var mic=Field<CheckBox>("microphone");
        var devices=Field<ComboBox>("microphoneDevice");
        var hint=Field<TextBlock>("deviceNotice");
        var start=Field<Button>("start");
        var refresh=Field<Button>("refreshDevices");
        string Labels()=>string.Join("|",devices.Items.Select(d=>d?.ToString()));
        string State()=>$"{Labels()} index={devices.SelectedIndex} source={dialog.Source} notice={hint.Text}";
        void Idle()
        {
            Check(Visible<RecordingOptions>()==dialog && !run.IsCompleted && Empty() && video.Reads==0 &&
                mic.IsChecked==true && dialog.Source==2 && devices.IsEffectivelyEnabled &&
                Field<ComboBox>("systemAudioDevice").SelectedIndex==0 && dialog.Audio==new RecordingAudioSelection(),
                "unexpected activity before confirmation "+State());
        }
        Check(dialog.Source==0 && mic.IsEffectivelyEnabled && mic.IsEffectivelyVisible && !devices.IsEffectivelyEnabled &&
            devices.SelectedIndex==0 && Labels()=="默认麦克风|FlyPin-M800|FlyPin-Z1200",State());
        mic.IsChecked=true;
        devices.SelectedIndex=2;
        Idle();
        Check(devices.SelectedItem?.ToString()=="FlyPin-Z1200" && start.IsEffectivelyEnabled,State());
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
        Step("explicit Start with reconnected microphone");
        Click(start);
        await Wait(()=>Controller()!=null);
        Check(!dialog.IsVisible && dialog.Audio==new RecordingAudioSelection(null,"flypin_selected"),"wrong named ID");
        var bar=Controller()!;
        bool Recording()=>bar.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="recordingStatus" &&
            t.Text?.Replace(" ","").StartsWith("录制中")==true);
        await Wait(()=>Recording() && video.Reads>=3);
        Step("inspect active capture route");
        File.WriteAllText("recording","");
        await Wait(()=>File.Exists("verified"));
        Check(Recording() && bar.GetVisualDescendants().OfType<Button>().Any(b=>
            b.Content as string=="关闭麦克风" && b.IsEffectivelyEnabled),"recording lost the named microphone");
        Step("stop and export");
        Click(bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="stop"));
        await Wait(()=>Visible<VideoExportDialog>()!=null);
        await Task.Delay(420,token);
        await Visible<VideoExportDialog>()!.Export(movie);
        Check(await run.WaitAsync(token)==movie && File.Exists(movie) && Empty(),"export or cleanup");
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
