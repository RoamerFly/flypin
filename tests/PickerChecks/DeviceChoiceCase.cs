#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Stop at the result of the real options dialog. Except for the explicit
    // private Windows inventory route below, both enumerators are
    // in-memory except the missing helper and invalid private directory probes.
    // The offline audio case uses only --audio-devices with no available
    // backend. No capture, device enumeration or repair job is started.
    internal async Task CheckDeviceChoice(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || registered.Count!=0 || tray!=null || canReactivate || IsVisible ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Device choices require the detached test profile");
        string[] all=OperatingSystem.IsWindows() ? ["menu","reload","pending","missing","repaired"]
            : ["menu","reload","pending","missing"];
        var list=Environment.GetEnvironmentVariable("FLYPIN_DEVICE_CHOICE")?.Split(',') ?? all;
        if (list is ["windows-inventory"])
        {
            await CheckWindowsInventory();
            return;
        }
        if (list.Except(all).Any(s=>s is not ("startup-retry" or "endpoint-retry" or "camera-start-retry" or "narrow-label" or "stable-label" or "renamed-label" or "audio-label" or "removed-scan-failed" or "linux-scan-failed" or "linux-audio-offline") &&
            !(s=="linux-camera-id" && OperatingSystem.IsLinux()) &&
            (s is not ("partial-dshow" or "scan-failed" or "compact-repaired") || !OperatingSystem.IsWindows())) || list.Distinct().Count()!=list.Length)
            throw new ArgumentException("Unknown or duplicate device-choice case");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(13));
        Task Wait(Func<bool> ready,string stage)=>InkUndoCase.Until(ready,stage,stop.Token);

        foreach (string route in list)
        {
            if (route is "repaired" or "compact-repaired")
            {
                await CheckRepairedDevices(app,stop.Token,route=="compact-repaired");
                continue;
            }
            const string longName="USB Microphone - Recording Interface 0123456789 - 录制麦克风";
            const string audioRetry="录音设备读取失败，请刷新。", videoRetry="摄像头读取失败，请重试。";
            RecordingAudioDevice[] devices=[
                new("out-a","扬声器",true),new("out-b","扬声器",true),
                new("mic-a",longName,false),new("mic-b",longName,false)
            ];
            var cameras=new Dictionary<string,string> { ["cam-a"]="视频设备", ["cam-b"]="视频设备" };
            var delayed=new TaskCompletionSource<Dictionary<string,string>>();
            int audioReads=0, videoReads=0;
            bool audioFailed=false, videoFailed=false;
            string? cameraFailure=null;
            string? mockDev=null;
            Task<RecordingAudioDevice[]> ReadAudio()
            {
                audioReads++;
                if (route=="linux-audio-offline" && audioFailed) return RecordingAudioPicker.Query();
                return audioFailed ? Task.FromException<RecordingAudioDevice[]>(new IOException(audioRetry))
                    : Task.FromResult(devices);
            }
            Task<Dictionary<string,string>> ReadVideo()
            {
                videoReads++;
                if (cameraFailure!=null) return Task.FromException<Dictionary<string,string>>(new IOException(cameraFailure));
                if (route=="pending") return delayed.Task;
                if (route=="linux-camera-id" && videoFailed)
                {
                    var root=mockDev ?? throw new IOException("Missing private video directory");
                    var ids=CameraDevices.LinuxChoices(Path.Combine(root,"v4l","by-id"),root);
                    return Task.FromResult(ids.ToDictionary(id=>id,id=>id));
                }
                if (route=="linux-scan-failed" && videoFailed)
                {
                    // Exercise the Linux enumerator against a file instead
                    // of a directory. Do not enumerate the host's devices.
                    var ids=CameraDevices.LinuxList(Path.Combine(Root,"not-a-camera-directory"));
                    return Task.FromResult(ids.ToDictionary(id=>id,id=>id));
                }
                if (route=="partial-dshow" && videoFailed)
                    return Task.FromResult(CameraDevices.ParseDevices("""
                        [dshow @ 001] "视频设备" (video)
                        [dshow @ 001]   Alternative name "@device_pnp_a"
                        [dshow @ 001] "视频设备" (video)
                        """));
                if (route=="scan-failed" && videoFailed)
                    return CameraDevices.WindowsList(Path.Combine(Root,"missing-"+Guid.NewGuid().ToString("N"),"ffmpeg.exe"));
                return videoFailed ? Task.FromException<Dictionary<string,string>>(new IOException(videoRetry))
                    : Task.FromResult(new Dictionary<string,string>(cameras));
            }

            RecordingOptions NewOptions()=>new(new(true,null,null,null,route=="missing"?"camera-module":null,null),
                new(20,30,640,360),Root,false,true,route=="startup-retry",true,true,null,devices,ReadAudio,ReadVideo);
            var options=NewOptions();
            var modal=ShowCapturableDialog<bool>(options,this);
            try
            {
                await Wait(()=>options.IsVisible && options.ClientSize.Width>320,route+" dialog");
                options.UpdateLayout();
                T Field<T>(string name) where T:Control =>
                    options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                void Click(string name)
                {
                    var button=Field<Button>(name);
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                        throw new IOException(route+" button unavailable "+name);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                var speaker=Field<CheckBox>("systemAudio");
                var mic=Field<CheckBox>("microphone");
                var output=Field<ComboBox>("systemAudioDevice");
                var input=Field<ComboBox>("microphoneDevice");
                var camera=Field<ComboBox>("cameraDevice");
                var corner=Field<ComboBox>("cameraCorner");
                var notice=Field<TextBlock>("deviceNotice");
                var start=Field<Button>("start");
                var refresh=Field<Button>("refreshDevices");
                var load=Field<Button>("loadCameras");
                bool shared=OperatingSystem.IsMacOS();
                string? expectedOutput=shared?null:"out-b";
                void Press(ComboBox box,Key key,KeyModifiers modifiers=0)
                {
                    var args=new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=key, KeyModifiers=modifiers };
                    box.RaiseEvent(args);
                    if (!args.Handled || !options.IsVisible || modal.IsCompleted)
                        throw new IOException($"{box.Name} did not consume {modifiers} {key} inside the dialog");
                }
                async Task Open(ComboBox box,Key key,KeyModifiers modifiers=0)
                {
                    box.Focus();
                    Press(box,key,modifiers);
                    await Wait(()=>box.IsDropDownOpen && box.ContainerFromIndex(box.SelectedIndex) is
                        { IsEffectivelyVisible:true,Bounds.Width:>0 },$"{box.Name} popup {key}");
                }
                async Task Close(ComboBox box,Key key,int selected)
                {
                    Press(box,key);
                    await Wait(()=>!box.IsDropDownOpen && box.SelectedIndex==selected,
                        $"{box.Name} close expected index {selected}, got {box.SelectedIndex}");
                }
                async Task LoadVideo()
                {
                    Click("loadCameras");
                    await Wait(()=>camera.IsDropDownOpen && camera.ContainerFromIndex(2)?.IsEffectivelyVisible==true,
                        "automatically open camera choices");
                    Press(camera,Key.Down);
                    Press(camera,Key.Down);
                    await Close(camera,Key.Enter,2);
                    if (options.Camera!="cam-b" || !corner.IsEnabled)
                        throw new IOException("Second camera not linked to its position picker");
                }
                switch (route)
                {
                    case "camera-start-retry":
                    {
                        await LoadVideo();
                        corner.SelectedIndex=2;
                        mic.IsChecked=true;
                        input.SelectedIndex=2;
                        var normal=notice.Text;
                        bool Ready()=>options.IsVisible && !modal.IsCompleted && start.IsEffectivelyEnabled &&
                            options.Camera=="cam-b" && corner.IsEnabled && options.Corner==2 && input.SelectedIndex==2;
                        bool Shows(string? value)=>notice.Text==value && ToolTip.GetTip(notice) as string==value;
                        audioFailed=true;
                        Click("start");
                        await Wait(()=>audioReads==1 && Ready(),"audio preflight failed before video");
                        camera.SelectedIndex=1;
                        camera.SelectedIndex=2;
                        Check(Ready() && Shows(audioRetry) && videoReads==1,
                            "F09-07 a camera change retains the named audio preflight failure");
                        audioFailed=false;
                        foreach (var warning in new[]{"摄像头访问被拒绝，请在系统设置中允许后刷新设备。","系统限制了摄像头访问，可关闭摄像头继续录屏。"})
                        {
                            cameraFailure=warning;
                            int before=videoReads;
                            Click("start");
                            await Wait(()=>videoReads==before+1 && Ready(),"video preflight returned");
                            speaker.IsChecked=true;
                            speaker.IsChecked=false;
                            Check(Ready() && Shows(warning),
                                "F09-08 latest preflight warning retained after audio changes: "+warning);
                        }
                        cameraFailure=null;
                        Click("refreshDevices");
                        await Wait(()=>videoReads==4 && refresh.IsEffectivelyEnabled,"camera reconnected");
                        Check(Ready() && Shows(normal),"F09-08 refresh clears warnings and retains the camera ID and corner");
                        cameraFailure=videoRetry;
                        Click("start");
                        await Wait(()=>videoReads==5 && Ready(),"final camera preflight failed");
                        camera.SelectedIndex=0;
                        Check(options.Camera==null && !corner.IsEnabled && start.IsEffectivelyEnabled,
                            "F09-08 disabling camera after failure permits recording");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && videoReads==5 && options.Camera==null &&
                            options.Audio.Mic=="mic-b","F09-08 no more camera queries when accepting audio without camera");
                        break;
                    }
                    case "endpoint-retry":
                    {
                        speaker.IsChecked=mic.IsChecked=true;
                        var normal=notice.Text;
                        RecordingOptions.AudioFailure Reject(string reason)
                        {
                            var failure=RecordingOptions.AudioFailure.AtStart(reason,options.Source)
                                ?? throw new IOException("Unexpected audio failure code");
                            options.ReportAudioFailure(failure);
                            return failure;
                        }
                        bool Shows(RecordingOptions.AudioFailure failure)=>notice.Text==failure.Label &&
                            ToolTip.GetTip(notice) as string==failure.Help;
                        bool Clear()=>notice.Text==normal && ToolTip.GetTip(notice) as string==normal &&
                            start.IsEffectivelyEnabled && options.Source==3;
                        var failed=Reject("NO_MICROPHONE");
                        if (!shared) output.SelectedIndex=1;
                        else { speaker.IsChecked=false; speaker.IsChecked=true; }
                        Check(Shows(failed),"F09-07 changing the output retains the microphone warning");
                        await Open(input,Key.Enter);
                        Press(input,Key.Down);
                        await Close(input,Key.Escape,0);
                        Check(Shows(failed),"F09-07 cancelling the endpoint menu retains the warning");
                        await Open(input,Key.Enter);
                        Press(input,Key.Down);
                        await Close(input,Key.Enter,1);
                        Check(Clear(),"F09-07 committing a named microphone clears the default microphone warning and help");
                        failed=Reject("NO_MICROPHONE");
                        Click("refreshDevices");
                        await Wait(()=>refresh.IsEffectivelyEnabled && audioReads==1,"refresh selected endpoint");
                        Check(Shows(failed) && input.SelectedIndex==1,"F09-07 same ID after refresh retains the warning");
                        input.SelectedIndex=2;
                        Check(Clear(),"F09-07 another same-name microphone ID clears the previous failure");
                        if (!shared)
                        {
                            failed=Reject("NO_MONITOR");
                            input.SelectedIndex=1;
                            Check(Shows(failed),"F09-07 changing the microphone retains the output warning");
                            output.SelectedIndex=2;
                            Check(Clear(),"F09-07 a new output ID clears the output failure");
                        }
                        if (OperatingSystem.IsWindows())
                        {
                            Reject("NO_WINDOWS_AUDIO");
                            input.SelectedIndex=0;
                            Check(Clear(),"F09-07 changing the mix clears the previous Windows route failure");
                        }
                        failed=Reject("MIC_ACCESS_DENIED");
                        input.SelectedIndex=input.SelectedIndex==2 ? 1 : 2;
                        Check(Shows(failed),"F09-07 changing microphone keeps permission denial");
                        failed=Reject("NO_AUDIO_SERVICE");
                        input.SelectedIndex=0;
                        Check(Shows(failed),"F09-07 changing microphone keeps audio service failure");
                        Click("cancel");
                        if (await modal.WaitAsync(stop.Token)) throw new IOException("Cancelled retry accepted");
                        break;
                    }
                    case "startup-retry":
                    {
                        speaker.IsChecked=mic.IsChecked=true;
                        if (!shared) output.SelectedIndex=2;
                        input.SelectedIndex=2;
                        await LoadVideo();
                        corner.SelectedIndex=3;
                        Field<CheckBox>("inputCues").IsChecked=Field<CheckBox>("quick").IsChecked=true;
                        string oldPath=Path.Combine(Root,"initial.mp4"),newPath=Path.Combine(Root,"retry.mp4");
                        options.ChooseQuickPath=()=>Task.FromResult<string?>(oldPath);
                        Click("start");
                        if (!await modal.WaitAsync(stop.Token) || options.FastPath!=oldPath)
                            throw new IOException("First options were not accepted");
                        var previous=options;
                        var original=devices;
                        devices=devices.Where(d=>d.Id!="mic-b").ToArray();
                        options=NewOptions();
                        await options.RestoreAfterDeviceLoss(previous,devices);
                        int prompts=0;
                        options.ChooseQuickPath=()=>{ prompts++; return Task.FromResult<string?>(newPath); };
                        modal=ShowCapturableDialog<bool>(options,this);
                        await Wait(()=>options.IsVisible && options.ClientSize.Width>320,"startup device retry");
                        options.UpdateLayout();
                        Check(options.Source==3 && options.Camera=="cam-b" && options.Corner==3 && options.Clicks &&
                            Field<CheckBox>("quick").IsChecked==true && options.FastPath==null && prompts==0 &&
                            !Field<Button>("start").IsEnabled && Field<TextBlock>("deviceNotice").Text!.Contains("麦克风"),
                            "F09-07/08 startup retry retains mix, PiP, corner and cues, missing named mic blocks quick save");
                        devices=original;
                        Click("refreshDevices");
                        await Wait(()=>Field<Button>("start").IsEffectivelyEnabled,"named mic restored");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Audio.Output==expectedOutput &&
                            options.Audio.Mic=="mic-b" && options.Camera=="cam-b" && options.Corner==3 &&
                            prompts==1 && options.FastPath==newPath && !File.Exists(oldPath) && !File.Exists(newPath),
                            "F09-07/08 original device IDs recovered, explicit new quick destination, no output written");
                        break;
                    }
                    case "audio-label":
                    {
                        using var mouse=new Pointer(419,PointerType.Mouse,true);
                        foreach (var toggle in new[] { speaker,mic })
                        {
                            var label=Field<TextBlock>(toggle.Name+"Label");
                            var root=label.GetPresentationSource()?.RootVisual ?? throw new IOException("Audio label not attached");
                            Point At(double x)=>label.TranslatePoint(new Point(x,label.Bounds.Height/2),root)!.Value;
                            var inside=At(label.Bounds.Width/2);
                            var outside=At(label.Bounds.Width+5);
                            int changes=0;
                            toggle.IsCheckedChanged+=(_,_)=>changes++;
                            void Down()
                            {
                                int before=changes;
                                label.RaiseEvent(new PointerPressedEventArgs(label,mouse,root,inside,1,
                                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                                Check(mouse.Captured==label && changes==before,"F09-07 "+toggle.Name+" label down unchanged");
                            }
                            void Up(Point at)=>label.RaiseEvent(new PointerReleasedEventArgs(label,mouse,root,at,3,
                                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                            Down();
                            label.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,label,mouse,root,outside,2,
                                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                            Up(outside);
                            Check(mouse.Captured==null && changes==0 && options.Source==0,
                                "F09-07 "+toggle.Name+" drag outside cancels");
                            Down();
                            mouse.Capture(null);
                            Up(inside);
                            Check(changes==0 && options.Source==0,"F09-07 "+toggle.Name+" lost capture cancels");
                            Down();
                            Up(inside);
                            Check(changes==1 && options.Source==(toggle==speaker ? 1 : 2) &&
                                output.IsEnabled==(toggle==speaker && !shared) && input.IsEnabled==(toggle==mic),
                                "F09-07 "+toggle.Name+" release enables only selected source");
                            Down();
                            Up(inside);
                            Check(changes==2 && options.Source==0 && !output.IsEnabled && !input.IsEnabled,
                                "F09-07 "+toggle.Name+" second click switches off");
                        }
                        Click("cancel");
                        if (await modal.WaitAsync(stop.Token)) throw new IOException("Audio label cancellation accepted");
                        break;
                    }
                    case "linux-camera-id":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        mockDev=Directory.CreateDirectory(Path.Combine(Root,"mock-dev-"+Guid.NewGuid().ToString("N"))).FullName;
                        File.WriteAllText(Path.Combine(mockDev,"video0"),"private fixture");
                        speaker.IsChecked=mic.IsChecked=false;
                        void CheckNotice()
                        {
                            options.UpdateLayout();
                            Check(notice.IsEffectivelyVisible && notice.Bounds.Width>0 && notice.Bounds.Height>0 &&
                                notice.Text=="视频设备缺少稳定标识，请重试。" &&
                                notice.TextLayout.TextLines.Any() && !notice.TextLayout.TextLines.Any(l=>l.HasCollapsed),
                                $"F09-08 visible Linux camera notice width={notice.Bounds.Width} text={notice.Text}");
                        }
                        videoFailed=true;
                        Click("loadCameras");
                        await Wait(()=>videoReads==1 && load.IsEffectivelyEnabled,"initial Linux camera probe");
                        CheckNotice();
                        Check(load.IsEffectivelyVisible && load.Content as string=="重新读取摄像头" &&
                            !camera.IsVisible && !corner.IsEnabled && options.Camera==null && start.IsEnabled,
                            "F09-08 private video0 without by-id offers retry and screen only, no default camera");
                        await Snap(options,"camera-no-id");

                        // Recovery uses two same-name in-memory IDs. Never fabricate a /dev symlink.
                        videoFailed=false;
                        Click("refreshDevices");
                        await Wait(()=>camera.IsEffectivelyVisible && camera.ItemCount==3,"stable camera IDs restored");
                        Check(camera.SelectedIndex==0 && options.Camera==null && !corner.IsEnabled &&
                            !notice.Text!.Contains("稳定标识"),"F09-08 refresh does not auto-select a camera");
                        await Open(camera,Key.Enter);
                        Press(camera,Key.Down);
                        Press(camera,Key.Down);
                        await Close(camera,Key.Enter,2);
                        corner.SelectedIndex=2;
                        Check(options.Camera=="cam-b" && corner.IsEnabled && start.IsEnabled,
                            "F09-08 selected second same-name camera");

                        // Lose the by-id entry only when Start repeats its preflight.
                        videoFailed=true;
                        Click("start");
                        await Wait(()=>videoReads==3 && refresh.IsEffectivelyEnabled,"camera identity preflight");
                        CheckNotice();
                        Check(options.IsVisible && !modal.IsCompleted && !start.IsEnabled && options.Camera==null &&
                            !corner.IsEnabled && options.Corner==2 && camera.SelectedItem?.ToString()?.Contains("不可用")==true,
                            "F09-08 unstable selected ID blocks Start and retains camera position");
                        await Snap(options,"camera-id-lost");
                        videoFailed=false;
                        Click("refreshDevices");
                        Check(videoReads==4 && options.Camera=="cam-b" && options.Corner==2 && corner.IsEnabled &&
                            start.IsEnabled && !notice.Text!.Contains("稳定标识"),
                            "F09-08 same ID and corner restored without choosing the first duplicate");
                        videoFailed=true;
                        Click("refreshDevices");
                        CheckNotice();
                        Check(videoReads==5 && !start.IsEnabled && options.Camera==null && !corner.IsEnabled,
                            "F09-08 refresh also blocks a selected camera that lost its ID");
                        await Open(camera,Key.Enter);
                        for (int i=camera.SelectedIndex;i>0;i--) Press(camera,Key.Up);
                        await Close(camera,Key.Enter,0);
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Camera==null && options.Source==0 && videoReads==5,
                            "F09-08 explicit camera off accepts screen-only options without reopening video0");
                        break;
                    }
                    case "removed-scan-failed":
                    {
                        speaker.IsChecked=mic.IsChecked=true;
                        input.SelectedIndex=2;
                        if (!shared) output.SelectedIndex=2;
                        await LoadVideo();
                        corner.SelectedIndex=2;
                        devices=devices.Where(d=>d.Id is "mic-a" or "out-a").ToArray();
                        Click("refreshDevices");
                        Check(!start.IsEnabled && corner.IsEnabled && options.Camera=="cam-b" &&
                            notice.Text!.Contains(shared ? "麦克风已断开" : "系统声音设备已断开"),
                            "F09-07 removal blocks recording despite same-name alternatives");

                        audioFailed=true;
                        Click("refreshDevices");
                        Check(!start.IsEnabled && notice.Text==audioRetry && options.Camera=="cam-b",
                            "F09-07 failed rescan still blocks missing audio alone");
                        cameras.Remove("cam-b");
                        Click("refreshDevices");
                        Check(!start.IsEnabled && notice.Text!.Contains(audioRetry) && notice.Text.Contains("摄像头已断开") &&
                            !notice.Text.Contains("系统声音设备已断开") && !notice.Text.Contains("麦克风已断开"),
                            "F09-07 unknown audio state does not mask a confirmed camera removal");
                        videoFailed=true;
                        Click("refreshDevices");
                        Check(!start.IsEnabled && options.Camera==null && !corner.IsEnabled && options.Corner==2 &&
                            notice.Text!.Contains(audioRetry) && notice.Text.Contains(videoRetry) && !notice.Text.Contains("已断开"),
                            "F09-07/08 failed scans leave missing IDs blocked without stale disconnection claims");

                        devices=[new("mic-b","A input",false),new("mic-a","B input",false),
                            new("out-b","A output",true),new("out-a","B output",true)];
                        audioFailed=false;
                        Click("refreshDevices");
                        Check(!start.IsEnabled && input.SelectedIndex==1 && (shared || output.SelectedIndex==1) &&
                            options.Camera==null && notice.Text==videoRetry,
                            "F09-08 missing camera alone still blocks after failed rescan");
                        cameras=new() { ["cam-b"]="恢复相机", ["cam-a"]="视频设备" };
                        videoFailed=false;
                        Click("refreshDevices");
                        Check(start.IsEnabled && options.Camera=="cam-b" && camera.SelectedIndex==1 &&
                            corner.IsEnabled && options.Corner==2 && !notice.Text!.Contains("读取失败") &&
                            !notice.Text.Contains("已断开"),"F09-08 successful refresh restores ID and corner");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Audio==new RecordingAudioSelection(expectedOutput,"mic-b") &&
                            options.Camera=="cam-b" && options.Corner==2,"F09-07/08 preflight preserves all restored choices");
                        break;
                    }
                    case "linux-audio-offline":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        // The private Windows harness builds this worker with
                        // WindowsAudio=false. On Linux require an absent socket.
                        if (OperatingSystem.IsWindows())
                        {
                            if (File.ReadAllText(Path.ChangeExtension(RecordingToolbar.Backend,"deps.json")).Contains("NAudio"))
                                throw new IOException("Expected a worker without the Windows audio backend");
                        }
                        else if (!OperatingSystem.IsLinux() || RecordingHost.LocalAudio || RecordingHost.PortalAudio)
                            throw new IOException("Requires a private desktop without a Pulse service");
                        mic.IsChecked=true;
                        input.SelectedIndex=2;
                        audioFailed=true;
                        Click("start");
                        await Wait(()=>audioReads==1 && (modal.IsCompleted || refresh.IsEffectivelyEnabled),"offline preflight");
                        Check(options.IsVisible && !modal.IsCompleted && start.IsEnabled && input.SelectedIndex==2 &&
                            notice.Text!.Contains("未能读取录音设备") && !notice.Text.Contains("已断开"),
                            $"F09-07 absent audio service keeps the selected duplicate, notice={notice.Text}");
                        audioFailed=false;
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Audio.Mic=="mic-b" && options.Source==2,
                            "F09-07 retry confirms the same input without falling back to the default");
                        break;
                    }
                    case "narrow-label":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        async Task CheckOrdinal(Control field,string number,string stage)
                        {
                            IEnumerable<TextBlock> Labels()=>field.GetVisualDescendants().OfType<TextBlock>()
                                .Where(t=>t.IsEffectivelyVisible && t.Bounds.Width>0);
                            await Wait(()=>Labels().Any(t=>t.Text==number),stage+" ordinal "+number);
                            var name=Labels().Single(t=>t.Text==longName);
                            var suffix=Labels().Single(t=>t.Text==number);
                            double x=suffix.TranslatePoint(default,field)!.Value.X;
                            double end=name.TranslatePoint(new Point(name.Bounds.Width,0),field)!.Value.X;
                            Check(name.TextLayout.TextLines.Any(l=>l.HasCollapsed) && x>=end-.5 &&
                                x+suffix.Bounds.Width<=field.Bounds.Width+.5 &&
                                suffix.TextLayout.TextLines.Count==1 && !suffix.TextLayout.TextLines[0].HasCollapsed &&
                                suffix.TextLayout.Width<=suffix.Bounds.Width+1,
                                $"F09-07/08 {stage} {number} visible after ellipsis: {end:F1} {x:F1}+{suffix.Bounds.Width:F1}/{field.Bounds.Width:F1}");
                        }
                        mic.IsChecked=true;
                        cameras=new() { ["cam-a"]=longName, ["cam-b"]=longName };
                        await LoadVideo();
                        foreach (var box in new[] { input,camera })
                        {
                            box.Width=216;
                            box.SelectedIndex=1;
                            options.UpdateLayout();
                            await Open(box,Key.F4);
                            await CheckOrdinal(box.ContainerFromIndex(1)!," (1)",box.Name+" popup");
                            await CheckOrdinal(box.ContainerFromIndex(2)!," (2)",box.Name+" popup");
                            Press(box,Key.Down);
                            await Close(box,Key.Enter,2);
                            await CheckOrdinal(box," (2)",box.Name+" selected");
                        }
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Camera=="cam-b" && options.Audio.Mic=="mic-b",
                            "F09-07/08 second ordinal commits both matching IDs");
                        break;
                    }
                    case "renamed-label":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        await LoadVideo();
                        corner.SelectedIndex=3;
                        mic.IsChecked=true;
                        input.SelectedIndex=2;
                        cameras=new() { ["cam-c"]="备用", ["cam-d"]="备用" };
                        devices=[];
                        Click("refreshDevices");
                        Check(!start.IsEnabled && options.Camera==null,"F09-08 original pair disconnected");
                        cameras=new() { ["cam-b"]="会议", ["cam-a"]="会议", ["cam-d"]="备用", ["cam-c"]="备用" };
                        devices=[new("mic-b","会议麦克风",false)];
                        Click("refreshDevices");
                        Check(start.IsEnabled && options.Camera=="cam-b" && options.Corner==3 &&
                            camera.SelectedItem?.ToString()=="会议 (2)" && input.SelectedItem?.ToString()=="会议麦克风 (2)",
                            $"F09-07/08 renamed IDs retain suffixes after reconnect: {camera.SelectedItem}, {input.SelectedItem}");
                        // Two former number twos now compete for a fresh name.
                        cameras=new() { ["cam-d"]="合并", ["cam-c"]="合并", ["cam-b"]="合并", ["cam-a"]="合并" };
                        Click("refreshDevices");
                        bool Unique()=>camera.Items.Cast<object>().Select(x=>x.ToString()).Distinct().Count()==camera.ItemCount;
                        Check(Unique() && camera.SelectedItem?.ToString()=="合并 (2)" && options.Camera=="cam-b",
                            "F09-08 selected ID keeps its number when two groups merge");
                        // The missing cam-d still owns 备用 (2), so cam-b must
                        // use another number until it returns to its own name.
                        cameras=new() { ["cam-b"]="备用", ["cam-c"]="备用" };
                        Click("refreshDevices");
                        Check(Unique() && camera.SelectedItem?.ToString()=="备用 (3)" && options.Camera=="cam-b",
                            "F09-08 absent ID reserves its original number");
                        cameras=new() { ["cam-d"]="备用", ["cam-b"]="会议", ["cam-a"]="会议" };
                        Click("refreshDevices");
                        Check(Unique() && camera.SelectedItem?.ToString()=="会议 (2)" && options.Corner==3,
                            "F09-08 returning to a prior name restores its reserved suffix");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Camera=="cam-b" && options.Audio.Mic=="mic-b" &&
                            options.Corner==3,"F09-07/08 preflight retains original IDs and corner after renaming");
                        break;
                    }
                    case "stable-label":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        await LoadVideo();
                        corner.SelectedIndex=3;
                        mic.IsChecked=true;
                        input.SelectedIndex=2;
                        string? cameraLabel=camera.SelectedItem?.ToString(), micLabel=input.SelectedItem?.ToString();
                        Check(cameraLabel=="视频设备 (2)" && micLabel==longName+" (2)","initial same-name device labels");
                        cameras=new() { ["cam-b"]="视频设备", ["cam-a"]="视频设备", ["off"]="关闭摄像头" };
                        devices=[new("mic-b",longName,false),new("mic-a",longName,false),new("mic-0","AAA",false)];
                        Click("refreshDevices");
                        Check(options.Camera=="cam-b" && options.Corner==3 && camera.SelectedItem?.ToString()==cameraLabel &&
                            input.SelectedItem?.ToString()==micLabel && camera.Items.Cast<object>().Select(x=>x.ToString()).Distinct().Count()==4,
                            $"F09-07/08 stable after reorder, camera={camera.SelectedItem}, mic={input.SelectedItem}");
                        cameras.Remove("cam-b");
                        cameras["cam-c"]="视频设备";
                        cameras["cam-literal"]="视频设备 (2)";
                        Click("refreshDevices");
                        Check(options.Camera==null && !start.IsEnabled && !camera.Items.Cast<object>().Any(x=>x.ToString()==cameraLabel),
                            "F09-08 absent ID blocks Start and its label cannot be reused");
                        cameras["cam-b"]="视频设备";
                        Click("refreshDevices");
                        Check(start.IsEnabled && camera.SelectedItem?.ToString()==cameraLabel && options.Camera=="cam-b" &&
                            options.Corner==3,"F09-08 original camera label, ID and corner restored");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Camera=="cam-b" && options.Audio.Mic=="mic-b",
                            "F09-07/08 preflight preserved both IDs");
                        break;
                    }
                    case "partial-dshow":
                    case "scan-failed":
                    case "linux-scan-failed":
                    {
                        ProfileTestDesktop.RequireProfileDesktop();
                        if (route=="linux-scan-failed")
                        {
                            File.WriteAllText(Path.Combine(Root,"not-a-camera-directory"),"test");
                            Check(CameraDevices.LinuxList(Path.Combine(Root,"absent-by-id")).Length==0 &&
                                CameraDevices.LinuxList(Directory.CreateDirectory(Path.Combine(Root,"empty-by-id")).FullName).Length==0,
                                "F09-08 Linux absent and empty by-id directories mean no cameras");
                        }
                        await LoadVideo();
                        corner.SelectedIndex=2;
                        videoFailed=true;
                        Click("refreshDevices");
                        await Wait(()=>refresh.IsEnabled,"camera failure returned");
                        Check(options.Camera=="cam-b" && camera.SelectedIndex==2 && corner.IsEnabled &&
                            options.Corner==2 && notice.Text!.Contains("摄像头列表读取失败") && !notice.Text.Contains("已断开"),
                            $"F09-08 {route} keeps the selected duplicate and corner, notice={notice.Text}");
                        Click("start");
                        await Wait(()=>videoReads==3 && start.IsEffectivelyEnabled,"camera preflight failed");
                        Check(options.IsVisible && !modal.IsCompleted && options.Camera=="cam-b" &&
                            notice.Text!.Contains("摄像头列表读取失败"),"F09-08 failed camera preflight rejects silent fallback");
                        videoFailed=false;
                        cameras.Remove("cam-b");
                        Click("refreshDevices");
                        Check(!start.IsEnabled && options.Camera==null && notice.Text!.Contains("摄像头已断开"),
                            "F09-08 confirmed removal blocks recording even with a same-name device");
                        if (route=="linux-scan-failed")
                        {
                            cameras["cam-b"]="视频设备";
                            Click("refreshDevices");
                            Check(options.Camera=="cam-b" && options.Corner==2 && start.IsEnabled &&
                                !notice.Text!.Contains("已断开") && !notice.Text.Contains("读取失败"),
                                "F09-08 Linux reconnect restores the selected ID, corner and ready state");
                        }
                        Click("cancel");
                        if (await modal.WaitAsync(stop.Token)) throw new IOException("Camera failure cancellation accepted");
                        break;
                    }
                    case "menu":
                    {
                        speaker.IsChecked=mic.IsChecked=true;
                        Press(input,Key.Up);
                        await Open(input,Key.F4);
                        Press(input,Key.Down);
                        await Close(input,Key.Escape,0);
                        await Open(input,Key.Space);
                        Press(input,Key.Down);
                        await Close(input,Key.Enter,1);
                        Press(input,Key.Down);
                        Press(input,Key.Down);
                        await Open(input,Key.Down,KeyModifiers.Alt);
                        var chosen=input.ContainerFromIndex(2)!;
                        Check(input.SelectedIndex==2 && input.CornerRadius.TopLeft==12 &&
                            chosen.GetVisualDescendants().OfType<TextBlock>().Any(t=>
                                t.Text==longName && t.TextTrimming==TextTrimming.CharacterEllipsis) &&
                            chosen.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text==" (2)") &&
                            chosen.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(t=>t.IsVisible) &&
                            AutomationProperties.GetHelpText(input)?.Contains("Esc")==true,
                            "F09-07 menu clamps closed arrows, F4 and Esc revert, Space and Enter commit, Alt+Down shows checked long duplicate");
                        await Close(input,Key.Escape,2);
                        if (!shared)
                        {
                            await Open(output,Key.Enter);
                            Press(output,Key.Down); Press(output,Key.Down);
                            await Close(output,Key.Enter,2);
                        }
                        await LoadVideo();
                        string[] labels=["画中画 · 右下角","画中画 · 左下角","画中画 · 右上角","画中画 · 左上角"];
                        foreach (int pos in new[]{1,2,3,0})
                        {
                            await Open(corner,Key.Enter);
                            int previous=options.Corner;
                            for (int j=0;j<Math.Abs(pos-previous);j++)
                                Press(corner,previous<pos?Key.Down:Key.Up);
                            await Close(corner,Key.Enter,pos);
                            if (corner.SelectedItem as string!=labels[pos] || options.Corner!=pos || options.Camera!="cam-b")
                                throw new IOException("Wrong corner label or source "+pos);
                        }
                        await Snap(options,"device-choice-menu");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Audio==new RecordingAudioSelection(expectedOutput,"mic-b") &&
                            options.Source==3 && options.Camera=="cam-b" && videoReads==2 && audioReads==1,
                            "F09-06/07/08 keyboard choice commits the named audio routes and camera after visiting all four corners");
                        break;
                    }
                    case "reload":
                    {
                        speaker.IsChecked=mic.IsChecked=true;
                        input.SelectedIndex=2;
                        if (!shared) output.SelectedIndex=2;
                        await LoadVideo();
                        corner.SelectedIndex=2;
                        audioFailed=true;
                        cameras.Remove("cam-b");
                        Click("refreshDevices");
                        Check(audioReads==1 && videoReads==2 && input.SelectedIndex==2 && (shared || output.SelectedIndex==2) &&
                            !start.IsEnabled && !corner.IsEnabled && notice.Text!.Contains("摄像头已断开") && notice.Text.Contains(audioRetry),
                            "F09-07/08 failed audio scan keeps named endpoints and still detects a lost camera");
                        cameras=new() { ["cam-b"]="恢复相机", ["cam-a"]="视频设备" };
                        Click("refreshDevices");
                        Check(options.Camera=="cam-b" && camera.SelectedIndex==1 && options.Corner==2 && notice.Text==audioRetry,
                            "F09-08 reordered camera reconnect restores ID and corner despite audio failure");
                        Click("start");
                        Check(options.IsVisible && !modal.IsCompleted && notice.Text==audioRetry && videoReads==3,
                            "F09-07 start rechecks explicit IDs and rejects a failed probe without accepting defaults");
                        audioFailed=false;
                        videoFailed=true;
                        devices=[new("mic-b","A input",false),new("mic-a","B input",false),
                            new("out-b","A output",true),new("out-a","B output",true)];
                        Click("refreshDevices");
                        Check(input.SelectedIndex==1 && (shared || output.SelectedIndex==1) &&
                            options.Camera=="cam-b" && notice.Text==videoRetry,
                            "F09-07/08 audio names and order change independently of a camera scan error");
                        videoFailed=false;
                        Click("refreshDevices");
                        if (!start.IsEnabled || notice.Text?.Contains("同时勾选")!=true)
                            throw new IOException("Successful retry did not clear scan warnings");
                        Click("start");
                        Check(await modal.WaitAsync(stop.Token) && options.Camera=="cam-b" && options.Corner==2 &&
                            options.Audio==new RecordingAudioSelection(expectedOutput,"mic-b"),
                            "F09-07/08 retry clears transient warnings and commits exactly the original IDs");
                        break;
                    }
                    case "pending":
                    {
                        Click("loadCameras");
                        mic.IsChecked=true;
                        await options.LoadCameras().WaitAsync(stop.Token);
                        Check(videoReads==1 && audioReads==0 && load.Content as string=="正在读取设备…" &&
                            !start.IsEnabled && !refresh.IsEnabled && !input.IsEnabled && !load.IsEnabled,
                            "F09-08 toggling audio or repeating a pending camera read cannot start a second scan or accept");
                        Click("cancel");
                        bool accepted=await modal.WaitAsync(stop.Token);
                        delayed.SetResult(cameras);
                        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                        Check(!accepted && !options.IsVisible && !camera.IsDropDownOpen && !camera.IsVisible &&
                            options.Camera==null && videoReads==1 && !app.Windows.Any(w=>w.IsVisible),
                            "F09-08 cancel during enumeration ignores late camera results without reopening the popup");
                        break;
                    }
                    case "missing":
                    {
                        Click("loadCameras");
                        var repair=Field<Button>("repairDevices");
                        Check(videoReads==0 && repair.IsEffectivelyVisible && repair.IsEffectivelyEnabled &&
                            load.Content as string=="重新读取摄像头" && load.IsEnabled && !camera.IsVisible &&
                            notice.Text?.Contains("画中画组件不可用")==true && start.IsEnabled,
                            "F09-08 missing camera component offers repair without opening a scanner or blocking screen-only recording");
                        Click("cancel");
                        if (await modal.WaitAsync(stop.Token)) throw new IOException("Missing-component cancellation accepted");
                        break;
                    }
                }
            }
            finally
            {
                if (options.IsVisible) options.Close(false);
                delayed.TrySetResult(new());
            }
        }
    }

    // Opt-in only. Enumerate WASAPI endpoints and DirectShow names in an
    // isolated copy. No recorder session, preview, screenshots or ID logging.
    private async Task CheckWindowsInventory()
    {
        ProfileTestDesktop.Require();
        var root=Environment.GetEnvironmentVariable("FLYPIN_AUDIT_DIR");
        if (string.IsNullOrWhiteSpace(root) || !workbench || PortableLaunch.Managed || capturing || source!=null ||
            !Path.GetFullPath(Root).StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            !AppContext.BaseDirectory.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Private Windows build and isolated profile required");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(42));
        Task Wait(Func<bool> ready,string stage)=>InkUndoCase.Until(ready,stage,stop.Token);
        var available=await RecordingAvailability.InspectForRecordingAsync(AppContext.BaseDirectory,stop.Token);
        Check(available.CanRecord && available.Audio==null && available.Camera==null,
            "Isolated Windows options only, local recording helper and FFmpeg present");
        var devices=await RecordingAudioPicker.Query();
        var inputs=devices.Where(d=>!d.System).OrderBy(d=>d.Name).ThenBy(d=>d.Id,StringComparer.Ordinal).ToArray();
        Check(inputs.Length>=2 && inputs[0].Id!=inputs[1].Id,
            $"F09-07 Windows --audio-devices returned {inputs.Length} inputs, {devices.Length-inputs.Length} outputs");
        string? selectedCamera=null;
        for (int pass=0;pass<2;pass++)
        {
            int audioReads=0,videoReads=0;
            async Task<RecordingAudioDevice[]> Audio()
            {
                var found=await RecordingAudioPicker.Query();
                audioReads++;
                return found;
            }
            async Task<Dictionary<string,string>> Video()
            {
                var found=await CameraDevices.WindowsList(Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe"),stop.Token);
                selectedCamera??=found.Keys.FirstOrDefault();
                videoReads++;
                return found;
            }
            var options=new RecordingOptions(available,new(20,30,640,360),Root,false,false,false,true,true,null,
                devices,Audio,Video);
            var modal=ShowCapturableDialog<bool>(options,this);
            try
            {
                await Wait(()=>options.IsVisible && options.ClientSize.Width>320,"Windows options");
                options.UpdateLayout();
                T Field<T>(string name) where T:Control =>
                    options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                void Click(string name)
                {
                    var button=Field<Button>(name);
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                        throw new IOException("Unavailable options button "+name);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Field<CheckBox>("microphone").IsChecked=true;
                var input=Field<ComboBox>("microphoneDevice");
                var camera=Field<ComboBox>("cameraDevice");
                var corner=Field<ComboBox>("cameraCorner");
                input.SelectedIndex=pass+1;
                var micLabel=input.SelectedItem?.ToString();
                Click("loadCameras");
                await Wait(()=>videoReads==1 && camera.IsDropDownOpen && camera.IsEffectivelyEnabled,"DirectShow menu");
                camera.SelectedIndex=1;
                camera.IsDropDownOpen=false;
                corner.SelectedIndex=pass==0 ? 3 : 1;
                Check(selectedCamera!=null && options.Camera==selectedCamera && corner.IsEnabled &&
                    micLabel!=null && input.IsEnabled && options.Source==2,
                    $"F09-07/08 pass {pass+1} named mic, selected first of {camera.ItemCount-1} DirectShow entries");
                Click("refreshDevices");
                await Wait(()=>audioReads==1 && videoReads==2 && Field<Button>("refreshDevices").IsEnabled,"device refresh");
                Check(input.SelectedIndex>0 && input.SelectedItem?.ToString()==micLabel && options.Camera==selectedCamera &&
                    options.Corner==(pass==0 ? 3 : 1),"Refresh kept named mic, camera and corner "+options.Corner);
                // This modal has no recording controller. Acceptance performs
                // the normal ID preflight and returns directly to this test.
                Click("start");
                Check(await modal.WaitAsync(stop.Token) && audioReads==2 && videoReads==3 &&
                    options.Audio.Mic==inputs[pass].Id && options.Audio.Output==null && options.Source==2 &&
                    options.Camera==selectedCamera && options.Corner==(pass==0 ? 3 : 1) && !capturing,
                    $"Pass {pass+1} preflight matched expected input and camera IDs, corner {options.Corner}, no recording");
            }
            finally { if (options.IsVisible) options.Close(false); }
        }
    }

    private async Task CheckRepairedDevices(IClassicDesktopStyleApplicationLifetime app,CancellationToken token,bool compact)
    {
        if (!OperatingSystem.IsWindows() || !workbench || PortableLaunch.Managed || repairFixtureRoot!=null ||
            repairZipPicker!=null || capturing || source!=null || TestRecordDialog)
            throw new IOException("Requires an isolated Windows repair profile");
        const string missing="env/recorder/NAudio.Wasapi.dll";
        var fixture=new RepairSample("device-choice",missing);
        var before=await RecordingAvailability.InspectForRecordingAsync(fixture.Root,token);
        if (before.Missing!=null || before.Audio!=missing || !fixture.Matches(missing))
            throw new IOException("Expected only the missing optional Wasapi component");

        int audioReads=0, cameraReads=0, picks=0, starts=0;
        Task<RecordingAudioDevice[]> Audio()
        {
            ++audioReads;
            if (!fixture.Matches()) throw new IOException("Audio queried before repair");
            return Task.FromResult<RecordingAudioDevice[]>([new("headphones","耳机",true),
                new("studio","录音麦克风",false)]);
        }
        Task<Dictionary<string,string>> Video()
        {
            ++cameraReads;
            return Task.FromResult(cameraReads==1 ?
                new Dictionary<string,string> { ["cam-a"]="同名相机", ["cam-b"]="同名相机" } :
                new Dictionary<string,string> { ["cam-b"]="保留的相机", ["cam-a"]="另一相机" });
        }
        const string pause="若控制条自动隐藏，按 F8 暂停并调出控制条。";
        var options=new RecordingOptions(before,new PixelRect(10,20,320,160),Root,false,true,false,
            false,false,"录音组件缺失或损坏 · 可修复或静音录制",[],Audio,Video,compactHint:compact ? pause : null);
        options.ChooseQuickPath=()=>{ starts++; return Task.FromResult<string?>(null); };
        Task Wait(Func<bool> ready,string label)=>InkUndoCase.Until(ready,"recording repair "+label,token);
        Window? Dialog()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 组件检查与修复");
        static Button? Action(Window win,string text)=>win.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(b=>b.Content as string==text && b.IsEffectivelyEnabled && b.IsEffectivelyVisible);
        static void Click(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) throw new IOException("Inactive "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        T Field<T>(string name) where T:Control =>
            options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        const string select="选择离线 ZIP 修复";
        repairFixtureRoot=fixture.Root;
        repairZipPicker=picker=>
        {
            if (picker.FileTypeFilter?.Single().Patterns?.Single()!="*.zip" || ++picks!=1)
                throw new IOException("Unexpected repair source");
            return fixture.Package("matched");
        };
        try
        {
            var modal=ShowCapturableDialog<bool>(options,this);
            await Wait(()=>options.IsVisible && options.ClientSize.Width>300,"options");
            options.UpdateLayout();
            var repair=Field<Button>("repairDevices");
            var speaker=Field<CheckBox>("systemAudio");
            var microphone=Field<CheckBox>("microphone");
            var quick=Field<CheckBox>("quick");
            var camera=Field<ComboBox>("cameraDevice");
            var corner=Field<ComboBox>("cameraCorner");
            var output=Field<ComboBox>("systemAudioDevice");
            var input=Field<ComboBox>("microphoneDevice");
            var start=Field<Button>("start");
            if (speaker.IsEnabled || microphone.IsEnabled || !repair.IsVisible)
                throw new IOException("Broken audio was available before repair");
            void CheckHint(string expected)
            {
                options.UpdateLayout();
                var hint=Field<TextBlock>("deviceNotice");
                Check(hint.IsEffectivelyVisible && hint.Text==expected && hint.Bounds.Width>0 &&
                    !hint.TextLayout.TextLines.Any(line=>line.HasCollapsed),
                    $"F09-09 visible width={hint.Bounds.Width} text={hint.Text}");
            }
            if (compact) CheckHint("按 F8 暂停 · 录音组件异常，可静音录制");
            quick.IsChecked=true;
            Click(Field<Button>("loadCameras"));
            await Wait(()=>camera.IsDropDownOpen && camera.ItemCount==3,"initial cameras");
            camera.IsDropDownOpen=false;
            camera.SelectedIndex=2;
            corner.SelectedIndex=3;
            if (options.Camera!="cam-b") throw new IOException("Wrong initial camera");

            async Task<Window> OpenRepair()
            {
                Click(repair);
                await Wait(()=>Dialog() is { } w && Action(w,select)!=null,"offline repair ready");
                var repairWindow=Dialog()!;
                if (repairWindow.Owner!=options || start.IsEnabled || repair.IsEnabled)
                    throw new IOException("Repair ownership or duplicate start");
                return repairWindow;
            }
            var inspect=await OpenRepair();
            Click(Action(inspect,"关闭")!);
            await Wait(()=>Dialog()==null && repair.IsEffectivelyEnabled,"unchanged inspection");
            Check(!speaker.IsEnabled && !microphone.IsEnabled && audioReads==0 && cameraReads==1 &&
                options.Camera=="cam-b" && options.Corner==3 && options.FastPath==null && starts==0 && picks==0,
                "F09-06/08 closing inspection without repair leaves optional audio disabled and draft unchanged");

            var changed=await OpenRepair();
            Click(Action(changed,select)!);
            await Wait(()=>Action(changed,"关闭")!=null && changed.GetVisualDescendants().OfType<TextBlock>()
                .Any(t=>t.Text=="组件修复已完成"),"restore temporary Wasapi file");
            Click(Action(changed,"关闭")!);
            await Wait(()=>Dialog()==null && !repair.IsVisible && start.IsEffectivelyEnabled && audioReads==1 &&
                cameraReads==2,"refresh original options");
            if (compact) CheckHint(pause);
            Check(app.Windows.OfType<RecordingOptions>().Single(w=>w.IsVisible)==options && options.Availability.Audio==null &&
                fixture.Matches() && picks==1 && speaker.IsEnabled && microphone.IsEnabled && options.Source==0 &&
                output.ItemCount==2 && input.ItemCount==2 && (compact || Field<TextBlock>("deviceNotice").Text!.Contains("同时勾选")) &&
                options.Camera=="cam-b" && camera.SelectedIndex==1 && corner.IsEnabled && options.Corner==3 &&
                quick.IsChecked==true && !modal.IsCompleted && starts==0,
                "F09-06/07/08 verified ZIP returns to same options, enables audio, keeps quick MP4 and camera by ID after reorder, no auto-start");
            speaker.IsChecked=microphone.IsChecked=true;
            output.SelectedIndex=input.SelectedIndex=1;
            Check(output.IsEnabled && input.IsEnabled && options.Source==3 &&
                output.SelectedItem?.ToString()=="耳机" && input.SelectedItem?.ToString()=="录音麦克风",
                "F09-06 repaired options can select both named sources immediately");
            await Snap(options,"device-choice-repaired");
            Click(Field<Button>("cancel"));
            if (await modal.WaitAsync(token) || starts!=0 || !fixture.Matches())
                throw new IOException("Repaired dialog began recording or altered the profile");
        }
        finally
        {
            Dialog()?.Close(false);
            if (options.IsVisible) options.Close(false);
            repairZipPicker=null;
            repairFixtureRoot=null;
        }
    }
}
#endif
