using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Read the real picker and dialog, including the grant confirmation that
// the offline options fixture intentionally skips. Never issue a command.
internal sealed partial class RegionPicker
{
    private static int audioStarts;
    internal static void ObserveMonitorLoss()
    {
        if (Environment.GetEnvironmentVariable("FLYPIN_RETRY_LOSS")=="1") Log("revoked monitor loss");
    }
    internal static async Task ObserveAudioReady(CancellationToken revoked)
    {
        int number = Interlocked.Increment(ref audioStarts);
        if (number==3 && !revoked.IsCancellationRequested && Environment.GetEnvironmentVariable("FLYPIN_RETRY_LOSS")=="1")
        {
            Log("revoked audio ready 3");
            return;
        }
        if (number>2 || revoked.IsCancellationRequested)
            throw new IOException("Unexpected audio startup");
        Log("revoked audio ready "+number);
        if (number==1) return;
        if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RESIZE_LIVE")=="1")
        {
            // Release the real grant check only after the producer has
            // delivered new frames on the same PipeWire node.
            var changed=Path.Combine(Environment.GetEnvironmentVariable("HOME")!,"audio-resized");
            for (int i=0;i<200 && !File.Exists(changed);i++)
                await Task.Delay(50,revoked);
            revoked.ThrowIfCancellationRequested();
            if (!File.Exists(changed)) throw new TimeoutException("No resize at second AUDIO_READY");
            Log("revoked audio resized");
            return;
        }
        try { await Task.Delay(8000, revoked); }
        catch (OperationCanceledException) when (revoked.IsCancellationRequested)
        {
            Log("revoked audio cancelled");
            return;
        }
        throw new TimeoutException("Session.Closed missing at second AUDIO_READY");
    }

