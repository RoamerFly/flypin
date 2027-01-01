using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using FlyPin.Desktop;

internal class Program : Application
{
#if FLYPIN_DIAGNOSTICS
    private static readonly System.Diagnostics.Stopwatch Startup = new();
#endif

    private static DesktopActivation? activation;
    private static bool initialized;

    private static DesktopAction Command(string[] args) => args switch
    {
        ["--capture"] => DesktopAction.Capture,
        ["--capture-custom"] => DesktopAction.Custom,
        ["--capture-copy"] => DesktopAction.Copy,
        ["--pin-clipboard"] => DesktopAction.Pin,
        ["--restore-pin"] => DesktopAction.Restore,
        ["--close-pins"] => DesktopAction.ClosePins,
        _ => DesktopAction.Open
    };

    [STAThread]
    public static int Main(string[] args)
    {
#if FLYPIN_DIAGNOSTICS
        if (args is ["--recovery-smoke", var directory] &&
            Environment.GetEnvironmentVariable("FLYPIN_RESTORE_TEST") == "1")
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            if (!RecordingRecovery.Available) return 2;
            var session = RecordingRecovery.Find(directory).Single();
            try
            {
                if (Environment.GetEnvironmentVariable("FLYPIN_TEST_CANCEL_EXPORT") == "1")
                    return RecordingRecovery.CheckCancel(session).GetAwaiter().GetResult();
                RecordingRecovery.Export(session, false).GetAwaiter().GetResult();
            }
            catch (IOException error)
            {
                Console.Error.WriteLine(error.Message);
                return 5;
            }
            return 0;
        }
#endif
        if (args is ["--snap-controls"]) return DesktopCapture.RunControlWorker();
        if (args is ["--snap-boxes"]) return DesktopCapture.RunSnapWorker();
        if (args is ["--live-window-worker"])
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            if (OperatingSystem.IsMacOS()) return MacPointer.RunMacWindowWorker();
            if (OperatingSystem.IsWindows()) return DesktopCapture.RunWinWindowWorker();
            return OperatingSystem.IsLinux() ? DesktopCapture.RunWindowWorker() : 2;
        }
