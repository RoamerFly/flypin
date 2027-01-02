using System.Diagnostics;

static async Task<RecordingAudioDevice[]> ListAudioDevices()
{
    RecordingAudioDevice[] devices;
#if WINDOWS_AUDIO
    if (OperatingSystem.IsWindows()) devices = WindowsAudio.ListDevices();
    else
#endif
    if (OperatingSystem.IsMacOS()) devices = await MacMicrophone.ListDevices();
    else if (RecordingHost.LocalAudio || RecordingHost.PortalAudio) devices = await MonitorRoute.ListDevices();
    // The service socket may disappear between opening recording options
    // and pressing Start. No scan is different from a successful empty scan.
    else throw new IOException("无法连接本地音频服务。");
    return devices.Where(d => d.Valid).DistinctBy(d => (d.System, d.Id)).ToArray();
}

bool selectedAudio = args.Length > 3 && args[2] == RecordingAudioSelection.Flag;
var selection = selectedAudio ? new RecordingAudioSelection(
    Environment.GetEnvironmentVariable(RecordingAudioSelection.OutputKey),
    Environment.GetEnvironmentVariable(RecordingAudioSelection.MicKey)) : new RecordingAudioSelection();
Environment.SetEnvironmentVariable(RecordingAudioSelection.OutputKey, null);
Environment.SetEnvironmentVariable(RecordingAudioSelection.MicKey, null);
if (args is ["--audio-devices"])
{
    try
    {
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(await ListAudioDevices()));
        return 0;
    }
    catch (Exception)
    {
        Console.WriteLine("[]");
        return 3;
    }
}
if (selectedAudio) args = [..args[..2], ..args[3..]];

// Offline restore must never grant access to a capture backend.
MacMicrophone? macMic = null;
MacFrameAudio? macSound = null;
bool mac = args.Length is 14 or 15 or 18 or 19 && args[2] == "--mac" && args[^5] == "--region";
string helper = Path.Combine(AppContext.BaseDirectory, "FlyPin.Capture");
string[] displayBounds = [];
Process? screen = null;
Task? transfer = null;
if (mac)
{
    if (!OperatingSystem.IsMacOS() || !File.Exists(helper) || !File.Exists(RecorderProcess.BundledEncoder) ||
        (args.Length >= 18 && (args[^9] != "--pip" || args[^7] != "--camera" || !CameraDevices.IsSelection(args[^6]))) ||
        (args.Length is 15 or 19 && args[9] is not ("--mic" or "--mix" or "--monitor")) ||
        !args[3..9].All(v => int.TryParse(v, out _))) return 2;
    displayBounds = args[3..9];
    args = [..args[..2], ..args[9..]];
}

static async Task ForwardFrames(Process input, Process output, MacFrameAudio? sound, CameraInput? camera, int frameBytes)
{
    try
    {
        var source = input.StandardOutput.BaseStream;
        var video = output.StandardInput.BaseStream;
        if (sound == null && camera == null) await source.CopyToAsync(video);
        else await MacFrameAudio.Forward(source, video, frameBytes, sound, camera);
    }
    finally { camera?.FinishFrames(); output.StandardInput.Close(); }
}

bool windows = args.Length is 8 or 9 or 12 or 13 && args[2] == "--windows" && args[^5] == "--region";
#if FLYPIN_DIAGNOSTICS
bool pattern = args.Length is 8 or 9 or 12 or 13 && args[2] == "--windows-pattern";
windows |= pattern && args[^5] == "--region";
#endif
#if WINDOWS_AUDIO
WindowsAudio? windowsAudio = null;
// Align once, then continue the sample stream across pauses. A fresh half
// frame of silence on every resume creates an audible break at each cut.
WindowsAudio.Tail? windowsRemainder = null;
#else
if (windows && args.Length is 9 or 13) return 2;
#endif
if (windows)
{
    if (!OperatingSystem.IsWindows() || !File.Exists(RecorderProcess.BundledEncoder) ||
        (args.Length >= 12 && (args[^9] != "--pip" || args[^7] != "--camera")) ||
        (args.Length is 9 or 13 && args[3] is not ("--mic" or "--mix" or "--monitor"))) return 2;
    args = [.. args[..2], .. args[3..]];
}
string? window = null;
if (args.Length > 3 && args[2] == "--portal-window")
{
    window = args[3];
    if (!OperatingSystem.IsLinux() || args.Length < 9 || args[^5] != "--region" ||
        !File.Exists(RecorderProcess.BundledEncoder) || !Path.IsPathFullyQualified(window) ||
        Path.GetDirectoryName(Path.GetDirectoryName(window)) != Path.TrimEndingDirectorySeparator(Path.GetTempPath()) ||
        !System.Text.RegularExpressions.Regex.IsMatch(window, @"/flypin-window-[a-zA-Z0-9_.-]+/v\z")) return 2;
    args = [.. args[..2], .. args[4..]];
}
bool desktop = args.Length > 2 && args[2] == "--x11";
if (desktop && window != null) return 2;
if (desktop) args = [.. args[..2], .. args[3..]];
int left = 0, top = 0, width = 320, height = 160;
if (args.Length >= 7 && args[^5] == "--region")
{
    if (!int.TryParse(args[^4], out left) || !int.TryParse(args[^3], out top) ||
        !int.TryParse(args[^2], out width) || !int.TryParse(args[^1], out height) ||
        (!windows && (left < 0 || top < 0)) || width < 2 || height < 2 || left > 32768 || top > 32768 ||
        width > 32768 || height > 32768 || (long)width * height > 32000000) return 2;
    args = args[..^5];
}
string? device = null;
CameraInput? camera = null;
if (args.Length >= 6 && args[^2] == "--camera")
{
    device = args[^1];
    if (args[^4] != "--pip") return 2;
#if FLYPIN_DIAGNOSTICS
    bool fixture = device == "fixture" && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1";
    if (!fixture && !CameraDevices.IsSelection(device)) return 2;
    if (windows && pattern != fixture) return 2;
    if (fixture && (desktop || (window != null && !RecordingHost.Fixture))) return 2;
#else
    if (!CameraDevices.IsSelection(device)) return 2;
#endif
    args = args[..^2];
}
int corner = -1;
if (args.Length >= 4 && args[^2] == "--pip")
{
    bool hasCamera = device != null;
#if FLYPIN_DIAGNOSTICS
    hasCamera |= Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1";
#endif
    if (!hasCamera || !int.TryParse(args[^1], out corner) || corner is < 0 or > 3) return 2;
    args = args[..^2];
}
var pip = PictureInPicture.Fit(width,height,corner);
string size = FormattableString.Invariant($"{width}x{height}");
bool mix = args.Length == 3 && args[2] == "--mix";
bool monitor = mix || (args.Length == 3 && args[2] == "--monitor");
bool mic = mix || (args.Length == 3 && args[2] == "--mic");
bool sealedOnly = args.Length == 3 && args[2] == "--export-sealed";
bool restoring = sealedOnly || (args.Length == 3 && args[2] == "--restore");
if ((windows && corner >= 0 && device == null) || (restoring && corner >= 0)) return 2;
async Task<bool> SelectedDevicesPresent()
{
    try { return selection.Matches(await ListAudioDevices()); }
    catch (Exception) { return false; }
}

