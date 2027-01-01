using Avalonia;
using Tmds.DBus.Protocol;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private static void CheckCastGeometry(string output)
    {
        static VariantValue Pair(int a,int b) => VariantValue.Struct(VariantValue.Int32(a),VariantValue.Int32(b));
        var props = new Dictionary<string,VariantValue> {
            ["position"]=Pair(-1280,-200), ["size"]=Pair(1280,720)
        };
        var monitor = CastMonitor.Read(1,props) ?? throw new IOException("Missing monitor metadata");
        var area = new PixelRect(-1920,-300,1920,1080);
        var primary = new PixelRect(0,0,1280,800);
        if (monitor.Match([(primary,1),(area,1.5)])?.Area!=area ||
            monitor.Match([(primary,1)])!=null || monitor.Match([(area,1.5),(area,1.5)])!=null ||
            CastMonitor.Read(2,props)!=null || CastMonitor.Read(null,props)!=null)
            throw new IOException("Incorrect monitor identity");
        props["position"] = VariantValue.String("wrong");
        if (CastMonitor.Read(1,props)!=null) throw new IOException("Malformed position accepted");
        props["position"] = Pair(0,0);
        props["size"] = Pair(-1,0);
        if (CastMonitor.Read(1,props)!=null) throw new IOException("Invalid size accepted");
        props.Remove("size");
        if (CastMonitor.Read(1,props)!=null) throw new IOException("Missing size accepted");
        if (CastMonitor.Map(area,new(1280,720),new(1,3,12,8))!=new PixelRect(-1919,-296,19,13) ||
            CastMonitor.Map(area,new(720,1280),new(1,3,12,8))!=null ||
            CastMonitor.Map(area,new(1280,720),new(1279,3,12,8))!=null ||
            CastMonitor.Map(primary,new(320,200),new(32,20,192,110))!=new PixelRect(128,80,768,440))
            throw new IOException("Incorrect stream to screen mapping");
        if (ScrollToolbar.Placement(primary,new(100,150,700,559),1,514,90)!=new PixelPoint(100,48) ||
            ScrollToolbar.Placement(new(0,0,500,900),new(0,0,200,200),1)!=null ||
            ScrollToolbar.Placement(primary,primary,1)!=null)
            throw new IOException("Toolbar exceeds monitor or selection");
        File.WriteAllText(Path.Combine(output,"cast-geometry.txt"),
            "PASS negative origin, fractional scale, invalid properties, rotated frame, bounds and toolbar height");
    }

    // Inject a size transition at the decoded-frame boundary. The underlying
    // portal session, frame source, encoder, toolbar and recovery stay real.
    private sealed class ResizeCast(WindowCast source) : IRecordingCast
    {
        public volatile bool Changed;
        public CastMonitor? Monitor => source.Monitor;
        public bool HideRecordingControls => source.HideRecordingControls;
        public CancellationToken Revoked => source.Revoked;
        public ValueTask DisposeAsync() => source.DisposeAsync();
        public Task<SkiaSharp.SKBitmap?> Read(bool first, CancellationToken cancel) =>
            Changed ? Task.FromResult<SkiaSharp.SKBitmap?>(new SkiaSharp.SKBitmap(384, 240,
                SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque)) : source.Read(first, cancel);
    }

    internal async Task VerifyWindowRecording(string folder, bool interrupt, bool resize, bool silentRetry = false)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !Record.IsVisible || !DesktopCapture.UsesPortal) throw new IOException("Missing portal recorder");
        Folder.Text = folder;
        bool shellStop = interrupt && Environment.GetEnvironmentVariable("FLYPIN_GNOME_CAST_STOP") == "1" &&
            OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") == "flypin-test";
        bool service = !silentRetry && Environment.GetEnvironmentVariable("FLYPIN_CAST_SERVICE") == "1";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(service || shellStop ? 48 : 24));
        async Task Signal(string name)
        {
            File.WriteAllText(Path.Combine(folder, name), "");
            while (!File.Exists(Path.Combine(folder, name + ".done"))) await Task.Delay(50, limit.Token);
        }
        ResizeCast? test = null;
        async Task RunResize()
        {
            await using var stream = new ResizeCast(await WindowCast.Open(limit.Token)
                ?? throw new IOException("Missing portal stream"));
            test = stream;
            using var first = await stream.Read(true, limit.Token) ?? throw new IOException("Missing frame");
            await RecordingToolbar.Run(this, new(0,0,320,200), new(32,20,192,110), 1, folder, stream, first, false);
        }
        var capture = resize ? RunResize() : Capture(select: size =>
        {
            if (shellStop) File.WriteAllText(Path.Combine(folder, "stream"), $"{size.Width}x{size.Height}");
            if (size != new PixelSize(320, 200) && !(shellStop && size == new PixelSize(1600, 1000)))
                throw new IOException($"Wrong stream size {size}");
            return new PixelRect(32, 20, 192, 110);
        }, record: true);
        async Task<Button> Find(string title, bool enabled = true)
        {
            while (true)
            {
                await Task.Delay(40, limit.Token);
                if (capture.IsCompleted) { await capture; throw new IOException("Recorder closed early"); }
                var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin · 录屏");
                if (bar == null || !bar.IsVisible) continue;
                var button = bar.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.Content as string == title && (!enabled || b.IsEffectivelyEnabled));
                if (button != null) return button;
            }
        }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int audio = 0;
        if (!silentRetry && Environment.GetEnvironmentVariable("FLYPIN_CAST_TONES") is string option)
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") != "private-test" ||
                !RecordingHost.Fixture || !RecordingHost.PortalAudio ||
                Environment.GetEnvironmentVariable("PULSE_SERVER") != $"unix:{runtime}/pulse/native" ||
                !int.TryParse(option, out audio) || audio is < 1 or > 3)
                throw new IOException("Private audio fixture required");
        }
        var options = await ChooseRecordingFixture(desktop,capture,audio,audio == 3 ? 1 : 0,0,limit.Token);
        if (silentRetry && !options.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("音频服务不可用") == true))
            throw new IOException("Missing retry notice");
        Click(options.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "start"));
        await Find("暂停");
        if (audio == 3 && Environment.GetEnvironmentVariable("FLYPIN_CAST_ROUTE") == "1")
        {
            await Find("重试系统声·关麦");
            await Find("关闭麦克风");
        }
        await Task.Delay(1350);
        if (service && audio > 0)
        {
            await Signal("offline");
            await Find(audio == 1 ? "系统声断开" : audio == 2 ? "麦克风断开" : "双路断开", false);
            await Task.Delay(1800, limit.Token);
            await Signal("online");
            await Find(audio == 1 ? "系统声音" : "关闭麦克风", false);
            await Task.Delay(2200, limit.Token);
        }
        if (audio >= 2)
        {
            Click(await Find("关闭麦克风"));
            await Find("开启麦克风");
            await Task.Delay(1200);
        }
        if (!shellStop)
        {
            Click(await Find("暂停"));
            var resume = await Find("继续");
            File.WriteAllText(Path.Combine(folder, "paused"), "");
            await Task.Delay(1100);
            File.WriteAllText(Path.Combine(folder, "resume"), "");
            await Task.Delay(400);
            Click(resume);
            await Find("暂停");
            await Task.Delay(1300);
        }
        if (audio >= 2)
        {
            Click(await Find("开启麦克风"));
            await Find("关闭麦克风");
            await Task.Delay(1600);
        }
        if (interrupt)
        {
            File.WriteAllText(Path.Combine(folder, "stop"), "");
            var bar = desktop.Windows.Single(w => w.Title == "FlyPin · 录屏");
            while (!bar.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.Name == "recordingStatus" && t.Text?.StartsWith("共享已结束") == true))
                await Task.Delay(40,limit.Token);
            if ((await Find("继续",false)).IsEffectivelyEnabled || (await Find("重录",false)).IsEffectivelyEnabled)
                throw new IOException("Revoked session can still start recording");
            if (shellStop)
            {
                if (RecordingRecovery.FindAvailable(folder) is not [{ Complete:1, Pending:0 }])
                    throw new IOException("Expected one sealed clip after GNOME stopped sharing");
                File.WriteAllText(Path.Combine(folder, "sealed"), "session ended, resume and restart disabled, one complete clip");
            }
        }
        if (resize)
        {
            var bar = desktop.Windows.Single(w => w.Title == "FlyPin · 录屏");
            test!.Changed = true;
            var retry = await Find("继续");
            if (!bar.IsVisible || !bar.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.Name == "recordingStatus" && t.Text?.StartsWith("共享尺寸已改变") == true))
                throw new IOException("Resize did not retain the paused controls");
            Click(retry);
            if (await Find("继续") != retry || RecordingRecovery.FindAvailable(folder)
                is not [{ Complete:2, Pending:0 }])
                throw new IOException("Resize lost a clip or started an unconfirmed third clip");
        }
        Click(await Find("停止并剪辑"));
        await CheckRecordingEditor(desktop,capture,folder,limit.Token);
        await capture.WaitAsync(limit.Token);
        if (!IsVisible || desktop.Windows.Any(w => w.Title == "FlyPin · 录屏"))
            throw new IOException("Window recording did not release toolbar");
        if (service && audio > 0)
        {
            await Signal("silent");
            await VerifyWindowRecording(Directory.CreateDirectory(Path.Combine(folder, "retry")).FullName,
                false, false, silentRetry: true);
            await Signal("restore");
        }
        if (resize)
        {
            // Reopen through the regular selection path in this same editor.
            string retry = Directory.CreateDirectory(Path.Combine(folder, "retry")).FullName;
            await VerifyWindowRecording(retry, false, false);
        }
    }

    internal async Task VerifyWindowReview(string folder)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !DesktopCapture.UsesPortal) throw new IOException("Missing portal session");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var history = Path.Combine(Portable.Data, "history");
        var follow = WindowReview.Run(this, null, history, timeout.Token);
        async Task<Window> Visible(string name)
        {
            while (true)
            {
                await Task.Delay(50, timeout.Token);
                if (follow.IsCompleted) { await follow; throw new IOException("Stopped before " + name); }
                if (desktop.Windows.FirstOrDefault(w => w.Title == name && w.IsVisible) is { } found)
                    return found;
            }
        }
        var picker = await Visible("选择截图区域");
        picker.RaiseEvent(new Avalonia.Input.KeyEventArgs {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter
        });
        var panel = await Visible("FlyPin · 正在跟随窗口");
        File.WriteAllText(Path.Combine(folder, "next"), "");
        await Task.Delay(750, timeout.Token);
        panel.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "复拍并对照" && b.IsEnabled)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var viewer = (ReviewViewer)await Visible("FlyPin · 复拍对照");
        while (!viewer.Ready) await Task.Delay(50, timeout.Token);
        if (viewer.Regions.Length == 0) throw new IOException("No change detected");
        File.WriteAllText(Path.Combine(folder, "stop"), "");
        await follow.WaitAsync(timeout.Token);
        if (panel.IsVisible || viewer.IsVisible || Directory.GetFiles(history).Length != 2)
            throw new IOException("Review session leaked after revocation");
    }

    internal async Task VerifyWindowScroll(string folder, bool revoke)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Desktop required");