#if FLYPIN_DIAGNOSTICS
        if (OperatingSystem.IsLinux() && args is ["--probe-window-cast"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("FLYPIN_TEST_WHEEL")=="1" ? 32 : 8));
            try { return ProbeCast(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { Console.WriteLine("cancelled"); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
        if (OperatingSystem.IsLinux() && args is ["--probe-portal"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                using var bitmap = ScreenshotPortal.Capture(timeout.Token).GetAwaiter().GetResult();
                Console.WriteLine(bitmap == null ? "declined" : $"image {bitmap.Width}x{bitmap.Height}");
                return 0;
            }
            catch (OperationCanceledException) { Console.WriteLine("cancelled"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args is ["--test-signal", var scope] && scope.StartsWith("test-"))
        {
            using var check = new DesktopActivation(scope);
            return check.IsOwner ? 3 : check.Forward(DesktopAction.Capture).GetAwaiter().GetResult();
        }
        Startup.Start();
#endif
        // 1.0.1 used this exact argument for login. A duplicate login launch
        // must not surface an existing workbench or open a document.
        bool trayLogin = LoginStartup.IsTrayLaunch(args);
        if (trayLogin) args = [];
        var action = Command(args);
        var documents = DesktopActivation.DocumentArguments(args, out bool pin);
#if FLYPIN_DIAGNOSTICS
        using var channel = pin || args.Length <= 1 || !args[0].StartsWith("--", StringComparison.Ordinal)
            ? new DesktopActivation(Portable.ActivationScope) : null;
#else
        // Unknown switches cannot open a document, notify a running editor or
        // bypass the resident workbench by entering a standalone save window.
        if (action == DesktopAction.Open && !pin && args.Length > 0 &&
            args[0].StartsWith("--", StringComparison.Ordinal)) return 2;
        using var channel = new DesktopActivation(Portable.ActivationScope);
#endif
        if (channel is { IsOwner: false })
        {
            if (trayLogin) return 0;
            if (documents != null) return channel.ForwardDocuments(documents, pin).GetAwaiter().GetResult();
            if (action == DesktopAction.Open && args.Length > 0)
            {
                channel.Forward(DesktopAction.UnsupportedDocument).GetAwaiter().GetResult();
                return 2;
            }
            return channel.Forward(action).GetAwaiter().GetResult();
        }
        if (action == DesktopAction.ClosePins) return 0;
        if (channel is { IsOwner: true }) activation = channel;
        var bundle=FlyPin.Updates.BundleProfile.Root;
        FileStream? profileLease=null;
        if (bundle!=null)
        {
            try
            {
                profileLease=FlyPin.Updates.BundleProfile.Enter(bundle,
                    Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_READY"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
        using var activeProfile=profileLease;
        if (activation != null && !PortableLaunch.Enter(bundle!=null)) return 1;
        var builder = AppBuilder.Configure<Program>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            // Leave room for decoded images and native surfaces under tight memory limits.
            // The runtime's high-memory threshold accounts for Linux container limits
            // independently of any explicit managed heap cap.
            long threshold = GC.GetGCMemoryInfo().HighMemoryLoadThresholdBytes;
            bool software = threshold is > 0 and <= 384L * 1024 * 1024;
            if (software)
                builder.With(new WaylandPlatformOptions { GlProfiles = [] });
#if FLYPIN_DIAGNOSTICS
            if (args is ["--image-queue-smoke", _, _])
                Console.WriteLine($"WAYLAND high_bytes={threshold} rendering={(software ? "software" : "default")}");
#endif
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                builder.UseWayland();
            else
                builder.UseWaylandWithFallback();
        }
        try { return builder.StartWithClassicDesktopLifetime(args); }
        catch (Avalonia.Wayland.AvaloniaWaylandException ex) when (
            OperatingSystem.IsLinux() && !initialized &&
            ex.Message.StartsWith("Required wayland global ", StringComparison.Ordinal))
        {
            return WaylandStartupError.Show(ex.Message);
        }
    }

#if FLYPIN_DIAGNOSTICS
    // Only used by the hosted GNOME fixture. Drive the production matching
    // and wheel code with actual PipeWire frames and a second focus owner.
    private static async Task ProbeEndpoint(WindowCast session, SkiaSharp.SKBitmap frame, CancellationToken cancel)
    {
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string At(string name)=>Path.Combine(home,"edge-"+name);
        if (Path.GetDirectoryName(home)!=Environment.GetEnvironmentVariable("RUNNER_TEMP") ||
            !Path.GetFileName(home).StartsWith("flypin-weston-")) throw new IOException("Not a private seat");
        var size=new PixelSize(frame.Width,frame.Height);
        var rect=new PixelRect(0,0,320,200);
        SkiaSharp.SKBitmap View(SkiaSharp.SKBitmap image)
        {
            var view=new SkiaSharp.SKBitmap();
            if (image.Width!=size.Width || image.Height!=size.Height ||
                !image.ExtractSubset(view,new SkiaSharp.SKRectI(0,0,320,200)))
            {
                view.Dispose();
                throw new IOException("Window resized");
            }
            return view;
        }
        using var seed=View(frame);
        bool horizontal=Environment.GetEnvironmentVariable("FLYPIN_TEST_SIDE")=="1";
        var page=new ScrollSession(seed,horizontal);
        async Task<int> Delta()
        {
            await Task.Delay(340,cancel);
            using var current=await session.Read(false,cancel);
            if (current==null) return 0;
            using var view=View(current);
            return page.Append(view)??throw new IOException("No overlap");
        }
        async Task Signal(string name)
        {
            File.WriteAllText(At(name),"");
            while (!File.Exists(At(name+"-ok"))) await Task.Delay(30,cancel);
        }
        int direction=1;
        foreach (string action in new[]{"down","up","again"})
        {
            await Signal(action);
            int shift=await Delta();
            Console.WriteLine($"manual {action} shift={shift}");
            direction=Math.Sign(shift);
            if (direction!=(action=="down"?1:-1)) throw new IOException("Unexpected manual direction");
        }
        using var driver=new ScrollDriver(rect,size,rect,session,horizontal,horizontal?1:direction,cancel);
        int idle=0;
        for (int i=0;i<10;i++)
        {
            await driver.Step();
            int shift=await Delta();
            idle=shift==0?idle+1:0;
            var reason=driver.Observe(shift);
            Console.WriteLine($"step={i} delta={shift} idle={idle} length={page.Length} {reason}");
            if ((horizontal?shift<0:shift>0) || i==0 && shift==0 || (reason!=null)!=(idle==3)) throw new IOException("Endpoint mismatch");
            if (i==0) await Signal("focus");
            if (reason!=null) return;
        }
        throw new IOException("Did not stop at endpoint");
    }

    private static async Task<int> ProbeCast(CancellationToken cancel)
    {
        bool wheel = Environment.GetEnvironmentVariable("FLYPIN_TEST_WHEEL")=="1";
        if (wheel && (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!="flypin-test" ||
            Environment.GetEnvironmentVariable("DISPLAY")!=null))
            throw new IOException("Expected isolated hosted test compositor");
        await using var session = await WindowCast.Open(cancel, () => Console.Error.WriteLine("ScreenCast Start"),
            requestWheel:wheel,scroll:wheel);
        if (session == null) { Console.WriteLine("declined"); return 0; }
        using var frame = await session.Read(true,cancel) ?? throw new IOException("No window frame");
        Console.WriteLine($"window {frame.Width}x{frame.Height}");
        if (wheel)
        {
            Console.WriteLine($"pointer={session.CanScroll}");
            if (!session.CanScroll) return 0;
            if (Environment.GetEnvironmentVariable("FLYPIN_TEST_EDGE")=="1")
            {
                await ProbeEndpoint(session,frame,cancel);
                return 0;
            }
            var size=new PixelSize(frame.Width,frame.Height);
            // Choose the exact test document in the delivered frame, as the
            // user does. Some compositors pad a window to the monitor extent.
            int x0=size.Width,y0=size.Height,x1=-1,y1=-1,count=0;
            for (int y=0;y<size.Height;y++) for (int x=0;x<size.Width;x++)
            {
                var color=frame.GetPixel(x,y);
                if (color.Green<248 || color.Red>6 || color.Blue>6) continue;
                x0=Math.Min(x,x0); y0=Math.Min(y,y0); x1=Math.Max(x,x1); y1=Math.Max(y,y1);
                count++;
            }
            var rect=new PixelRect(x0,y0,x1-x0+1,y1-y0+1);
            Console.WriteLine($"selection={rect} green={count}");
            if (rect.Width!=320 || rect.Height!=200 || count!=64000)
                throw new IOException("Unexpected test window");
            await Task.Delay(600,cancel);
            foreach (var horizontal in new[] { false,true })
            foreach (var direction in new[] { 1,-1 })
            {
                using var driver=new ScrollDriver(rect,size,rect,session,horizontal,direction,cancel);
                for (int i=0;i<3;i++)
                {
                    await driver.Step();
                    await Task.Delay(110,cancel);
                    using var current=await session.Read(false,cancel);
                    if (current!=null && (current.Width!=size.Width || current.Height!=size.Height))
                        throw new IOException("Test window changed");
                    if ((driver.Observe(0)!=null)!=(i==2)) throw new IOException("Unexpected endpoint");
                }
            }
        }
        return 0;
    }
#endif

    public override void Initialize()
    {
        initialized = true;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
#if FLYPIN_DIAGNOSTICS
            var smoke = args.Length == 3 && args[0] is "--pin-session-smoke" or "--pin-exchange-smoke" or "--review-smoke" or "--code-smoke" or "--table-smoke" or "--ocr-long-smoke" or "--ocr-smoke" or "--profile-smoke" or "--memory-smoke" or "--preview-smoke" or "--conflict-smoke" or "--editing-smoke" or "--formats-smoke" or "--places-smoke" or "--win-record-smoke" or "--win-ime-smoke" or "--image-queue-smoke" or "--external-smoke" or "--clipboard-smoke" or "--scroll-smoke" or "--smoke" or "--capture-smoke" or "--portal-window-smoke" or "--portal-timeout-smoke" or "--mac-record-smoke" or "--x11-record-smoke" or "--cast-record-smoke" or "--cast-interrupt-smoke" or "--cast-resize-smoke" or "--win-live-smoke" or "--cast-live-smoke" or "--cast-liveend-smoke" or "--cast-liveclose-smoke" or "--cast-livehide-smoke" or "--cast-livecancel-smoke" or "--cast-follow-smoke" or "--cast-scroll-smoke" or "--cast-revoke-smoke" or "--recovery-window-smoke";
            if (smoke)
            {
                var target = Path.GetFullPath(args[2]);
                if (Directory.Exists(target)) throw new IOException("Test output must be a new folder");
                Directory.CreateDirectory(target);
                if (args[0] == "--external-smoke" && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    target = Path.GetDirectoryName(target)!; // Three fresh processes share one private portable store.
                if (args[0] != "--profile-smoke")
                    Portable.Data = Path.Combine(target, "env", "data");
            }
#else
            const bool smoke = false;
#endif
            string? importNotice = null;
            if (!smoke && activation != null)
            {
                var transfer = new FlyPin.Core.ProfileTransfer(Portable.Data);
                try { importNotice = transfer.Activate(); }
                catch (Exception error)
                {
                    importNotice = "迁移未完成。" + error.Message;
                    if (transfer.RecoveryRequired)
                    {
                        DesktopWindowPrivacy.Initialize(Portable.Data);
                        var recovery = new ProfileRecoveryWindow(importNotice, transfer.BackupDirectory);
                        desktop.MainWindow = recovery;
                        activation.Listen(recovery.Receive);
                        base.OnFrameworkInitializationCompleted();
                        return;
                    }
                }
            }
            var privacyNotice = DesktopWindowPrivacy.Initialize(Portable.Data);
            DesktopTheme.Initialize(this);
            var window = new SaveWindow();
            var action = Command(args);
            // The desktop session owns the application even when there are no visible windows.
            // Assign MainWindow after the lifetime's automatic Show() on normal startup.
            bool resident = !smoke && activation != null;
            if (resident)
            {
                window.ConfigureWorkbench();
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                window.Closed += (_, _) => desktop.Shutdown();
            }
            else desktop.MainWindow = window;
            if (activation != null) window.ListenForActivation(activation);
            if (OperatingSystem.IsMacOS() && !smoke &&
                TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime files)
            {
                files.Activated += (_, evt) =>
                {
                    if (evt is not FileActivatedEventArgs opened) return;
                    var paths = opened.Files.OfType<IStorageFile>().Select(f => f.TryGetLocalPath())
                        .OfType<string>().ToArray();
                    if (paths.Length == 0) return;
                    Dispatcher.UIThread.Post(() => window.OpenDocuments(paths));
                };
            }
            if (resident)
                Dispatcher.UIThread.Post(() =>
                {
                    desktop.MainWindow = window;
                    StartSession();
                });
            else window.Opened += StartOnce;
            void StartOnce(object? sender, EventArgs e)
            {
                window.Opened -= StartOnce;
                StartSession();
            }
#if FLYPIN_DIAGNOSTICS
            async void StartSession()
#else
            void StartSession()
#endif
            {
                try
                {
                    window.SetupShortcut(activation != null || smoke);
                    if (!smoke && activation != null)
                    {
                        window.InstallTray();
                        window.EnablePinSession();
                        if (OperatingSystem.IsMacOS()) MacPinService.Install(window);
                        if (importNotice != null) window.Report(importNotice);
                        if (privacyNotice != null) window.Report(privacyNotice);
                        if (PortableLaunch.FailureNotice() is { Length: > 0 } notice) window.ReportUpdateFailure(notice);
                        if (!PortableLaunch.Confirm()) { desktop.Shutdown(1); return; }
                        window.CheckLocalOffer();
                    }
                    if (action is DesktopAction.Capture or DesktopAction.Copy or DesktopAction.Custom
                        or DesktopAction.Pin or DesktopAction.Restore)
                    {
                        Dispatcher.UIThread.Post(() => window.ActivateDesktop(action));
                        return;
                    }
#if FLYPIN_DIAGNOSTICS
                    if (smoke && args[0] == "--review-smoke")
                    {
                        await window.CheckReviews(args[1], args[2]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--code-smoke")
                    {
                        await window.CheckCodes(args[1], args[2]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--table-smoke")
                    {
                        await window.CheckTables(args[1], args[2]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--ocr-long-smoke")
                    {
                        await OcrLongChecks.Run(args[1], args[2]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--ocr-smoke")
                    {
                        await window.CheckOcr(args[1], args[2]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--clipboard-smoke")
                    {
                        await WaylandClicks.FocusReader(window);
                        if (args[1] == "files") await window.CheckFiles(Path.GetFullPath(args[2]));
                        else await window.CheckClipboard();
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--pin-session-smoke")
                    {
                        await window.CheckPinSession(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--scroll-smoke")
                    {
                        await window.VerifyScroll(args[1], Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
#endif
                    if (!smoke && DesktopActivation.DocumentArguments(args, out bool pinFile) is { } paths)
                    {
                        window.OpenDocuments(paths, pinFile);
                        return;
                    }
                    if (!smoke)
                    {
                        if (args.Length > 0) window.RejectDocuments();
                        else window.CheckDesktopAccess();
                        return;
                    }
#if FLYPIN_DIAGNOSTICS
                    await window.OpenImageAsync(args[1]);
                    long opened = Startup.ElapsedMilliseconds;
                    await Task.Delay(500);
                    if (args[0] == "--profile-smoke")
                    {
                        await window.VerifyProfile(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--memory-smoke")
                    {
                        await SaveWindow.VerifyMemory(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--preview-smoke")
                    {
                        await window.VerifyPreview(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--conflict-smoke")
                    {
                        await window.VerifyConflicts(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--pin-exchange-smoke")
                    {
                        await window.VerifyExchange(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--editing-smoke")
                    {
                        await window.VerifyEditing(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--formats-smoke")
                    {
                        window.VerifyFormats(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--places-smoke")
                    {
                        await SaveWindow.VerifyMovedPlaces(args[1], Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--win-record-smoke")
                    {
                        await window.VerifyWindowsRecording(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--win-ime-smoke")
                    {
                        await window.CheckWindowsIme(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--image-queue-smoke")
                    {
                        await window.VerifyImageQueue(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--recovery-window-smoke")
                    {
                        await window.VerifyRecoveryWindow(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--mac-record-smoke" or "--x11-record-smoke")
                    {
                        await window.VerifyMacRecording(Path.GetFullPath(args[2]),args[0] == "--x11-record-smoke");
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--cast-record-smoke" or "--cast-interrupt-smoke" or "--cast-resize-smoke")
                    {
                        await window.VerifyWindowRecording(Path.GetFullPath(args[2]), args[0] == "--cast-interrupt-smoke", args[0] == "--cast-resize-smoke");
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--win-live-smoke" or "--cast-live-smoke" or "--cast-liveend-smoke" or "--cast-liveclose-smoke" or "--cast-livehide-smoke" or "--cast-livecancel-smoke")
                    {
                        await window.VerifyLivePin(Path.GetFullPath(args[2]),args[0]);
                        desktop.Shutdown(0);
                        return;
                    }
                    if (smoke && args[0] == "--cast-follow-smoke")
                    {
                        await window.VerifyWindowReview(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--cast-scroll-smoke" or "--cast-revoke-smoke")
                    {
                        await window.VerifyWindowScroll(Path.GetFullPath(args[2]), args[0] == "--cast-revoke-smoke");
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] == "--external-smoke")
                    {
                        await window.VerifyExternalDesktop(Path.GetFullPath(args[2]));
                        desktop.Shutdown(0);
                        return;
                    }
                    if (args[0] is "--portal-window-smoke" or "--portal-timeout-smoke")
                        await window.VerifyPortalRecovery(args[0] == "--portal-timeout-smoke");
                    else if (args[0] == "--capture-smoke") await window.VerifyCapture();
                    else
                    {
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_PIN") == "1")
                            await window.VerifyPins(Path.GetFullPath(args[2]));
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_CONTEXT_MENU") == "1")
                            await window.VerifyEditorMenu(Path.GetFullPath(args[2]));
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTIONS") == "1")
                            await window.VerifyQuestions(Path.GetFullPath(args[2]));
                        await ShortcutChecks.VerifyChannel();
                        Console.WriteLine("PASS activation child process to UI");
                        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_NATIVE_F1") == "1" &&
                            (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                        {
                            await ShortcutChecks.VerifyNative(window);
                            Console.WriteLine("PASS native F1 delivery, release and reacquire");
                        }
                    }
                    await window.Verify(Path.GetFullPath(args[2]), opened);
                    if (args[0] == "--portal-window-smoke" && Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTION_PORTAL") == "1")
                    {
                        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                        await window.VerifyPortalClose(Path.GetFullPath(args[2]));
                    }
                    if (args[0] == "--smoke" && Environment.GetEnvironmentVariable("FLYPIN_TEST_QUESTIONS") == "1")
                        await SaveWindow.VerifyMovedPlaces(args[1], Path.GetFullPath(args[2]));
                    desktop.Shutdown(0);
#endif
                }
                catch (Exception ex)
                {
#if FLYPIN_DIAGNOSTICS
                    if (smoke)
                    {
                        File.WriteAllText(Path.Combine(args[2], "failure.txt"), ex.ToString());
                        desktop.Shutdown(1);
                        return;
                    }
#endif
                    window.ShowDesktopError(ex.Message);
                }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