if (selectedAudio)
{
    // Reject wrong-direction IDs and disappeared devices before opening a
    // source. An explicit choice must not fall back to another device.
#if FLYPIN_DIAGNOSTICS
    if (pattern) return 2;
#endif
    if (restoring || (!windows && !mac && !desktop && window == null) ||
        selection != selection.ForMode(monitor && !mac, mic)) return 2;
    if (!await SelectedDevicesPresent())
    {
        Console.WriteLine("NO_AUDIO_DEVICE");
        return 3;
    }
}
bool audio = monitor || mic;
bool replacingAudio = audio && Environment.GetEnvironmentVariable("FLYPIN_REPLACING_AUDIO") == "1";
PulseInput? microphone = null, systemSound = null;
byte[]? pulseRemainder = null, microphoneRemainder = null;
bool muted = false;
string display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
if (desktop && (restoring || !RecordingHost.LocalX11 ||
    !File.Exists(RecorderProcess.BundledEncoder) || (corner >= 0 && device == null)))
    return 2;
if (window != null && (restoring || (args.Length != 2 && !audio) || left != 0 || top != 0 ||
    (corner >= 0 && device == null))) return 2;
if (!mac && window == null && !windows && !restoring)
{
    if ((args.Length != 2 && !audio) || !OperatingSystem.IsLinux()) return 2;
    // Real Linux capture always selects X11 explicitly or passes a portal socket.
    if (!desktop)
    {
#if FLYPIN_DIAGNOSTICS
        if (!RecordingHost.Fixture || !System.Text.RegularExpressions.Regex.IsMatch(display, @"^:[0-9]+$"))
            return 2;
        if (audio && (Environment.GetEnvironmentVariable("PULSE_SINK") != "flypin_test" ||
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not string runtime ||
            Environment.GetEnvironmentVariable("PULSE_SERVER") != $"unix:{runtime}/pulse/native"))
            return 2;
#else
        return 2;
#endif
    }
}
if ((desktop || window != null) && audio)
{
    bool available = desktop ? RecordingHost.LocalAudio : RecordingHost.PortalAudio;
    var issue = available ? RecordingHost.CheckAudioTools(mic) : null;
    if (!available || issue != null)
    {
        Console.WriteLine(issue?.Tool == null ? "NO_AUDIO_SERVICE" :
            (issue.Missing ? "MISSING_AUDIO " : "BROKEN_AUDIO ") + issue.Tool);
        return 3;
    }
}
// Offline restoration never opens an audio input, even for a mixed session.
if (restoring)
{
    var profile = Path.Combine(args[0], "format.txt");
    audio = File.Exists(profile) && File.ReadAllText(profile) is ClipStore.Mono or ClipStore.Stereo;
}
ClipStore session;
try { session = new ClipStore(args[0], audio, size); }
catch (InvalidDataException error)
{
    Console.Error.WriteLine(error.Message);
    return 3;
}
using var store = session;
if (restoring)
{
    try { audio = await store.InspectRecoveryAsync(width, height, sealedOnly); }
    catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException)
    {
        Console.Error.WriteLine(error.Message);
        Console.WriteLine("INVALID_STREAMS");
        return 5;
    }
}
// Older editors only accept the four-field greeting.
string capability = restoring && Environment.GetEnvironmentVariable("FLYPIN_RESTORE_CAPABILITY") == "COPY_SEAL_V1"
    ? " COPY_SEAL_V1" : "";