#if WAYLAND_SCROLL_POINTER
        if (!revoke && Environment.GetEnvironmentVariable("FLYPIN_SCROLL_CURSOR") is { } mode)
        {
            await VerifyWindowScrollPointer(desktop,folder,mode);
            return;
        }
#endif
        bool retain=revoke && Environment.GetEnvironmentVariable("FLYPIN_SCROLL_RETAIN")=="1";
        if (retain && (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" || !HasWaylandWindow ||
            Environment.GetEnvironmentVariable("DISPLAY")!=null || Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="scroll-revoke"))
            throw new IOException("A private Wayland desktop is required");
        if (!WindowSharing.IsVisible || WindowSharing.IsChecked == true) throw new IOException("Sharing must be opt-in");
        WindowSharing.IsChecked = true;
        var original = source;
        var capture = Capture(select: size => new PixelRect(0, 0, size.Width, size.Height), horizontal: false);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(retain ? 35 : 15));
        foreach (int offset in new[] { 0, 48, 112, 176, 240 })
        {
            while (true)
            {
                await Task.Delay(40, limit.Token);
                if (capture.IsCompleted) { await capture; throw new IOException("Toolbar exited early"); }
                var bar = desktop.Windows.SingleOrDefault(w => w.Title == "FlyPin 滚动截图");
                if (bar == null || !bar.IsVisible) continue;
                var controls = bar.GetVisualDescendants().ToArray();
                if (offset != 0 && !controls.OfType<TextBlock>().Any(t =>
                    t.Text == $"320 × {200 + offset}" && Avalonia.Automation.AutomationProperties.GetHelpText(t) == $"已拼接 {200 + offset} px")) continue;
                if (revoke && (!retain || offset==112) || offset == 240)
                {
                    if (revoke)
                    {
                        File.WriteAllText(Path.Combine(folder, "stop"), "");
                        // In the original case cancel immediately on revocation.
                        // The retained case waits for a real click after two appends.
                        while (bar.Title != "FlyPin · 长截图已停止" && !capture.IsCompleted)
                            await Task.Delay(40, limit.Token);
                        if (capture.IsCompleted || !controls.OfType<TextBlock>().Any(t => t.Text?.StartsWith("共享已结束") == true) ||
                            !controls.OfType<Button>().Any(b => b.Name == "done" && b.IsEnabled))
                            throw new IOException("No retained scroll result after revocation");
                    }
                    if (retain)
                    {
                        await Task.Delay(300,limit.Token);
                        var current=bar.GetVisualDescendants().OfType<Control>().ToArray();
                        T Field<T>(string name) where T:Control=>current.OfType<T>().Single(c=>c.Name==name);
                        var done=Field<Button>("done");
                        var message=Field<TextBlock>("progress");
                        if (!bar.IsVisible || !message.IsEffectivelyVisible ||
                            message.Text!="共享已结束 · 已保留 312 px，可保存或完成" ||
                            Field<TextBlock>("dimensions").Text!="320 × 312" ||
                            Field<CheckBox>("auto").IsVisible || Field<Button>("restart").IsEffectivelyEnabled ||
                            Field<ComboBox>("direction").IsEffectivelyEnabled ||
                            current.OfType<Button>().Any(b=>b.Content is "下一帧" && b.IsVisible) ||
                            !Field<Button>("saveLong").IsEffectivelyEnabled || !done.IsEffectivelyEnabled)
                            throw new IOException("Retained command state incorrect "+message.Text);
                        var at=done.TranslatePoint(new Point(done.Bounds.Width/2,done.Bounds.Height/2),bar)!.Value;
                        done.Click+=(_,_)=>File.WriteAllText(Path.Combine(folder,"clicked"),"done");
                        using var surface=new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(bar.ClientSize,1),new Vector(96,96));
                        surface.Render(bar);
                        surface.Save(Path.Combine(folder,"bar.png"),new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                        File.WriteAllText(Path.Combine(folder,"ready"),$"{Math.Round(at.X)} {Math.Round(at.Y)}");
                    }
                    else controls.OfType<Button>().Single(b => b.Name == (revoke ? "closeLong" : "done"))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await capture.WaitAsync(limit.Token);
                    if (revoke && !retain && source != original) throw new IOException("Revoked scroll replaced editor content");
                    if (retain && (source == original || source is not { Width:320,Height:312 }))
                        throw new IOException("Retained capture not restored in editor");
                    if (!IsVisible || desktop.Windows.Contains(bar)) throw new IOException("Editor not restored");
                    Folder.Text = folder;
                    Stem.Text = "scroll";
                    Format.SelectedIndex = 0;
                    await pendingPreview;
                    WriteImage();
                    return;
                }
                File.WriteAllText(Path.Combine(folder, $"seen-{offset}"), "");
                break;
            }
        }
    }

    private static async Task CheckVideoPin(PinWindow pin,Task session,string folder,CancellationToken cancel)
    {
        using var trace=new StreamWriter(Path.Combine(folder,"pin.csv"));
        using var counts=new StreamWriter(Path.Combine(folder,"updates.csv"));
        while (!File.Exists(Path.Combine(folder,"stop")))
        {
            if (session.IsCompleted || !pin.IsLive) throw new IOException("Video pin stopped unexpectedly");
            using var frame=SkiaSharp.SKBitmap.Decode(pin.LivePng());
            if (frame.Width!=96 || frame.Height!=64) throw new IOException("Wrong video pin size");
            var pixels=frame.Pixels;
            // Allow for limited-range H.264 YUV conversion. Test every pixel.
            string color=pixels.All(p=>p.Red<24 && p.Green>230 && p.Blue<24 && p.Alpha==255) ? "green"
                : pixels.All(p=>p.Red<24 && p.Green<24 && p.Blue>230 && p.Alpha==255) ? "blue" : "other";
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            trace.WriteLine($"{now},{color},{pixels[0]}");
            counts.WriteLine($"{now},{pin.LiveReplacements},{pin.LiveDuplicates}");
            await Task.Delay(100,cancel);
        }
        var last=pin.LivePng();
        pin.RaiseEvent(new Avalonia.Input.KeyEventArgs {
            RoutedEvent=Avalonia.Input.InputElement.KeyDownEvent, Key=Avalonia.Input.Key.F
        });
        await session.WaitAsync(cancel);
        if (pin.IsLive || !pin.LivePng().SequenceEqual(last)) throw new IOException("Video freeze lost last frame");
        File.WriteAllBytes(Path.Combine(folder,"frozen.png"),last);
        pin.Close();
    }

    internal async Task VerifyLivePin(string folder,string mode)
    {
        if (mode=="--win-live-smoke" && Environment.GetEnvironmentVariable("FLYPIN_CHECK_BOUND_PIN")=="1")
        {
            await VerifyBoundPin(folder);
            return;
        }
        bool minimize=mode=="--cast-liveend-smoke" &&
            Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_MINIMIZE")=="1";
        if (minimize && (!OperatingSystem.IsLinux() || !HasWaylandWindow || !PortalMonitor.SupportsWindow ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("DISPLAY")!=null ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="flypin-test"))
            throw new IOException("Private GNOME window reader required");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(mode=="--win-live-smoke" || minimize ? 65 : 18));
        if (mode=="--cast-livecancel-smoke")
        {
            bool picked=false;
            await ShareWindowPin(_=>{ picked=true; return null; }).WaitAsync(timeout.Token);
            if (!picked || pins.Count!=0 || capturing) throw new IOException("Selection cancellation did not clean up");
            return;
        }
        bool video=mode=="--win-live-smoke" && Environment.GetEnvironmentVariable("FLYPIN_EDGE_VIDEO")=="1";
        bool edge=video || (mode=="--win-live-smoke" && Environment.GetEnvironmentVariable("FLYPIN_EDGE_RECOVERY")=="1");
        Task Begin()=>ShareWindowPin(size=>edge ? new PixelRect(size.Width/2-48,size.Height/2-32,96,64)
            : size==new PixelSize(320,200)
            ? new PixelRect(32,20,192,110) : throw new IOException("Wrong live window extent"));
        async Task ChooseFixture(Task task,string? block=null)
        {
            string? token=Environment.GetEnvironmentVariable("FLYPIN_LIVE_FIXTURE");
            if (!OperatingSystem.IsWindows() || !Guid.TryParseExact(token,"N",out _))
                throw new IOException("A unique Windows fixture is required");
            while (true)
            {
                if (task.IsCompleted) { await task; throw new IOException("No local window picker"); }
                if (OwnedWindows.FirstOrDefault(w=>w.Title=="实时窗口贴图 · 选择窗口") is Window dialog)
                {
                    var list=dialog.GetVisualDescendants().OfType<ListBox>().Single();
                    string prefix=edge ? "FlyPin-Edge-"+token+" " : "FlyPin-test-"+token+"   ·   ";
                    var title=list.Items.Cast<string>().SingleOrDefault(n=>n.StartsWith(prefix,StringComparison.Ordinal));
                    if (title==null) throw new IOException("Private fixture unavailable");
                    if (block!=null) await BlockSource(block);
                    list.SelectedItem=title;
                    dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="选择区域")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    break;
                }
                await Task.Delay(60,timeout.Token);
            }
        }
        bool stall=mode=="--win-live-smoke" && Environment.GetEnvironmentVariable("FLYPIN_LIVE_STALL")=="1";
        async Task BlockSource(string name)
        {
            File.WriteAllText(Path.Combine(folder,name+".arm"),"");
            while (!File.Exists(Path.Combine(folder,name+".blocked"))) await Task.Delay(25,timeout.Token);
        }
        if (stall)
        {
            foreach (string stage in new[]{"escape","timeout"})
            {
                var attempt=Begin();
                await ChooseFixture(attempt,stage);
                var watch=System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(400,timeout.Token);
                if (attempt.IsCompleted) { await attempt; throw new IOException("First frame was not blocked in "+stage); }
                if (!capturing || !IsVisible || !IsEnabled)
                    throw new IOException($"Editor unavailable during {stage} capturing {capturing} visible {IsVisible} enabled {IsEnabled} pins {pins.Count} status {Message.Text}");
                if (stage=="escape")
                    RaiseEvent(new Avalonia.Input.KeyEventArgs {
                        RoutedEvent=Avalonia.Input.InputElement.KeyDownEvent, Key=Avalonia.Input.Key.Escape
                    });
                try { await attempt.WaitAsync(timeout.Token); throw new IOException("Unexpected first frame"); }
                catch (OperationCanceledException) when (stage=="escape" && !timeout.IsCancellationRequested) { }
                catch (IOException ex) when (stage=="timeout" && ex.Message=="读取窗口画面超时。") { }
                long ms=watch.ElapsedMilliseconds;
                if ((stage=="timeout" ? ms is <7500 or >11000 : ms>3000) ||
                    choosingLive!=null || capturing || pins.Count!=0 || !IsVisible || !IsEnabled ||
                    OwnedWindows.Any(w=>w.IsVisible))
                    throw new IOException($"Failed to recover from {stage} in {ms}ms");
                File.WriteAllText(Path.Combine(folder,stage+".done"),ms.ToString());
                while (!File.Exists(Path.Combine(folder,stage+".released"))) await Task.Delay(25,timeout.Token);
            }
        }
        var task=Begin();
        if (mode=="--win-live-smoke") await ChooseFixture(task);
        if (edge)
        {
            while (pins.Count==0 && !task.IsCompleted) await Task.Delay(40,timeout.Token);
            if (task.IsCompleted) { await task; throw new IOException("Edge session ended early"); }
            var livePin=pins.Single();
            var menu=((Border)livePin.Content!).ContextMenu!;
            var more=menu.Items.OfType<MenuItem>().Single(m=>m.Header as string=="更多操作");
            var focus=more.Items.OfType<MenuItem>().Single(m=>m.Header as string=="切回源窗口");
            if (!focus.IsVisible || !livePin.IsLive) throw new IOException("Missing source action");
            File.WriteAllText(Path.Combine(folder,"ready"),"");
            if (video)
            {
                await CheckVideoPin(livePin,task,folder,timeout.Token);
                return;
            }
            while (!File.Exists(Path.Combine(folder,"focus"))) await Task.Delay(40,timeout.Token);
            livePin.Activate();
            await Task.Delay(200,timeout.Token);
            File.WriteAllText(Path.Combine(folder,"active"),livePin.IsActive.ToString());
            if (!livePin.MatchesLiveSource) throw new IOException("Original source did not match");
            focus.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            File.WriteAllText(Path.Combine(folder,"clicked"),"");
            await Task.Delay(250,timeout.Token);
            if (Message.Text?.StartsWith("无法切回")==true) throw new IOException(Message.Text);
            int changes=0;
            SkiaSharp.SKColor? previous=null;
            while (changes<3)
            {
                if (task.IsCompleted) throw new IOException("Edge session ended during recovery");
                await Task.Delay(100,timeout.Token);
                using var pixels=SkiaSharp.SKBitmap.Decode(livePin.LivePng());
                var color=pixels.GetPixel(0,0);
                if (pixels.Width!=96 || pixels.Height!=64 || !pixels.Pixels.All(p=>p==color) ||
                    (color!=SkiaSharp.SKColors.Lime && color!=SkiaSharp.SKColors.Blue)) continue;
                if (previous!=null && previous!=color) changes++;
                previous=color;
            }
            livePin.RaiseEvent(new Avalonia.Input.KeyEventArgs {
                RoutedEvent=Avalonia.Input.InputElement.KeyDownEvent, Key=Avalonia.Input.Key.F
            });
            await task.WaitAsync(timeout.Token);
            if (focus.IsVisible || livePin.IsLive) throw new IOException("Stale source action");
            livePin.Close();
            return;
        }
        async Task<byte[]> WaitFor(SkiaSharp.SKColor expected)
        {
            while (true)
            {
                if (task.IsCompleted) { await task; throw new IOException("Live session ended early"); }
                if (pins.SingleOrDefault() is { IsLive:true } p)
                {
                    byte[] png=p.LivePng();
                    using var decoded=SkiaSharp.SKBitmap.Decode(png);
                    if (decoded.Width!=192 || decoded.Height!=110) throw new IOException("Unexpected live crop");
                    if (decoded.Pixels.All(pixel=>pixel==expected)) return png;
                }
                await Task.Delay(80,timeout.Token);
            }
        }
        var initialFrame=await WaitFor(SkiaSharp.SKColors.Lime);
        if (minimize)
        {
            var target=pins.Single();
            bool manual=Environment.GetEnvironmentVariable("FLYPIN_GNOME_PIN_FREEZE")=="1";
            if (manual && Message.Text!="正在共享窗口，最小化可能继续共享。按 F 定格或关闭贴图可停止共享。")
                throw new IOException("Missing Wayland sharing warning: "+Message.Text);
            async Task SignalFromDesktop(string name)
            {
                while (!File.Exists(Path.Combine(folder,name))) await Task.Delay(40,timeout.Token);
            }
            File.WriteAllBytes(Path.Combine(folder,"before.png"),initialFrame);
            await SignalFromDesktop("minimized");
            if (manual)
            {
                var border=(Border)target.Content!;
                var menu=border.ContextMenu!;
                var item=menu.Items.OfType<MenuItem>().Single(i=>i.Header as string=="转为图片贴图");
                menu.Open(border);
                try
                {
                    while (!item.IsEffectivelyVisible || !item.IsEffectivelyEnabled || item.Bounds.Width<=0)
                        await Task.Delay(30,timeout.Token);
                    if (!target.IsLive || task.IsCompleted || !target.LivePng().SequenceEqual(initialFrame))
                        throw new IOException("Live pin changed before manual freeze");
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { if (menu.IsOpen) menu.Close(); }
                await task.WaitAsync(timeout.Token);
                if (item.IsVisible || capturing || choosingLive!=null)
                    throw new IOException("Freeze command did not release live pin");
            }
            // This interval bounds observation only. Never infer a frozen pin
            // from an absence of frames on an otherwise open stream.
            for (int i=0;i<80 && !task.IsCompleted;i++) await Task.Delay(50,timeout.Token);
            if (task.IsCompleted) await task;
            bool stopped=task.IsCompletedSuccessfully && target.IsVisible && !target.IsLive &&
                (manual ? Message.Text=="已停止窗口共享，保留最后一帧。" : Message.Text?.StartsWith("已保留最后一帧。")==true) &&
                initialFrame.SequenceEqual(target.LivePng());
            File.WriteAllBytes(Path.Combine(folder,"minimized.png"),target.LivePng());
            File.WriteAllText(Path.Combine(folder,"observed"),
                $"minimized live={target.IsLive} ended={task.IsCompleted} retained={stopped} message={Message.Text}");
            await SignalFromDesktop("restored");
            await Task.Delay(1200,timeout.Token);
            var restored=target.LivePng();
            File.WriteAllBytes(Path.Combine(folder,"restored.png"),restored);
            var after=$"restored live={target.IsLive} ended={task.IsCompleted} identical={initialFrame.SequenceEqual(restored)}";
            File.WriteAllText(Path.Combine(folder,"result"),after);
            bool frozen=stopped && !target.IsLive && target.IsVisible && initialFrame.SequenceEqual(restored);
            target.Close();
            await task.WaitAsync(timeout.Token);
            if (!frozen) throw new IOException("GNOME minimize did not retain a frozen live pin. "+after);
            return;
        }
        File.WriteAllText(Path.Combine(folder,"next"),"");
        var second=await WaitFor(SkiaSharp.SKColors.Blue);
        var pin=pins.Single();
        if (stall)
        {
            await BlockSource("freeze");
            await Task.Delay(400,timeout.Token);
        }
        if (mode=="--cast-liveend-smoke") File.WriteAllText(Path.Combine(folder,"stop"),"");
        else if (mode=="--cast-liveclose-smoke") pin.Close();
        else if (mode=="--cast-livehide-smoke") pin.GroupVisible(false,0);
        else pin.RaiseEvent(new Avalonia.Input.KeyEventArgs {
            RoutedEvent=Avalonia.Input.InputElement.KeyDownEvent, Key=Avalonia.Input.Key.F
        });
        await task.WaitAsync(timeout.Token);
        if (pin.IsLive) throw new IOException("Pin still live");
        if (stall) File.WriteAllText(Path.Combine(folder,"freeze.done"),"");
        if (mode=="--cast-liveclose-smoke")
        {
            if (pins.Count!=0) throw new IOException("Pin still registered");
        }
        else
        {
            if (mode=="--cast-livehide-smoke")
            {
                if (pin.IsVisible) throw new IOException("Pin did not hide");
                pin.GroupVisible(true,0);
            }
            if (!pin.IsVisible || !pin.LivePng().SequenceEqual(second)) throw new IOException("Lost final frame");
            File.WriteAllBytes(Path.Combine(folder,"frozen.png"),pin.LivePng());
            pin.Close();
        }
        if (Directory.Exists(Path.Combine(Portable.Data,"pin-prototype")))
            throw new IOException("Unexpected persistent pin");
    }
}
