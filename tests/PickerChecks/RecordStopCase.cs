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

public partial class SaveWindow
{
    // Linux's Pulse tools belong to the desktop. The recording dialog
    // offers a rescan after they return, not an application ZIP repair.
    internal async Task CheckPulseRefresh(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string operation=Env("FLYPIN_CHECK_INCREMENT") ?? "";
        bool portal=DesktopCapture.UsesPortal, missingControl=operation=="capture-missing-pactl";
        string missing=missingControl ? "pactl" : "pacat", keep=missingControl ? "pacat" : "pactl";
        var desktop=ProfileTestDesktop.RequireProfileDesktop();
        if (!OperatingSystem.IsLinux() || Env("RID")!="linux-x64" || Env("RUNNER_OS")!="Linux" ||
            operation is not ("capture-missing-pactl" or "capture-missing-pacat") ||
            desktop!=(portal ? "wayland" : "x11") || portal && !HasWaylandWindow ||
            Env("GITHUB_WORKSPACE") is not { Length:>0 } workspace ||
            Root!=Path.Combine(workspace,"artifacts","parity",desktop,operation) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || TestRecordDialog || !RecordingToolbar.Available ||
            RecordingHost.Fixture || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Isolated Linux recording options required");
        if (!portal) RequirePinXvfb();
        string session=Path.Combine(Path.GetDirectoryName(Root)!,missingControl ? "pa4" : "pa5");
        if (Env("PULSE_SERVER")!="unix:"+Path.Combine(session,"native") ||
            Env("PULSE_RUNTIME_PATH")!=session || Env("PULSE_STATE_PATH")!=session ||
            Env("PULSE_COOKIE")!=Path.Combine(session,"cookie") || Env("PULSE_SOURCE")!=null ||
            Env("PULSE_SINK")!=null || !(portal ? RecordingHost.PortalAudio : RecordingHost.LocalAudio))
            throw new IOException("Expected private Pulse socket and profile");
        string original=Env("PATH") ?? throw new IOException("No process path");
        if (RecordingHost.AudioToolPath(missing)==null || RecordingHost.AudioToolPath(keep) is not { } present)
            throw new IOException("Both Pulse utilities must be installed before the test");
        string output=Directory.CreateDirectory(Path.Combine(Root,"录屏 输出")).FullName;
        string temp=Portable.Workspace("temp");
        string only=Directory.CreateDirectory(Path.Combine(Root,"tools")).FullName;
        string link=Path.Combine(only,keep);
        var area=portal ? new PixelRect(0,0,960,540) : new PixelRect(0,0,1600,1000);
        if (!portal && DesktopCapture.Displays(Screens,false).Areas.Single()!=area)
            throw new IOException("Unexpected Xvfb geometry");
        using var first=portal ? StopCast.Frame(0) : new SKBitmap(area.Width,area.Height);
        if (!portal) first.Erase(SKColors.Teal);
        await using var cast=portal ? new StopCast() : null;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token=timeout.Token;
        bool Unstarted()=>!editingVideo && !capturing && (cast==null || cast.Reads==0) &&
            !Directory.EnumerateFileSystemEntries(output).Any() && !Directory.EnumerateDirectories(temp,".FlyPin-*").Any();
        static void Press(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width<=0)
                throw new IOException("Unavailable recording button "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        // The product's private device records expose a stable Id even when
        // both virtual sinks have the same localized display label.
        static string? Id(object? item)=>item?.GetType().GetProperty("Id")?.GetValue(item) as string;
        static int Index(ComboBox box,string id)=>Enumerable.Range(1,box.ItemCount-1).Single(i=>Id(box.Items[i])==id);
        string label="F09-06 "+desktop+" missing "+missing;
        Show();
        try
        {
            Task<string?> running;
            RecordingOptions options;
            File.CreateSymbolicLink(link,present);
            try
            {
                Environment.SetEnvironmentVariable("PATH",only);
                if (RecordingHost.AudioToolPath(missing)!=null || RecordingHost.AudioToolPath(keep)!=link)
                    throw new IOException("Unable to isolate a single missing Pulse utility");
                running=RecordingToolbar.Run(this,area,new(40,40,320,180),1,output,cast,first,false);
                options=await ChooseRecordingFixture(app,running,0,0,0,token);
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH",original);
                File.Delete(link);
            }
            T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var system=Field<CheckBox>("systemAudio");
            var mic=Field<CheckBox>("microphone");
            var sink=Field<ComboBox>("systemAudioDevice");
            var sourceBox=Field<ComboBox>("microphoneDevice");
            var notice=Field<TextBlock>("deviceNotice");
            var refresh=Field<Button>("refreshDevices");
            var start=Field<Button>("start");
            await InkUndoCase.Until(()=>notice.Bounds.Width>0 && refresh.Bounds.Width>0,label+" layout",token);
            Check(notice.IsEffectivelyVisible && notice.Text=="缺少 "+missing &&
                refresh.IsEffectivelyVisible && refresh.IsEffectivelyEnabled && refresh.Content as string=="刷新设备" &&
                !Field<Button>("repairDevices").IsVisible && !mic.IsEnabled && system.IsEnabled==!missingControl &&
                !sourceBox.IsEnabled && !sink.IsEnabled && options.Source==0 && start.IsEffectivelyEnabled &&
                !running.IsCompleted && Unstarted(),label+" visible "+notice.Text+
                $", silent allowed, system enabled={system.IsEnabled}, microphone disabled, refresh available");
            if (!missingControl)
            {
                system.IsChecked=true;
                sink.SelectedIndex=Index(sink,"flypin_test");
                Check(options.Source==1 && sink.IsEnabled && !sourceBox.IsEnabled && start.IsEffectivelyEnabled,
                    label+" system-only selection remains available");
            }
            if (Env("PATH")!=original || RecordingHost.AudioToolPath(missing)==null)
                throw new IOException("Original process search path not restored");
            Press(refresh);
            while (!refresh.IsEnabled && options.IsVisible && !running.IsCompleted) await Task.Delay(25,token);
            Check(app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible)==options &&
                notice.Text?.Contains("同时勾选可混录两路声音")==true && system.IsEnabled && mic.IsEnabled &&
                sink.ItemCount==3 && sourceBox.ItemCount==2 &&
                (missingControl ? options.Source==0 : options.Source==1 && Id(sink.SelectedItem)=="flypin_test") &&
                !running.IsCompleted && Unstarted(),
                label+$" same dialog refresh: {notice.Text}, outputs={sink.ItemCount-1}, microphones={sourceBox.ItemCount-1}");
            system.IsChecked=mic.IsChecked=true;
            sink.SelectedIndex=Index(sink,"flypin_test");
            sourceBox.SelectedIndex=Index(sourceBox,"flypin_capture");
            Check(options.Source==3 && sink.IsEffectivelyEnabled && sourceBox.IsEffectivelyEnabled &&
                Id(sink.SelectedItem)=="flypin_test" && Id(sourceBox.SelectedItem)=="flypin_capture" &&
                options.Camera==null && start.IsEffectivelyEnabled && !running.IsCompleted && Unstarted(),
                label+" both named endpoints selectable, no automatic recording");
            Press(Field<Button>("cancel"));
            Check(await running.WaitAsync(token)==null && !options.IsVisible && Unstarted(),
                label+" cancelled with no session or output");
        }
        finally
        {
            foreach (var dialog in app.Windows.OfType<RecordingOptions>().Where(w=>w.IsVisible).ToArray()) dialog.Close(false);
            Hide();
        }
    }

    // Only the pixels are synthetic. Use the production recorder, including
    // its pause protocol, encoder, session lease and transition to editing.
    internal async Task CheckRecordStop(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        bool mac=OperatingSystem.IsMacOS();
        string? rid=Env("RID");
        if (Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("FLYPIN_CHECK_INCREMENT")!="record-stop" || Env("GITHUB_WORKSPACE") is not { Length:>0 } workspace ||
            (mac ? rid is not ("osx-x64" or "osx-arm64") :
                rid!="linux-x64" || !DesktopCapture.UsesPortal || Env("WAYLAND_DISPLAY")!="flypin-check" ||
                Env("DISPLAY")!=null || RecordingHost.PortalAudio) ||
            Root!=Path.Combine(workspace,"artifacts","parity",mac?rid!:"wayland","record-stop") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || editingVideo || capturing || IsVisible || canReactivate ||
            registered.Count!=0 || tray!=null || source!=null || TestRecordDialog ||
            RecordingDestination.TestClipPicker!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("An isolated Mac or Weston record-stop job is required");
        string temp=Portable.Workspace("temp");
        string recorder=Path.Combine(AppContext.BaseDirectory,"env","recorder");
        string capture=Path.Combine(recorder,"FlyPin.Capture");
        string tool=Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg");
        if (temp!=Path.Combine(Root,"env","temp") || Directory.EnumerateFileSystemEntries(temp).Any() ||
            !RecordingToolbar.Available || RecordingHost.Fixture || Path.Exists(Path.Combine(recorder,"FlyPin.Camera")) ||
            Path.Exists(Path.Combine(recorder,"FlyPin.Microphone")) || (mac ?
                new FileInfo(capture).LinkTarget!=null || !File.ReadAllBytes(capture).SequenceEqual(
                    File.ReadAllBytes(Path.Combine(workspace,"tests","PickerChecks","record_stop_frames.py"))) :
                Path.Exists(capture)))
            throw new IOException("Expected a fresh session and only the synthetic frame source");

        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        string output=Directory.CreateDirectory(Path.Combine(Root,"录屏 输出")).FullName;
        int picked=0,writes=0;
        using var monitor=new FileSystemWatcher(output);
        monitor.Created+=(_,_)=>Interlocked.Increment(ref writes);
        monitor.Renamed+=(_,_)=>Interlocked.Increment(ref writes);
        monitor.Error+=(_,_)=>Interlocked.Increment(ref writes);
        monitor.EnableRaisingEvents=true;
        bool Empty()=>picked==0 && Volatile.Read(ref writes)==0 && !Directory.EnumerateFileSystemEntries(output).Any();
        static void Press(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible)
                throw new IOException("Unavailable recording control "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Show();
        try
        {
            RecordingDestination.TestClipPicker=(_,_,_,_)=>{ ++picked; return (null,0); };
            await using var cast=mac ? null : new StopCast();
            using var first=StopCast.Frame(0);
            var running=RecordingToolbar.Run(this,new(0,0,960,540),new(40,40,320,180),1,output,cast,first,false);
            async Task Wait(Func<bool> ready,string stage)
            {
                while (!ready() && !running.IsCompleted) await Task.Delay(30,token);
                if (running.IsCompleted) { await running; throw new IOException("Recorder ended before "+stage); }
            }
            var options=await ChooseRecordingFixture(app,running,0,0,0,token);
            Check(!options.Clicks && options.Source==0 && options.Camera==null && options.FastPath==null &&
                options.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="quick").IsChecked!=true,
                "F09-16 ordinary silent recording selected, no camera, input cues or quick export");
            Press(options.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="start"));
            Window? Bar()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin · 录屏");
            Button? Stop()=>Bar()?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>
                b.Name=="stop" && b.Content as string=="停止并剪辑" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            await Wait(()=>Stop()!=null && Bar()!.GetVisualDescendants().OfType<TextBlock>()
                .Single(t=>t.Name=="recordingStatus").Text?.StartsWith("录制中")==true,"recording");
            await Task.Delay(1100,token);
            await Snap(Bar()!,"record-stop-toolbar");
            var session=Directory.GetDirectories(temp,".FlyPin-*").Single();
            string At(string name)=>Path.Combine(session,name);
            Check(Empty() && !editingVideo && Directory.GetFiles(session,"pending-*.part.mkv").Length==1 &&
                !Directory.EnumerateFiles(session,"clip-*.mkv").Any() && (cast==null || cast.Reads>1),
                "F09-16 recording in progress with one pending segment and no published file");
            Press(Stop()!);
            VideoExportDialog? Editor()=>app.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible);
            await Wait(()=>Editor()!=null,"session editor");
            var editor=Editor()!;
            try
            {
                await editor.ClipReady(token);
                string clip=Directory.GetFiles(session,"clip-*.mkv").Single();
                int frames=int.Parse(Path.GetFileNameWithoutExtension(clip).Split('-')[2]);
                Check(Empty() && editingVideo && Bar()==null && frames>=10 &&
                    !Directory.EnumerateFiles(session,"*.part.mkv").Any() && File.Exists(At("session.lock")) &&
                    File.ReadAllText(At("size.txt"))=="320x180" && File.ReadAllText(At("format.txt"))=="ffv1-12-silent",
                    $"F09-16 stop opened the editor with {frames} sealed frames, no save picker or output");
                await editor.CheckStoppedPreview(output,frames,token);
                await Snap(editor,"record-stop-editor");

                // Use a real playable external MP4 outside the selected directory.
                string external=Path.Combine(Root,"外部影片.mp4");
                var info=new ProcessStartInfo(tool) { UseShellExecute=false,RedirectStandardError=true,
                    ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file","-i",clip,
                        "-an","-c:v","libx264","-pix_fmt","yuv420p",external} };
                info.Environment.Remove("FFREPORT");
                if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot prepare external MP4");
                var original=File.ReadAllBytes(external);
                await EditVideoAsync(external).WaitAsync(token);
                Check(original.Length>0 && Editor()==editor && editingVideo && !running.IsCompleted &&
                    File.Exists(clip) && Empty(),"F09-19 external video did not replace the stopped recording");
                await editor.CheckDiscardRoute(token);
                var result=await running.WaitAsync(token);
                Check(result==null && !editingVideo && !editor.IsVisible && editor.Discarded && editor.LastExport==null &&
                    !Directory.Exists(session) && Empty() && original.SequenceEqual(File.ReadAllBytes(external)),
                    "F09-16 F09-19 confirmed discard released the session, no output, external file unchanged");
            }
            finally { editor.CloseClipFixture(); }
        }
        finally { RecordingDestination.TestClipPicker=null; Hide(); }
    }

    private sealed partial class VideoExportDialog
    {
        internal async Task CheckStoppedPreview(string folder,int frames,CancellationToken token)
        {
            Check(draft!=null && draft.Folder==folder && draft.Frames==frames && IsSessionOnly(draft) &&
                preview.IsEffectivelyVisible && export.IsEffectivelyEnabled && export.IsEffectivelyVisible,
                "F09-19 classic session editor bound to the sealed frames and requested folder");
            await ClipPixels(37,"F09-19 synthetic source marker",token);
        }
    }

    // WindowRecording crops this synthetic BGRA surface and streams it to
    // the worker using its normal Unix socket. No portal request is made.
    private sealed class StopCast : IRecordingCast
    {
        private int reads;
        internal volatile int Marker=37;
        internal int Reads=>Volatile.Read(ref reads);
        public CastMonitor? Monitor=>null;
        public bool HideRecordingControls=>false;
        public CancellationToken Revoked=>CancellationToken.None;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult<SKBitmap?>(Frame(Interlocked.Increment(ref reads),Marker));
        }
        internal static SKBitmap Frame(int n,int marker=37)
        {
            var image=new SKBitmap(960,540,SKColorType.Bgra8888,SKAlphaType.Opaque);
            image.Erase(SKColors.Teal);
            using var canvas=new SKCanvas(image);
            using var paint=new SKPaint();
            for (int bit=0;bit<=6;bit++)
            {
                byte level=((bit==6?n:marker>>bit)&1)==0 ? (byte)24 : (byte)232;
                paint.Color=new SKColor(level,level,level);
                if (bit==6) canvas.DrawRect(40,212,320,8,paint);
                else canvas.DrawRect(40+(320*bit+5)/6,40,(320*(bit+1)+5)/6-(320*bit+5)/6,172,paint);
            }
            return image;
        }
    }
}
#endif