Console.WriteLine($"READY {store.Count} {store.Frames} {store.Interrupted}{capability}");
Process? capture = null;
Task? progress = null;
int latestFrame = 0;
long advancedAt = 0;
WindowsRecordingLayout? windowsLayout = null;
var recordingTime = new Stopwatch();
async Task Drain(Process p)
{
    while (await p.StandardOutput.ReadLineAsync() is string line)
        if (line.StartsWith("frame="))
        {
            int count = int.Parse(line[6..]);
            windowsLayout?.Progress(count);
            if (count > latestFrame) Volatile.Write(ref advancedAt, Stopwatch.GetTimestamp());
            Volatile.Write(ref latestFrame,count);
#if FLYPIN_WINDOWS_ENCODER_EXIT
            WindowsEncoderExit.OnProgress(p,count);
#endif
        }
}

// A wedged encoder can hold both its progress pipe and the unsealed
// fragment open. Release the writer before allowing offline recovery.
async Task<int> StalledEncoder(Process encoder, Task drain)
{
    Console.Error.WriteLine($"Encoder stalled at frame {Volatile.Read(ref latestFrame)}");
    if (!encoder.HasExited) encoder.Kill();
    await encoder.WaitForExitAsync();
    await drain;
    Console.WriteLine(windowsLayout?.Finish(store,latestFrame) == 0 ? "NO_STABLE_SCREEN" : "INTERRUPTED");
    return 4;
}