    private static void ObserveRecording(Window window, RegionPicker? picker)
    {
        if (window is RecordingOptions dialog)
        {
            Log("options opened");
            dialog.Closed += (_,_) => Log("options closed");
            _ = ObserveRecordDialog(dialog);
            return;
        }
        if (picker == null)
        {
            Log($"other-window {window.GetType().Name} {window.Title}");
            if (window.Title=="快速 MP4" && Environment.GetEnvironmentVariable("FLYPIN_QUICK_EMPTY")=="1")
            {
                string file=Path.Combine(Environment.GetEnvironmentVariable("HOME")!,"monitor.mp4");
                Log($"quick empty published before notice={File.Exists(file) && new FileInfo(file).Length>0}");
                _ = ObserveRevocation(window);
                return;
            }
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_CUES")=="1")
            {
                if (window.Title=="剪辑录屏") _ = ObserveRevocation(window); // existing editor observer
                else if (window is RecordingInkBoard || window.Title=="FlyPin · 录屏") _ = ObserveSharedInk(window);
                return;
            }
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_REVOCATION")=="1")
            {
                if (window.Title is "FlyPin · 录屏" or "FlyPin · 快速 MP4" or "退出录屏" or "重新录制" or "剪辑录屏" or "快速 MP4")
                    _ = ObserveRevocation(window);
                return;
            }
            if (window.Title=="FlyPin · 快速 MP4" && Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_MONITOR")=="1")
                _ = ObserveSharedMonitor(window);
            else if (window is RecordingInkBoard && window.Title!="录制标注" &&
                Environment.GetEnvironmentVariable("FLYPIN_MONITOR_DUAL_INK")=="1")
                _ = ObserveSharedInk(window);
            else if (window is RecordingInkBoard && Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_MONITOR_INK")=="1")
            {
                window.AddHandler(PointerPressedEvent,(_,e)=>Log($"overlay down {e.GetPosition(window)}"),RoutingStrategies.Tunnel,true);
                window.AddHandler(PointerReleasedEvent,(_,e)=>Log($"overlay up {e.GetPosition(window)}"),RoutingStrategies.Tunnel,true);
            }
            else if (window is RecordingInkBoard || window.Title=="FlyPin · 快速 MP4")
                _ = ObserveSharedInk(window);
            return;
        }
        if (picker.mediaPrompt != null)
        {
            void Grant(string phase)
            {
                if (picker.recalled is not PixelRect b)
                {
                    Log($"grant {phase} {picker.selectionSize.Width}x{picker.selectionSize.Height} empty " +
                        $"reselect={picker.reselectRecording}");
                    return;
                }
                Log($"grant {phase} {picker.selectionSize.Width}x{picker.selectionSize.Height} " +
                    $"{b.X},{b.Y},{b.Width},{b.Height} custom={picker.custom} toolbar={picker.CanChooseAction}");
            }
            Grant("initial");
            window.AddHandler(PointerReleasedEvent, (_,_) => Grant("released"), RoutingStrategies.Bubble,true);
            window.AddHandler(KeyDownEvent, (_,e) => Grant(e.Key.ToString()), RoutingStrategies.Tunnel,true);
            return;
        }
        bool reported = false;
        picker.LayoutUpdated += (_,_) =>
        {
            if (reported || !picker.CanChooseAction || picker.recalled is not ({ Width:840, Height:330 } or { Width:525, Height:229 }) ||
                !picker.toolButtons.TryGetValue(RegionAction.Record,out var record) || !record.IsEffectivelyVisible ||
                record.Bounds.Width <= 0 || record.TranslatePoint(new Point(record.Bounds.Width/2,
                    record.Bounds.Height/2),picker) is not Point center) return;
            reported = true;
            var buttons = picker.toolButtons.Where(p => p.Value.IsEffectivelyVisible)
                .OrderBy(p => p.Value.TranslatePoint(default,picker)?.X).Select(p => p.Key);
            Log($"record-button {Math.Round(center.X)} {Math.Round(center.Y)} release={picker.toolbarOnRelease} " +
                $"enabled={record.IsEffectivelyEnabled} text={picker.toolbar.TextButtons} order={string.Join(',',buttons)}");
            record.AddHandler(Button.ClickEvent,(_,_) => Log("record clicked"),RoutingStrategies.Bubble,true);
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_REUSE")=="1")
            {
                var edit = picker.toolButtons[RegionAction.Edit];
                var point = edit.TranslatePoint(new Point(edit.Bounds.Width/2,edit.Bounds.Height/2),picker)!.Value;
                Log($"edit-button {Math.Round(point.X)} {Math.Round(point.Y)}");
                _ = ObserveRecordingWorkbench();
            }
        };
    }

    private static async Task ObserveRecordingWorkbench()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                { MainWindow:SaveWindow owner }) throw new IOException("Missing desktop owner");
            for (int i=0;i<140 && !owner.IsVisible;i++) await Task.Delay(80);
            await Task.Delay(550);
            var (button,selection) = owner.RecordingWorkbench();
            if (!owner.IsVisible || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                selection != new PixelRect(250,170,840,330)) throw new IOException("Missing active workbench selection "+selection);
            void Snapshot(Control surface,Control command,string part)
            {
                var at = command.TranslatePoint(new Point(command.Bounds.Width/2,command.Bounds.Height/2),surface)!.Value;
                using var image = new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,1),new Vector(96,96));
                image.Render(surface);
                image.Save(Path.Combine(AppContext.BaseDirectory,$"ink-{part}.png"),new PngBitmapEncoderOptions());
                Log($"workbench {part} {Math.Round(at.X)} {Math.Round(at.Y)}");
            }
            LoadedEvent.AddClassHandler<MenuItem>(async (item,_) =>
            {
                if (item.Header as string!="录制 MP4 / GIF / WebP") return;
                try
                {
                    await Task.Delay(220);
                    if (!item.IsEffectivelyEnabled || !item.IsEffectivelyVisible) throw new IOException("Record menu disabled");
                    Snapshot(item.GetVisualAncestors().OfType<ContextMenu>().Single(),item,"menu");
                }
                catch (Exception e) { Log($"workbench menu-error {e.Message}"); }
            },RoutingStrategies.Direct);
            Snapshot(owner,button,"media");
            owner.ObserveRecordingNotice();
            owner.PropertyChanged += (_,e) => {
                if (e.Property==IsVisibleProperty && owner.IsVisible)
                    Log($"workbench restored selection={owner.RecordingWorkbench().Selection==selection}");
            };
        }
        catch (Exception e) { Log($"workbench error {e.Message}"); }
    }

    private static readonly HashSet<Window> RevocationWindows = [];
    private static async Task ObserveRevocation(Window window)
    {
        if (!RevocationWindows.Add(window)) return;
        var pausedQuestion=Environment.GetEnvironmentVariable("FLYPIN_REVOKE_MODAL_UI")=="1"
            ? Environment.GetEnvironmentVariable("FLYPIN_PAUSED_QUESTION") : null;
        bool askAfterPause=pausedQuestion is "retake" or "discard";
        string part=window.Title switch {
            "退出录屏" when pausedQuestion=="discard" && !RevocationWindows.Any(w=>w!=window && w.Title=="退出录屏")
                =>"paused-discard",
            "退出录屏"=>"confirm", "重新录制"=>"retake", "剪辑录屏"=>"editor", "快速 MP4"=>"notice", _=>"controller"
        };
        bool closed=false;
        window.Closed+=(_,_)=>{ closed=true; Log($"revoked {part} closed"); };
        try
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
                { MainWindow: SaveWindow owner }) throw new IOException("Missing controller owner");
            string previous="";
            bool recoveryBound=false;
            bool retakeCamera=Environment.GetEnvironmentVariable("FLYPIN_RETAKE_CAMERA")=="1";
            int pauses=0;
            for (int i=0;i<800 && !closed;i++)
            {
                await Task.Delay(70);
                if (closed) return;
                var controls=window.GetVisualDescendants().OfType<Control>().ToArray();
                string state=controls.OfType<TextBlock>().FirstOrDefault(t=>t.Name=="recordingStatus")?.Text??"";
                if (part=="controller" && !window.IsVisible && owner.PauseSharedScreen!=null &&
                    state.StartsWith("录制中",StringComparison.Ordinal))
                {
                    if (previous!="running") Log("revoked running "+state);
                    previous="running";
                    continue;
                }
                if (!window.IsVisible || window.ClientSize.Width<=0 || !window.IsEnabled) continue;
                var buttons=controls.OfType<Button>().Where(b=>b.IsEffectivelyVisible).ToArray();
                bool HasText(string expected)=>controls.OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible && t.Text==expected);
                Button Caption(string text)=>buttons.Single(b=>b.Content as string==text);
                void ButtonState(string key,Button button,bool enabled=true)
                {
                    if (button.IsEffectivelyEnabled!=enabled || button.Bounds.Width<=0 || button.Bounds.Height<=0)
                        throw new IOException($"Unexpected {key}, enabled={button.IsEffectivelyEnabled}");
                    var p=button.TranslatePoint(new Point(button.Bounds.Width/2,button.Bounds.Height/2),window)!.Value;
                    Log($"revoked button {key} {Math.Round(p.X)} {Math.Round(p.Y)} enabled={enabled}");
                    button.AddHandler(Button.ClickEvent,(_,_)=>Log("revoked clicked "+key),RoutingStrategies.Bubble,true);
                }
                if (part=="controller")
                {
                    if (Environment.GetEnvironmentVariable("FLYPIN_REVOKE_MODAL_UI")=="1" &&
                        previous=="" && state.StartsWith("录制中",StringComparison.Ordinal) &&
                        buttons.Any(b=>b.Name=="restart" && b.IsEffectivelyEnabled))
                    {
                        if (owner.PauseSharedScreen!=null || !window.Topmost || window.ClientSize!=new Size(446,192))
                            throw new IOException("Expected visible window recording controls");
                        if (askAfterPause) ButtonState("pause",Caption("暂停"));
                        else ButtonState("ask",Caption("重录"));
                        using var live=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
                        live.Render(window);
                        live.Save(Path.Combine(AppContext.BaseDirectory,"ink-bar.png"),new PngBitmapEncoderOptions());
                        Log("revoked running "+state);
                        Log("revoked bar ready");
                        previous="running";
                        continue;
                    }
                    if (askAfterPause && previous=="running" && state.StartsWith("已暂停",StringComparison.Ordinal) &&
                        buttons.Any(b=>b.Name=="restart" && b.IsEffectivelyEnabled))
                    {
                        if (owner.PauseSharedScreen!=null || !window.Topmost || window.ClientSize!=new Size(446,192) ||
                            !Caption("继续").IsEffectivelyEnabled || !Caption("停止并剪辑").IsEffectivelyEnabled)
                            throw new IOException("Unexpected paused window controls");
                        ButtonState("ask",Caption(pausedQuestion=="discard" ? "×" : "重录"));
                        using var paused=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
                        paused.Render(window);
                        paused.Save(Path.Combine(AppContext.BaseDirectory,"ink-paused.png"),new PngBitmapEncoderOptions());
                        Log("revoked paused ready");
                        previous="paused";
                        continue;
                    }
                    bool encoder=Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_ENCODER_LIVE")=="1";
                    bool resumeResize=(Environment.GetEnvironmentVariable("CLOCK_CAMERA_UI")=="1" ||
                        Environment.GetEnvironmentVariable("FLYPIN_REVOKE_AUDIO_UI")=="1") &&
                        Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RESIZE_LIVE")=="1";
                    if (encoder || Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RESIZE_LIVE")=="1" &&
                        !(resumeResize && state.StartsWith("已暂停",StringComparison.Ordinal)))
                    {
                        bool combined=Environment.GetEnvironmentVariable("FLYPIN_INTERRUPT_BOTH")=="1";
                        string expected=combined ? "共享尺寸已改变 · 编码器中断，已暂停" : encoder ? "编码器中断 · 重连后点继续，也可停止并剪辑" : "共享尺寸已改变 · 已暂停";
                        if ((previous!="running" && !(resumeResize && previous=="paused")) || state!=expected ||
                            buttons.All(b=>b.Name!="stop" || !b.IsEffectivelyEnabled) ||
                            buttons.Any(b=>b.Name=="restart" && b.IsEffectivelyEnabled!=encoder)) continue;
                        if (!PortalMonitor.Available || !HasText(state) || !window.Topmost ||
                            owner.PauseSharedScreen!=null || window.ClientSize!=new Size(446,192))
                            throw new IOException("Unexpected interruption pause "+state);
                        if (!recoveryBound)
                        {
                            ButtonState("resume",Caption("继续"));
                            ButtonState("restart",Caption("重录"),encoder);
                            ButtonState("stop",Caption("停止并剪辑"));
                            recoveryBound=true;
                        }
                        await Task.Delay(200);
                        using var sample=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
                        sample.Render(window);
                        sample.Save(Path.Combine(AppContext.BaseDirectory,"ink-resized.png"),new PngBitmapEncoderOptions());
                        if (retakeCamera && HasText("摄像头不可用"))
                            throw new IOException("Rejected replacement changed the original camera warning");
                        Log((encoder ? "revoked encoder paused " : "revoked resize paused ")+state);
                        previous="resized";
                        continue;
                    }
                    if (previous=="running" && state.StartsWith("已暂停",StringComparison.Ordinal) &&
                        Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_NATIVE_PAUSED")=="1" &&
                        owner.PauseSharedScreen==null && buttons.Any(b=>b.Name=="pause" && b.IsEffectivelyEnabled))
                    {
                        if (!PortalMonitor.Available || window.ClientSize!=new Size(446,192) ||
                            !Caption("继续").IsEffectivelyEnabled || !Caption("重录").IsEffectivelyEnabled ||
                            !Caption("停止并剪辑").IsEffectivelyEnabled)
                            throw new IOException("Missing native monitor reader or paused controls");
                        await Task.Delay(200);
                        using var pausedImage=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
                        pausedImage.Render(window);
                        pausedImage.Save(Path.Combine(AppContext.BaseDirectory,"ink-sealed.png"),new PngBitmapEncoderOptions());
                        if (!HasText("点继续录制，或停止并剪辑") || HasText("重新打开 FlyPin 可暂停"))
                            throw new IOException("Paused monitor still offers a pause command");
                        if (retakeCamera)
                        {
                            pauses++;
                            var warning=controls.OfType<TextBlock>().Single(t=>t.Text=="摄像头不可用");
                            if (warning.IsEffectivelyVisible!=(pauses==2) || pauses==2 &&
                                (warning.Bounds.Width<=0 || warning.Bounds.Height<=0 ||
                                 ToolTip.GetTip(warning) as string!="请检查摄像头权限和连接。点继续可重试原摄像头。"))
                                throw new IOException($"Wrong camera state after pause {pauses}");
                            if (pauses==1) ButtonState("retake",Caption("重录"));
                            else if (pauses==2) ButtonState("continue",Caption("继续"));
                            else if (pauses==3) ButtonState("stop",Caption("停止并剪辑"));
                            else throw new IOException("Unexpected additional pause");
                            Log($"revoked camera pause {pauses} warning={warning.IsEffectivelyVisible}");
                        }
                        else if (Environment.GetEnvironmentVariable("FLYPIN_RETAKE_GRANT")=="1")
                            ButtonState("retake",Caption("重录"));
                        else if (Environment.GetEnvironmentVariable("CLOCK_CAMERA_UI")=="1" ||
                                 Environment.GetEnvironmentVariable("FLYPIN_REVOKE_AUDIO_UI")=="1")
                            ButtonState("continue",Caption("继续"));
                        Log("revoked native paused "+state);
                        previous="paused";
                        continue;
                    }
                    if (previous is not ("running" or "paused") || !state.StartsWith("共享已结束",StringComparison.Ordinal) ||
                        buttons.All(b=>b.Name!="stop" || !b.IsEffectivelyEnabled)) continue;
                    if (state!="共享已结束，可停止并剪辑已录片段。" || !HasText(state) || owner.PauseSharedScreen!=null ||
                        window.ClientSize!=new Size(446,192) || !window.Topmost ||
                        buttons.Count(b=>b.IsEffectivelyEnabled)!=2)
                        throw new IOException($"Unexpected end state: {state}, active="+
                            string.Join(',',buttons.Where(b=>b.IsEffectivelyEnabled).Select(b=>b.Content)));
                    ButtonState("resume",buttons.Single(b=>b.Name=="pause"),false);
                    ButtonState("restart",buttons.Single(b=>b.Name=="restart"),false);
                    ButtonState("stop",Caption("停止并剪辑"));
                    ButtonState("discard",Caption("×"));
                    Log("revoked status "+state);
                }
                else if (part=="editor")
                {
                    if (!controls.OfType<Image>().Any(b=>b.Name=="framePreview" && b.IsEffectivelyVisible && b.Source!=null))
                        continue;
                    ButtonState("export",Caption("导出文件…"));
                }
                else if (part=="retake")
                {
                    if (!HasText("从头录制并放弃前面的片段？") || !Caption("否").IsCancel || !Caption("是").IsDefault)
                        throw new IOException("Missing classic retake confirmation");
                    ButtonState("replace",Caption("是"));
                }
                else if (part is "confirm" or "paused-discard")
                {
                    if (!HasText("放弃本次录制及所有片段？") || !Caption("是").IsEffectivelyEnabled ||
                        !Caption("是").IsDefault || !Caption("否").IsCancel)
                        throw new IOException("Missing explicit discard confirmation");
                    if (part=="paused-discard") ButtonState("abandoned",Caption("是"));
                    else ButtonState("cancel",Caption("否"));
                }
                else
                {
                    bool unconfirmed=Environment.GetEnvironmentVariable("FLYPIN_QUICK_UNCONFIRMED")=="1";
                    var expectedNotice=unconfirmed
                        ? "续录中断。已保存此前片段。未确认的续录原件已保留，请在工作台选择 MP4 所在目录，点击“恢复录屏”检查。"
                        : Environment.GetEnvironmentVariable("FLYPIN_QUICK_EMPTY")=="1"
                        ? "录制设备或编码器中断。已保存仍可读取的画面和声音。"
                        : Environment.GetEnvironmentVariable("FLYPIN_INTERRUPT_QUICK")=="1"
                        ? Environment.GetEnvironmentVariable("FLYPIN_INTERRUPT_BOTH")=="1"
                            ? "共享画面尺寸已改变，编码器中断。已保存仍可读取的画面和声音。"
                            : Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_RESIZE_LIVE")=="1"
                            ? "共享画面尺寸已改变。已保存仍可读取的画面和声音。"
                            : "录制设备或编码器中断。已保存仍可读取的画面和声音。"
                        : "共享已结束。已保存仍可读取的画面和声音。";
                    if (!HasText(expectedNotice))
                        throw new IOException("Missing quick export notice");
                    if (unconfirmed)
                    {
                        string folder=Environment.GetEnvironmentVariable("HOME")!;
                        var entry=RecordingRecovery.FindAvailable(folder).Single();
                        if (entry.Complete!=1 || entry.Pending!=1 || entry.Destination!=folder ||
                            Path.GetDirectoryName(entry.Path)!=folder)
                            throw new IOException("Missing complete and pending recovery entry");
                        Log("quick recovery entry "+Path.GetFileName(entry.Path));
                    }
                    ButtonState("ok",Caption("确定"));
                }
                await Task.Delay(200);
                using var image=new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize,1),new Vector(96,96));
                image.Render(window);
                image.Save(Path.Combine(AppContext.BaseDirectory,$"ink-{part}.png"),new PngBitmapEncoderOptions());
                Log($"revoked {part} ready");
                return;
            }
        }
        catch (Exception e) { Log($"revoked error {part} {e.Message}"); }
    }

    private static readonly HashSet<Window> MonitorControllers = [];
    private static async Task ObserveSharedMonitor(Window window)
    {
        if (!MonitorControllers.Add(window)) return;
        try
        {
            if (MonitorControllers.Count!=1) throw new IOException("Controller replaced");
            bool closed=false;
            window.Closed+=(_,_)=>closed=true;
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: SaveWindow owner })
                throw new IOException("Missing recording owner");
            if (Environment.GetEnvironmentVariable("FLYPIN_GNOME_INK_SECONDARY")=="1")
            {
                void CheckMapping()
                {
                    if (window.IsVisible && window.Content is Control panel)
                        Log($"mapping controls opacity={panel.Opacity}");
                }
                CheckMapping();
                window.PropertyChanged+=(_,e)=>{ if (e.Property==Window.IsVisibleProperty) CheckMapping(); };
            }
            int resumed=0,paused=0;
            while (!closed)
            {
                await Task.Delay(75);
                if (closed) break;
                var controls=window.GetVisualDescendants().OfType<Control>().ToArray();
                string state=controls.OfType<TextBlock>().FirstOrDefault(b=>b.Name=="recordingStatus")?.Text ?? "";
                if (!window.IsVisible && owner.PauseSharedScreen!=null && state.StartsWith("录制中") && resumed==paused)
                    Log($"monitor hidden {++resumed} {state}");
                if (resumed!=paused+1 || !window.IsVisible || owner.PauseSharedScreen!=null || !state.StartsWith("已暂停"))
                    continue;
                var buttons=controls.OfType<Button>().Where(b=>b.IsEffectivelyVisible && b.IsEffectivelyEnabled).ToArray();
                if (window.ClientSize!=new Size(446,192) || !window.Topmost) throw new IOException($"Controller {window.ClientSize}");
                foreach (var (id,title) in new[] { ("pause","继续"),("save","停止并保存") })
                {
                    var b=buttons.Single(c=>c.Name==id && c.Content as string==title);
                    var at=b.TranslatePoint(new Point(b.Bounds.Width/2,b.Bounds.Height/2),window)!.Value;
                    Log($"monitor action {id} {Math.Round(at.X)} {Math.Round(at.Y)}");
                }
                if (Environment.GetEnvironmentVariable("FLYPIN_MONITOR_CUE_GUIDE")=="1" && paused==0)
                {
                    var draw=buttons.Single(c=>c.Content as string=="标注");
                    var at=draw.TranslatePoint(new Point(draw.Bounds.Width/2,draw.Bounds.Height/2),window)!.Value;
                    Log($"monitor action draw {Math.Round(at.X)} {Math.Round(at.Y)}");
                }
                if (Environment.GetEnvironmentVariable("FLYPIN_MONITOR_DUAL_INK")=="1" && paused==0)
                {
                    var prompts=buttons.Single(c=>c.Content as string=="提示…");
                    var at=prompts.TranslatePoint(new Point(prompts.Bounds.Width/2,prompts.Bounds.Height/2),window)!.Value;
                    Log($"monitor action prompts {Math.Round(at.X)} {Math.Round(at.Y)}");
                }
                await Task.Delay(180);
                if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_MONITOR_INK")=="1")
                {
                    if (Environment.GetEnvironmentVariable("FLYPIN_MONITOR_DUAL_INK")=="1")
                        Log(RecordingBarLayout.Verify(window,"继续",quick:true));
                    var panel=window.GetVisualDescendants().OfType<Canvas>().Single(c=>c.Name=="recordingInkTools");
                    if (!panel.IsEffectivelyVisible || !panel.IsEffectivelyEnabled || panel.Children.Count!=11)
                        throw new IOException("RecordingInlineInk not available on the paused bar");
                    foreach (var b in panel.Children.OfType<Button>())
                    {
                        var id=AutomationProperties.GetAutomationId(b);
                        var at=b.TranslatePoint(new Point(b.Bounds.Width/2,b.Bounds.Height/2),window)!.Value;
                        if (!b.IsEffectivelyVisible || at.X<0 || at.X>=446 || at.Y<0 || at.Y>=192)
                            throw new IOException("Missing inline tool "+id);
                        Log($"inline {resumed} {id} {Math.Round(at.X)} {Math.Round(at.Y)} {b.Bounds.Width} {b.Bounds.Height} " +
                            $"enabled={b.IsEffectivelyEnabled} active={b.Classes.Contains("accent")}");
                        if (resumed==1) b.Click+=(_,_)=>Log($"inline clicked {id}");
                    }
                }
                using var image=new RenderTargetBitmap(new PixelSize(446,192),new Vector(96,96));
                image.Render(window);
                image.Save(Path.Combine(AppContext.BaseDirectory,"ink-bar.png"),new PngBitmapEncoderOptions());
                Log($"monitor paused {++paused} {state}");
            }
        }
        catch(Exception e) { Log("monitor error "+e.Message); }
    }

    private static async Task ObserveSharedInk(Window window)
    {
        bool manual = Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_CUES")=="1" ||
            Environment.GetEnvironmentVariable("FLYPIN_MONITOR_CUE_GUIDE")=="1";
        bool board = window is RecordingInkBoard;
        string name = board ? "board" : "bar";
        try
        {
            await Task.Delay(330);
            var controls = window.GetVisualDescendants().OfType<Control>().ToArray();
            if (!board)
            {
                var status = controls.OfType<TextBlock>().Single(c=>c.Name=="recordingStatus");
                var save = controls.OfType<Button>().Single(c=>c.Name==(manual ? "stop" : "save"));
                for (int i=0;i<100 && window.IsVisible && (!save.IsEffectivelyEnabled ||
                    status.Text?.StartsWith("录制中")!=true);i++) await Task.Delay(110);
                if (!save.IsEffectivelyEnabled || !window.IsVisible || status.Text?.StartsWith("录制中")!=true)
                    throw new IOException("Worker not ready "+status.Text);
                await Task.Delay(180);
            }
            Point At(Control c,Point p) => c.TranslatePoint(p,window) ?? throw new IOException("Detached "+c.Name);
            foreach (var button in controls.OfType<Button>().Where(b=>b.IsEffectivelyVisible))
            {
                string? id = board ? AutomationProperties.GetAutomationId(button)
                    : button.Content as string=="标注" ? "draw" : button.Name;
                if (manual && board)
                    id = (button.Content as string) switch
                    {
                        "左键提示"=>"ink-left","右键提示"=>"ink-right","插入按键提示"=>"ink-key",_=>id
                    };
                if (id==null || !(board ? id.StartsWith("ink") : id is "draw" or "save" || manual && id is "pause" or "stop")) continue;
                if (manual && id=="pause")
                    button.PropertyChanged+=(_,e)=>{
                        if (e.Property==ContentControl.ContentProperty) Log($"cue state {button.Content}");
                    };
                var at = At(button,new Point(button.Bounds.Width/2,button.Bounds.Height/2));
                Log($"ink button {id} {Math.Round(at.X)} {Math.Round(at.Y)} {Math.Round(button.Bounds.Width)} " +
                    $"{Math.Round(button.Bounds.Height)} enabled={button.IsEffectivelyEnabled} active={button.Classes.Contains("accent")}");
                button.Click += (_,_) => Log($"ink clicked {id}");
            }
            if (board)
            {
                var surface = controls.OfType<Viewbox>().Select(v=>v.Child).OfType<Grid>()
                    .Single(g=>g.Children.Count==3 && g.Children[0] is Image && g.Children[1] is Image);
                var first = At(surface,default);
                var last = At(surface,new Point(surface.Bounds.Width,surface.Bounds.Height));
                Log(FormattableString.Invariant($"ink canvas {first.X} {first.Y} {last.X} {last.Y} {surface.Bounds.Width} {surface.Bounds.Height}"));
                if (manual)
                {
                    var choices=controls.OfType<ComboBox>().Single(c=>c.SelectedItem as string=="Ctrl+C");
                    if (!choices.IsEffectivelyVisible || !choices.IsEffectivelyEnabled ||
                        choices.Items.Count!=38 || choices.Items.Cast<string>().Any(s=>s.Length==1))
                        throw new IOException("Missing fixed cue choices");
                    Log("cue fixed Ctrl+C");
                    if (Environment.GetEnvironmentVariable("FLYPIN_PAUSED_CUES")=="1" ||
                        Environment.GetEnvironmentVariable("FLYPIN_PENDING_RING")=="1")
                    {
                        var center=At(choices,new Point(choices.Bounds.Width/2,choices.Bounds.Height/2));
                        Log($"cue menu {Math.Round(center.X)} {Math.Round(center.Y)}");
                        choices.SelectionChanged+=(_,_)=>Log($"cue selected {choices.SelectedItem}");
                        var footer=((Grid)window.Content!).Children.OfType<TextBlock>().Single();
                        footer.PropertyChanged+=(_,e)=>{
                            if (e.Property==TextBlock.TextProperty) Log($"cue footer {footer.Text}");
                        };
                    }
                }
                else window.AddHandler(KeyDownEvent,(_,e)=>Log($"ink key {e.Key}"),RoutingStrategies.Tunnel,true);
                window.PropertyChanged += (_,e) => {
                    if (e.Property==IsVisibleProperty && !window.IsVisible)
                    {
                        if (Environment.GetEnvironmentVariable("FLYPIN_PENDING_RING")=="1")
                            Log($"cue pending on hide {((RecordingInkBoard)window).InsertingCue}");
                        Log("ink board hidden");
                    }
                };
            }
            using var image = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize,1),new Vector(96,96));
            image.Render(window);
            image.Save(Path.Combine(AppContext.BaseDirectory,$"ink-{name}.png"),new PngBitmapEncoderOptions());
            Log($"ink {name} ready");
        }
        catch (Exception e) { Log($"ink {name} error {e.Message}"); }
    }

    private static async Task ObserveRecordDialog(RecordingOptions dialog)
    {
        try
        {
            await Task.Delay(350);
            var fields = dialog.GetVisualDescendants().OfType<Control>().Where(c => c.Name != null).ToArray();
            T Field<T>(string name) where T:Control => fields.OfType<T>().Single(c => c.Name == name);
            var body = Field<Border>("recordingBody");
            var cancel = Field<Button>("cancel");
            var start = Field<Button>("start");
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_CUES")=="1")
            {
                var cues=Field<CheckBox>("inputCues");
                if (cues.IsChecked!=false || !cues.IsEffectivelyEnabled || !cues.IsEffectivelyVisible ||
                    dialog.SupportsCommands || dialog.Clicks || cues.Content as string!="显示点击和快捷键提示（仅实时标注画布）" ||
                    AutomationProperties.GetHelpText(cues)?.Contains("其他窗口不显示")!=true)
                    throw new IOException("Wayland board-only option mismatch");
                start.Click+=(_,_)=>Log($"cue automatic {dialog.Clicks}");
                Log("cue option board only");
            }
            cancel.Click += (_,_) => Log("options cancel clicked");
            start.Click += (_,_) => Log("options start clicked");
            if (Environment.GetEnvironmentVariable("CLOCK_CAMERA_UI")=="1")
            {
                var camera=Field<ComboBox>("cameraDevice");
                camera.DropDownOpened+=(_,_)=>Log($"camera opened {camera.ItemCount}");
                camera.DropDownClosed+=(_,_)=>Log($"camera closed {dialog.Camera} corner={dialog.Corner}");
                start.Click+=(_,_)=>Log($"camera start {dialog.Camera} corner={dialog.Corner} audio={dialog.Source}");
            }
            string[] names = ["systemAudio","microphone","systemAudioDevice","microphoneDevice",
                "loadCameras","cameraCorner","inputCues","quick","cancel","start"];
            foreach (string name in names)
            {
                var c = Field<Control>(name);
                var at = c.TranslatePoint(default,body) ?? throw new IOException($"Detached {name}");
                Log($"field {name} {Math.Round(at.X)} {Math.Round(at.Y)} {Math.Round(c.Bounds.Width)} " +
                    $"{Math.Round(c.Bounds.Height)} visible={c.IsEffectivelyVisible}");
            }
            var point = cancel.TranslatePoint(new Point(cancel.Bounds.Width/2,cancel.Bounds.Height/2),dialog)
                ?? throw new IOException("Detached cancel");
            if (Environment.GetEnvironmentVariable("FLYPIN_REVOKE_AUDIO_UI")=="1")
            {
                var box=Field<CheckBox>("systemAudio");
                if (!box.IsEffectivelyEnabled || !box.IsEffectivelyVisible || box.IsChecked!=false)
                    throw new IOException("Expected available system audio, initially off");
                var toggle=box.TranslatePoint(new Point(10,box.Bounds.Height/2),dialog)
                    ?? throw new IOException("Detached system audio");
                Log($"audio toggle {Math.Round(toggle.X-point.X)} {Math.Round(toggle.Y-point.Y)}");
                start.Click+=(_,_)=>Log($"audio start {dialog.Source} noCamera={dialog.Camera==null}");
            }
            if (Environment.GetEnvironmentVariable("FLYPIN_MONITOR_CUE_GUIDE")=="1")
            {
                var cues=Field<CheckBox>("inputCues");
                var label=cues.GetVisualDescendants().OfType<TextBlock>().Single();
                var help=AutomationProperties.GetHelpText(cues) ?? "";
                if (cues.IsChecked!=false || cues.IsEffectivelyEnabled || !cues.IsEffectivelyVisible ||
                    dialog.SupportsCommands || dialog.Clicks || label.Text!="共享屏幕不自动提示点击和按键，暂停后可手动添加" ||
                    !label.IsEffectivelyVisible || label.Bounds.Width<=0 || label.TextLayout.TextLines.Count()!=1 ||
                    label.TextLayout.TextLines.Any(l=>l.HasCollapsed) || !help.Contains("不采集其他窗口") ||
                    !help.Contains("重新打开 FlyPin 暂停") || !help.Contains("提示…") || !help.Contains("标注") ||
                    !help.Contains("继续录制时显示"))
                    throw new IOException("Monitor manual cue guide missing, clipped or enabled");
                Log($"monitor manual cues disabled width={label.Bounds.Width} {label.Text}");
            }
            if (Environment.GetEnvironmentVariable("FLYPIN_WAYLAND_MONITOR")=="1")
                Log("monitor hint "+Field<TextBlock>("deviceNotice").Text);
            bool defaults = dialog.Source==0 && dialog.Camera==null && dialog.Corner==0 && !dialog.Clicks &&
                dialog.FastPath==null && !Field<ComboBox>("cameraDevice").IsVisible &&
                !Field<ComboBox>("cameraCorner").IsEnabled &&
                new[] { "systemAudio","microphone","inputCues","quick" }.All(n => Field<CheckBox>(n).IsChecked==false) &&
                new[] { "systemAudioDevice","microphoneDevice" }.All(n =>
                    Field<ComboBox>(n) is { IsEnabled:false,SelectedIndex:0 }) &&
                !string.IsNullOrWhiteSpace(Field<TextBlock>("deviceNotice").Text) &&
                Field<Button>("loadCameras").Content as string=="选择摄像头…" &&
                (Field<CheckBox>("quick").Content as string)?.StartsWith("快速 MP4")==true &&
                start is { IsEnabled:true,IsDefault:true,Content:"开始录制" } &&
                cancel is { IsEnabled:true,IsCancel:true,Content:"取消" };
            bool fixedDialog = dialog.Title=="录制选项" && !dialog.CanResize && !dialog.CanMaximize &&
                !dialog.CanMinimize && dialog.IsVisible && dialog.PlatformImpl?.GetType().Assembly.GetName().Name=="Avalonia.Wayland";
            using var image = new RenderTargetBitmap(PixelSize.FromSize(dialog.ClientSize,1),new Vector(96,96));
            image.Render(dialog);
            image.Save(Path.Combine(AppContext.BaseDirectory,"record-options.png"),new PngBitmapEncoderOptions());
            Log($"options ready {Math.Round(point.X)} {Math.Round(point.Y)} size={image.PixelSize.Width}x{image.PixelSize.Height} " +
                $"body={Math.Round(body.Bounds.Width)}x{Math.Round(body.Bounds.Height)} defaults={defaults} fixed={fixedDialog}");
        }
        catch (Exception ex) { Log($"options error {ex.Message}"); }
    }
}

public partial class SaveWindow
{
    internal (Button Button,PixelRect? Selection) RecordingWorkbench() =>
        (workbenchCommands["长截图 / 录屏…"],CurrentReviewAnchor()?.Selection);
    internal void ObserveRecordingNotice() =>
        Message.PropertyChanged += (_,e) => {
            if (e.Property==TextBlock.TextProperty && Message.Text?.Contains("按 R 重新框选")==true)
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"wayland-input.txt"),"workbench redraw advised\n");
        };
}