// ForwardFrames closes FFmpeg's stdin even on truncated input. Allow a
// bounded muxer flush. A suspended encoder can leave ForwardFrames blocked
// on stdin while cleanup disposes the capture pipes. Reap it before the
// interruption is visible and before closing any of those streams.
static async Task<int> MacTransferInterrupted(Process encoder)
{
    try { await encoder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
    catch (TimeoutException)
    {
        if (!encoder.HasExited) encoder.Kill();
        await encoder.WaitForExitAsync();
    }
    Console.WriteLine("INTERRUPTED");
    return 4;
}

var temporary = new List<string>();
var route = new MonitorRoute(desktop || window != null, selection.Output);
string? microphoneName = null;
try
{
    // Do not block the worker that must keep the PCM pipe supplied.
    while (true)
    {
        var input = Task.Factory.StartNew(Console.ReadLine, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (capture != null && progress != null)
        {
            // An encoder that closed its progress stream cannot be trusted to
            // keep recording. Notify the toolbar even if the user stays idle.
            var next = transfer == null ? Task.WhenAny(input, progress)
                : Task.WhenAny(input, transfer, progress);
            // All live inputs deliver 12 fps even on a static desktop.
            // Count advancing frames, not repeated progress messages. Recheck
            // after a grace interval to allow queued output after host sleep.
            while (!next.IsCompleted)
            {
                long observed = Volatile.Read(ref advancedAt);
                if (Stopwatch.GetElapsedTime(observed) >= TimeSpan.FromSeconds(12))
                {
                    if (await Task.WhenAny(next, Task.Delay(1000)) == next) break;
                    if (!next.IsCompleted && observed == Volatile.Read(ref advancedAt))
                        return await StalledEncoder(capture, progress);
                }
                else await Task.WhenAny(next, Task.Delay(1000));
            }
            var completed = await next;
            if (completed != input)
            {
                if (mac && completed == transfer)
                {
                    if (transfer!.Exception is { } fault)
                        Console.Error.WriteLine("Mac transfer: " + fault.GetBaseException().GetType().Name);
                    return await MacTransferInterrupted(capture);
                }
                if (windowsLayout != null)
                {
                    // Unexpected EOF can precede the UI's pause command.
                    // Release the encoder's file handle before marking the
                    // original take for the separate recovery process.
                    await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    if (windowsLayout.Finish(store,latestFrame) == 0)
                    {
                        Console.WriteLine("NO_STABLE_SCREEN");
                        return 4;
                    }
                }
                Console.WriteLine("INTERRUPTED");
                return 4;
            }
        }
        if (await input is not string command) break;
        bool export = command is "export" or "export-ink" or "export-fast" or "export-ink-fast";
        if (sealedOnly && command is not ("export-fast" or "export-ink-fast" or "quit")) return 2;
        if (restoring && !export && command is not ("recover" or "recover-copy" or "quit")) return 2;
        bool confirmCamera = command == "start-camera";
        bool confirmAudio = command == "start-audio";
        if (confirmCamera && (window == null || device == null || capture != null)) return 2;
        if (confirmAudio && (window == null || device != null || !audio || capture != null)) return 2;
        if ((command == "start" || confirmCamera || confirmAudio) && capture == null)
        {
            // At pause the capture streams are closed. Confirm any explicit
            // route again before opening a new fragment after a hot-unplug.
            if (!windows && selectedAudio && store.Count > 0 && !await SelectedDevicesPresent())
            {
                Console.WriteLine("NO_AUDIO_DEVICE");
                return 3;
            }
            if (mic && mac)
            {
                try
                {
                    macMic = new MacMicrophone(muted, selection.Mic);
                    await macMic.Ready;
                }
                catch (MacMicrophone.PermissionException e)
                {
                    Console.WriteLine(e.Restricted ? "MIC_RESTRICTED" : "MIC_ACCESS_DENIED");
                    return 3;
                }
                catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    Console.WriteLine("NO_MICROPHONE");
                    return 3;
                }
            }
            string output = "";
            if (monitor && !windows && !mac)
            {
                try { output = await route.DefaultOutput(); }
                catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    Console.WriteLine("NO_MONITOR");
                    return 3;
                }
            }
            if (mic && !windows && !mac && (microphoneName == null || selection.Mic == null))
            {
                try
                {
#if FLYPIN_DIAGNOSTICS
                    if (!desktop && window == null) microphoneName = "flypin_mic.monitor";
                    else
#endif
                    microphoneName = selection.Mic ?? await MonitorRoute.DefaultMicrophone();
                }
                catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    Console.WriteLine("NO_MICROPHONE");
                    return 3;
                }
            }
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
                ArgumentList = { "-v", "error", "-n", "-nostats", "-progress", "pipe:1",
                    "-stats_period", "0.1", "-probesize", "32", "-f", windows ? "gdigrab" : "x11grab", "-framerate",
                    RecordingExport.Fps.ToString(), "-video_size", size, "-draw_mouse", "0",
                    "-thread_queue_size", windows ? "8" : "512" }
            };
            void Add(params string[] options)
            {
                foreach (var option in options) info.ArgumentList.Add(option);
            }

            if (windows)
            {
                info.CreateNoWindow = true;
#if FLYPIN_DIAGNOSTICS
                if (pattern && Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW") is string marker)
                {
                    // Use the real Windows screen grabber, scoped to the test
                    // window. The pattern path still supplies synthetic audio.
                    if (!Guid.TryParseExact(marker, "N", out var id)) return 2;
                    Add("-i", $"title=FlyPin-Sync-{id:N}");
                }
                else if (pattern)
                {
                    info.ArgumentList.Clear();
                    // Pace the synthetic source before demuxer buffering. A burst
                    // at the start of each segment puts video ahead of the live tones.
                    Add("-n", "-v", "error", "-nostats", "-progress", "pipe:1", "-stats_period", "0.1",
                        "-f", "lavfi", "-i", $"color=green:s={size}:r={RecordingExport.Fps},realtime");
                }
                else
#endif
                Add("-offset_x", FormattableString.Invariant($"{left}"), "-offset_y", FormattableString.Invariant($"{top}"),
                    "-i", "desktop");
            }
            else if (window != null || mac)
            {
                info.ArgumentList.Clear();
                Add("-n", "-v", "error", "-nostats", "-progress", "pipe:1", "-stats_period", "0.1",
                    "-probesize", "32", "-f", "rawvideo", "-pixel_format", "bgr0", "-video_size", size,
                    "-framerate", RecordingExport.Fps.ToString(), "-i", mac ? "pipe:0" : "unix:" + window);
            }
            else Add("-i", FormattableString.Invariant($"{display}+{left},{top}"));
            int nextInput = 1;
            // Reopen only the explicitly selected camera on each desktop take.
            // Warm it before the audio backend starts accumulating samples. A failed or slow
            // camera must still allow the shared desktop to record.
            if (!mac && device != null)
            {
                camera = new CameraInput(device,pip);
                await camera.WarmUp();
                // The portal grant can end while the camera opens. Keep the
                // current session and its sealed clips until the owner commits.
                if (confirmCamera)
                {
                    Console.WriteLine("CAMERA_READY");
                    var decision = await Console.In.ReadLineAsync();
                    if (decision == "cancel")
                    {
                        await camera.DisposeAsync();
                        camera = null;
                        Console.WriteLine("CAMERA_CANCELLED");
                        continue;
                    }
                    if (decision != "commit") return 2;
                }
            }
#if WINDOWS_AUDIO
            if (windows && audio)
            {
                bool syntheticAudio = false;
#if FLYPIN_DIAGNOSTICS
                syntheticAudio = pattern || (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                    Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_TONES") == "1");
#endif
                try
                {
                    // Null applies the initial half-frame lead-in. A restarted
                    // worker lost its in-memory tail, but the sealed timeline
                    // already includes that lead-in. Resume without adding it twice.
                    if (store.Frames > 0) windowsRemainder ??= new WindowsAudio.Tail([],null);
                    windowsAudio = new WindowsAudio(monitor, mic, muted, syntheticAudio, selection.Output, selection.Mic,
                        windowsRemainder);
                    windowsRemainder = null;
                }
                catch (WindowsAudio.AccessDeniedException e)
                {
                    Console.WriteLine(e.SystemSound ? "MONITOR_ACCESS_DENIED" : "MIC_ACCESS_DENIED");
                    return 3;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine(e.GetType().Name);
                    Console.WriteLine("NO_WINDOWS_AUDIO");
                    return 3;
                }
                Add("-thread_queue_size", "32", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "2", "-i", windowsAudio.PathName);
                nextInput++;
            }
#endif
            if (mac && audio)
            {
                macSound = new MacFrameAudio(macMic, monitor);
                Add("-thread_queue_size", "32", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "2", "-i", macSound.Input);
                nextInput++;
            }
            // Pulse timestamps carry the output device's clock error. Correct
            // small differences before rebuilding sample PTS for the mixer.
            // Start resampling with the first packet even at 48 kHz. Enabling
            // it only on the first late packet can shift the whole clip.
            // Disable hard padding/trimming: even a burst of late timestamps
            // must not cut a word in half. Limit soft correction to 48 samples/s.
            // Treat jumps over half a second as a wall-clock discontinuity:
            // advance one packet instead of injecting or removing seconds.
            // Track recent device phase with a 30 s time constant. A timestamp
            // over 25 ms from that estimate is unreliable even late in a clip.
            // Continue the measured device rate during clock jumps and stalls.
            // Divide phase by at least ten minutes of samples to avoid amplifying
            // startup jitter. Register 0 is local to this clip and starts at zero.
            const string align =
                "asetpts='if(isnan(PREV_INPTS),0,PREV_OUTPTS+if(gt(abs(PTS-PREV_INPTS-NB_SAMPLES/SR/TB),0.5/TB),NB_SAMPLES/SR/TB,PTS-PREV_INPTS))'," +
                "asetpts='N/SR/TB+st(0,ld(0)+ld(0)*NB_SAMPLES/max(N,SR*600)+" +
                "if(gt(abs(PTS-N/SR/TB-ld(0)),0.025/TB),0," +
                "(PTS-N/SR/TB-ld(0))*min(1,NB_SAMPLES/SR/30)))'," +
                "aresample=48000:async=48:min_comp=0:flags=res:min_hard_comp=1000000:comp_duration=4," +
                "asetpts=N/SR/TB";
            // A cancelled retry must not consume the previous cut's PCM tail.
            var priorOutput = pulseRemainder;
            var priorMic = microphoneRemainder;
            if (monitor && !windows && !mac)
            {
                if (store.Frames > 0) pulseRemainder ??= [];
                systemSound = new PulseInput(output, route, align, previous: pulseRemainder);
                pulseRemainder = null;
                try { await systemSound.Ready.WaitAsync(TimeSpan.FromSeconds(4)); }
                catch (Exception e) when (e is IOException or TimeoutException)
                {
                    Console.WriteLine("NO_MONITOR");
                    return 3;
                }
                Add("-thread_queue_size", "512", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "2", "-i", systemSound.Input);
                nextInput++;
            }
            if (mic && !windows && !mac)
            {
                if (store.Frames > 0) microphoneRemainder ??= [];
                microphone = new PulseInput(microphoneName!, fixedMic: selection.Mic != null, previous: microphoneRemainder);
                microphoneRemainder = null;
                microphone.SetMuted(muted);
                // A cold Pulse source can take longer than one mixer buffer to
                // produce its first samples. Do not start with a silent selected mic.
                if (selection.Mic != null || replacingAudio || (store.Frames > 0 || confirmAudio || confirmCamera) && !muted)
                {
                    try { await microphone.Ready.WaitAsync(TimeSpan.FromSeconds(4)); }
                    catch (Exception e) when (e is IOException or TimeoutException)
                    {
                        Console.WriteLine("NO_MICROPHONE");
                        return 3;
                    }
                }
                Add("-thread_queue_size", "512", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "2", "-i", microphone.Input);
                nextInput++;
            }

            if (confirmAudio || (confirmCamera && audio))
            {
                // Pulse may take seconds to become ready. Do not open an
                // encoder or touch staging after the portal grant has ended.
                Console.WriteLine("AUDIO_READY");
                var decision = await Console.In.ReadLineAsync();
                if (decision == "cancel")
                {
                    if (microphone != null) { await microphone.DisposeAsync(); microphone = null; }
                    if (systemSound != null) { await systemSound.DisposeAsync(); systemSound = null; }
                    if (camera != null) { await camera.DisposeAsync(); camera = null; }
                    pulseRemainder = priorOutput;
                    microphoneRemainder = priorMic;
                    Console.WriteLine(confirmAudio ? "AUDIO_CANCELLED" : "CAMERA_CANCELLED");
                    continue;
                }
                if (decision != "encode") return 2;
            }

            // x11grab paces reads at a fixed rate but labels frames with wall
            // time. A host clock correction must not delete or duplicate frames.
            // In 4:2:0 the last real pixel shares chroma with the extra
            // column/row of an odd crop. Repeat that edge in planar RGB
            // before subsampling so black padding cannot tint the recording.
            const string evenSize = "pad=ceil(iw/2)*2:ceil(ih/2)*2";
            string pad = ((width | height) & 1) == 0 ? evenSize :
                $"format=gbrp,{evenSize},fillborders=right={width & 1}:bottom={height & 1}:mode=smear";
            string timeline = $"setpts=N/({RecordingExport.Fps}*TB)";
            if (corner >= 0)
            {
#if FLYPIN_DIAGNOSTICS
                if (device == null)
                    Add("-re", "-f", "lavfi", "-i", $"testsrc2=size=320x240:rate={RecordingExport.Fps}");
                else
#endif
                {
                    camera ??= new CameraInput(device!,pip);
                    if (mac) await camera.WarmUp();
                    Add("-thread_queue_size", "8", "-f", "rawvideo", "-pixel_format", "rgba",
                        "-video_size", pip.Size, "-framerate", RecordingExport.Fps.ToString(), "-i", camera.Input);
                }
                Add("-filter_complex", pip.Compose(nextInput,timeline,pad,camera != null),
                    "-map", "[composite]");
            }
            else Add("-map", "0:v:0", "-vf", timeline + "," + pad);

            if (mac && audio) Add("-map", "1:a:0");
            // Both streams are continuous. FFmpeg's default ten-second
            // shortest queue can keep live video running through the entire
            // pause timeout after PCM closes, leaving the controller blocked.
            else if (windows && audio) Add("-map", "1:a:0", "-shortest", "-shortest_buf_duration", "0.5");
            // Both Linux sources have the same two-block jitter reserve.
            // Another half frame of delay on the mic creates a gap at cuts.
            else if (mix)
                Add("-filter_complex", "[1:a][2:a]amix=inputs=2:duration=shortest:normalize=1[mixed]",
                    "-map", "[mixed]", "-shortest");
            else if (monitor || mic) Add("-map", "1:a:0", "-shortest");
            if (audio) Add("-ac", store.ChannelCount, "-c:a", "pcm_s16le");
            else Add("-an");
            Add("-fps_mode", "passthrough", "-c:v", "ffv1", "-pix_fmt", "yuv420p",
                "-cluster_time_limit", "250", "-flush_packets", "1", store.Begin());
            if (mac)
            {
                var source = new ProcessStartInfo(helper) {
                    RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false
                };
                foreach (var arg in displayBounds) source.ArgumentList.Add(arg);
                foreach (int number in new[] { left, top, width, height, RecordingExport.Fps })
                    source.ArgumentList.Add(number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (monitor) source.ArgumentList.Add("--monitor-stereo");
                screen = Process.Start(source) ?? throw new IOException("Cannot start ScreenCaptureKit");
            }
            if (windows && info.ArgumentList.Contains("desktop"))
                windowsLayout = new WindowsRecordingLayout();
#if WINDOWS_AUDIO && FLYPIN_DIAGNOSTICS
            if (pattern && store.Count == 1 &&
                Environment.GetEnvironmentVariable("FLYPIN_TEST_EMPTY_START_WIN")=="1")
            {
                // The actual encoder reports frame=0, progress=end and EOF.
                // The null muxer deliberately leaves the new slot unopened.
                info.ArgumentList.Clear();
                Add("-v","error","-nostdin","-progress","pipe:1","-f","lavfi","-i",
                    "color=s=64x32","-frames:v","0","-f","null","-");
            }
            if (pattern && store.Count == 1 &&
                Environment.GetEnvironmentVariable("FLYPIN_TEST_ZERO_WINDOWS_SEGMENT")=="1" &&
                !Directory.EnumerateFiles(args[0],"*.unconfirmed").Any())
            {
                // Only the first progress batch precedes the simulated mode switch.
                int observation = 0;
                windowsLayout = new WindowsRecordingLayout(() =>
                    [new WindowsRecordingLayout.Monitor("fixture",0,0,++observation <= 2 ? 1280 : 1024,720,0)]);
            }
#endif
            capture = windows || mac ? Process.Start(info) ?? throw new IOException("Cannot launch desktop capture")
                : RecorderProcess.Start(info);
            if (screen != null) transfer = ForwardFrames(screen, capture, macSound, camera, checked(width * height * 4));
            latestFrame = 0;
            using var firstFrame = new CancellationTokenSource(TimeSpan.FromSeconds(mac ? 12 : 6));
            while (true)
            {
                string? line;
                try { line = await capture.StandardOutput.ReadLineAsync(firstFrame.Token); }
                catch (OperationCanceledException) when (firstFrame.IsCancellationRequested)
                {
                    if (!capture.HasExited) capture.Kill();
                    line = null;
                }
                if (line == null && store.Count > 0)
                {
                    if (!capture.WaitForExit(500)) { capture.Kill(); capture.WaitForExit(); }
                    Console.WriteLine(store.ReleaseEmptyStart() ? "EMPTY_START" : "UNCONFIRMED_START");
                    return 3;
                }
                if (line == null && mac)
                {
                    Console.WriteLine(monitor ? "NO_MAC_MEDIA" : "NO_MAC_SCREEN");
                    return 3;
                }
                if (line == null) throw new IOException("No captured frames");
                if (line.StartsWith("frame="))
                {
                    latestFrame = int.Parse(line[6..]);
                    if (latestFrame <= 0) continue;
                    windowsLayout?.Progress(latestFrame);
                    break;
                }
            }
            // Drain -progress throughout recording. A full stdout pipe stalls
            // the encoder before it can flush the last second at pause.
            recordingTime.Restart();
            advancedAt = Stopwatch.GetTimestamp();
            progress = Drain(capture);
#if FLYPIN_DIAGNOSTICS
            if (confirmCamera && device=="fixture" &&
                Environment.GetEnvironmentVariable("FLYPIN_TEST_DELAY_REPLACEMENT")=="1" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
                Environment.GetEnvironmentVariable("HOME") is string home &&
                Environment.GetEnvironmentVariable("TMPDIR")==home)
            {
                using (File.Open(Path.Combine(home,"retake-ready"),FileMode.CreateNew,FileAccess.Write)) { }
                await Task.Delay(2500);
            }
#endif
#if WINDOWS_AUDIO && FLYPIN_DIAGNOSTICS
            if (pattern && windowsAudio != null && Environment.GetEnvironmentVariable("FLYPIN_TEST_LOST_ON_RETAKE")=="1")
            {
                windowsAudio.Simulate(false, null);
                await Task.Delay(1050);
            }
#endif
            if (replacingAudio)
            {
                replacingAudio = false;
#if FLYPIN_DIAGNOSTICS
                if (OperatingSystem.IsLinux() && (selection.Mic != null || systemSound != null) &&
                    Environment.GetEnvironmentVariable("FLYPIN_TEST_AUDIO_RACE")=="1" &&
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted" &&
                    Environment.GetEnvironmentVariable("HOME") is string testHome)
                {
                    using (File.Open(Path.Combine(testHome,"retake-audio-ready"),FileMode.CreateNew,FileAccess.Write)) { }
                    await Task.Delay(3000);
                }
#endif
                // stderr notifications and the stdout start reply travel on
                // different pipes. Reject the uncommitted take at the source
                // even if the UI hasn't yet received a disconnect notification.
                bool interrupted = macMic?.Disconnected == true ||
                    microphone?.Interrupted == true || systemSound?.Interrupted == true;
#if WINDOWS_AUDIO
                interrupted |= windowsAudio?.Interrupted == true;
#endif
                if (interrupted)
                {
                    Console.WriteLine("NO_AUDIO_DEVICE");
                    return 3;
                }
            }
            Console.WriteLine("RECORDING");
        }
#if WINDOWS_AUDIO && FLYPIN_DIAGNOSTICS
        // End only our synthetic FFmpeg input, without issuing the normal
        // pause command. Exercise the real unexpected progress EOF path.
        else if (pattern && capture != null && command == "test-end-encoder" &&
            Environment.GetEnvironmentVariable("FLYPIN_TEST_SYNC_WINDOW") == null)
        {
            // End the synthetic PCM input outside the pause path. The real
            // encoder drains its buffered frames and exits on -shortest.
            // Sending q instead can drop all but its first buffered frame.
            if (windowsAudio == null) return 2;
            var generator = windowsAudio;
            windowsAudio = null;
            await generator.DisposeAsync();
            Console.WriteLine("ENDING");
        }
        else if (pattern && windowsAudio != null && command is
            "test-output-A" or "test-output-B" or "test-output-off" or "test-mic-A" or "test-mic-B" or "test-mic-off" or
            "test-output-stopped" or "test-mic-stopped" or "test-output-stopped-B")
        {
            windowsAudio.Simulate(command.StartsWith("test-output-"), command.EndsWith("-off") ? null :
                command == "test-output-stopped-B" ? "stopped-B" : command.EndsWith("-stopped") ? "stopped" : command[^1..]);
            Console.WriteLine("ROUTE");
        }
#endif
        else if (mic && command is "mute" or "unmute")
        {
            muted = command == "mute";
            macMic?.SetMuted(muted);
            microphone?.SetMuted(muted);
            if (muted && microphoneRemainder != null) Array.Clear(microphoneRemainder);
#if WINDOWS_AUDIO
            windowsAudio?.SetMuted(muted);
            // Do not replay a queued portion of the previous microphone mix
            // after changing its state while paused.
            if (muted) windowsRemainder = windowsRemainder?.Muted();
#endif
            Console.WriteLine(muted ? "MUTED" : "UNMUTED");
        }
        else if (command == "pause" && capture != null)
        {
            recordingTime.Stop();
            int minimum = (int)(recordingTime.Elapsed.TotalSeconds * RecordingExport.Fps) - 2;
            bool endedEarly = capture.HasExited;
            bool drainPcm = false;
            // As on Windows, close the active PCM inputs at pause and
            // let FFmpeg drain its queue. A 'q' truncates the audio tail and
            // the clip aligner then has to insert silence up to the cut.
            PulseInput? finishedMonitor = systemSound, finishedMic = microphone;
            if (finishedMonitor != null || finishedMic != null)
            {
                systemSound = microphone = null;
                // Signal both before awaiting either device's shutdown.
                var outputStop = finishedMonitor?.DisposeAsync().AsTask() ?? Task.CompletedTask;
                var inputStop = finishedMic?.DisposeAsync().AsTask() ?? Task.CompletedTask;
                await Task.WhenAll(outputStop, inputStop);
                drainPcm = true;
            }
#if WINDOWS_AUDIO
            // Stop accepting audio immediately. Closing this pipe, rather than
            // sending 'q', drains queued packets and lets -shortest end video
            // without padding the cut with unrecorded sound.
            WindowsAudio? finishedAudio = windowsAudio;
            if (finishedAudio != null)
            {
                windowsAudio = null;
                await finishedAudio.DisposeAsync();
                drainPcm = true;
            }
#endif
            // On microphone loss, stop ScreenCaptureKit immediately. Its pipes
            // drain before FFmpeg exits. Waiting here captures extra silent frames.
            if (!drainPcm && !(screen != null && macMic?.Disconnected == true))
            {
                // Allow a lagging encoder to catch up before 'q' discards frames.
                for (int i = 0; i < 100 && Volatile.Read(ref latestFrame) < minimum && !progress!.IsCompleted; i++)
                    await Task.Delay(20);
                endedEarly |= capture.HasExited;
            }
            if (screen != null)
            {
                if (screen.HasExited) endedEarly = true;
                else
                {
                    try { await screen.StandardInput.WriteLineAsync("q"); await screen.StandardInput.FlushAsync(); }
                    catch (IOException) { endedEarly = true; }
                }
                try
                {
                    await screen.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
                    await transfer!.WaitAsync(TimeSpan.FromSeconds(6));
                }
                catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or
                    System.Net.Sockets.SocketException or ObjectDisposedException)
                {
                    Console.Error.WriteLine("Mac pause transfer: " + error.GetType().Name);
                    return await MacTransferInterrupted(capture);
                }
                endedEarly |= screen.ExitCode != 0;
                screen.Dispose();
                screen = null;
                transfer = null;
                macSound?.Dispose();
                macSound = null;
                if (macMic != null) await macMic.DisposeAsync();
                macMic = null;
            }
            else if (!endedEarly && !drainPcm)
            {
                try
                {
                    await capture.StandardInput.WriteLineAsync("q");
                    await capture.StandardInput.FlushAsync();
                }
                catch (IOException) { endedEarly = true; }
            }
            try { await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (TimeoutException) { return await StalledEncoder(capture, progress!); }
            if (camera != null) { await camera.DisposeAsync(); camera = null; }
            await progress!;
            int encodedFrames = latestFrame;
            int? screenLimit = windowsLayout?.Finish(store,encodedFrames);
            if (screenLimit == 0)
            {
                Console.WriteLine("NO_STABLE_SCREEN");
                return 3;
            }
            if (endedEarly || capture.ExitCode != 0 || encodedFrames <= 0 || encodedFrames < minimum)
            {
                Console.WriteLine($"INTERRUPTED {latestFrame} {minimum} {capture.ExitCode}");
                return 4; // Reopen the session to recover the untouched fragment.
            }
            latestFrame = screenLimit ?? encodedFrames;
            await store.SealAsync(latestFrame);
            if (finishedMonitor != null) pulseRemainder = finishedMonitor.Remainder(latestFrame);
            if (finishedMic != null)
            {
                microphoneRemainder = finishedMic.Remainder(latestFrame);
                if (muted) Array.Clear(microphoneRemainder);
            }
#if WINDOWS_AUDIO
            if (finishedAudio != null) windowsRemainder = latestFrame == encodedFrames
                ? finishedAudio.Remainder(latestFrame) : new WindowsAudio.Tail([],null);
#endif
            capture.Dispose();
            capture = null;
            Console.WriteLine($"PAUSED {store.Count} {store.Frames}");
        }
        else if ((command == "recover" || (restoring && command == "recover-copy")) && capture == null)
        {
            if (store.InterruptedClip == null)
            {
                Console.WriteLine("NO_UNIQUE_FRAGMENT");
                continue;
            }
            if (store.InterruptedLimit == 0)
            {
                Console.WriteLine("NO_STABLE_SCREEN");
                continue;
            }
            // Rebuild into a new staging file. An interrupted repair never
            // displaces the source, and an already sealed slot is not replayed.
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = OperatingSystem.IsWindows(),
                ArgumentList = { "-v", "error", "-n", "-nostdin", "-progress", "pipe:1",
                    "-protocol_whitelist", "file", "-f", "matroska", "-c:v", "ffv1", "-i", store.InterruptedClip,
                    "-map", "0:v:0", "-c:v", "ffv1", "-pix_fmt", "yuv420p", "-fps_mode", "passthrough" }
            };
            if (audio)
                foreach (var arg in new[] { "-map", "0:a:0", "-ac", store.ChannelCount, "-ar", "48000", "-c:a", "pcm_s16le" })
                    info.ArgumentList.Add(arg);
            else info.ArgumentList.Add("-an");
            if (store.InterruptedLimit is int limit)
            {
                info.ArgumentList.Add("-frames:v");
                info.ArgumentList.Add(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var repaired = store.Begin(repairing: true);
            info.ArgumentList.Add(repaired);
            using var repair = Process.Start(info) ?? throw new IOException("Cannot open interrupted clip");
            try
            {
                var output = repair.StandardOutput.ReadToEndAsync();
                await RecorderProcess.WaitForOutput(repair, repaired);
                if (repair.ExitCode != 0) throw new IOException("Cannot rebuild interrupted clip");
                var last = (await output).Split('\n').Last(x => x.StartsWith("frame="));
                int frames = int.Parse(last[6..]);
                if (store.InterruptedLimit is int ceiling && frames > ceiling)
                    throw new InvalidDataException("Recovered clip exceeded its confirmed screen frames");
                if (command == "recover-copy" && frames > 0)
                {
                    // The editor owns the disposable input. Never delete a recording
                    // here, even when the worker was launched in offline mode.
                    Console.WriteLine("REBUILT");
                    if (await Console.In.ReadLineAsync() != "seal") return 2;
                }
                await store.SealAsync(frames);
            }
            finally { if (!repair.HasExited) { repair.Kill(); repair.WaitForExit(); } }
            Console.WriteLine($"RECOVERED {store.Count} {store.Frames}");
        }
        else if (export && capture == null)
        {
            var directory = Path.GetFullPath(args[0]);
            bool fast = command is "export-fast" or "export-ink-fast";
            using var ink = RecordingInkTrack.Prepare(directory, width, height, store.Frames,
                command is "export-ink" or "export-ink-fast");
            string manifest = Path.GetFileName(await store.WriteManifestAsync(restoring ? temporary : null));
            var encoder = await SessionMp4.Export(directory, manifest, store.Frames, audio, bool.Parse(args[1]),
                ink != null, fast, width, height);
            Console.WriteLine(fast ? $"EXPORTED {store.Frames} {encoder}" : $"EXPORTED {store.Frames}");
        }
        else if (command == "quit") return 0;
        else throw new InvalidOperationException("Unexpected transition");
    }
}
catch (InvalidInkException error)
{
    Console.Error.WriteLine(error.Message);
    Console.WriteLine("INVALID_INK");
    return 5;
}
catch (Exception error) when (restoring)
{
    // Keep protocol diagnostics independent of stderr encoding and FFmpeg logs.
    if (error is OutputVolumeFullException || error is IOException io &&
        (OperatingSystem.IsWindows() ? (io.HResult & 0xffff) is 39 or 112 : io.HResult == 28))
        Console.WriteLine("VOLUME_FULL");
    else if (error is InvalidDataException) Console.WriteLine("INVALID_CLIP");
    Console.Error.WriteLine(error.Message);
    return 5;
}
finally
{
    if (screen != null)
    {
        if (!screen.HasExited) { screen.Kill(); screen.WaitForExit(); }
        screen.Dispose();
    }
    foreach (var file in temporary) File.Delete(file);
    if (capture != null)
    {
        if (!capture.HasExited) { capture.Kill(); capture.WaitForExit(); }
        capture.Dispose();
    }
    macSound?.Dispose();
    if (camera != null) await camera.DisposeAsync();
    if (macMic != null) await macMic.DisposeAsync();
    if (microphone != null) await microphone.DisposeAsync();
#if WINDOWS_AUDIO
    if (windowsAudio != null) await windowsAudio.DisposeAsync();
#endif
    if (systemSound != null) await systemSound.DisposeAsync();
}
return 0;
