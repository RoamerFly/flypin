using System.Diagnostics;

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

bool pattern = args.Length is 9 or 12 or 13 && args[2] == "--windows-pattern";
bool windows = args.Length is 8 or 9 or 12 or 13 && (args[2] == "--windows" || pattern) && args[^5] == "--region";
#if WINDOWS_AUDIO
WindowsAudio? windowsAudio = null;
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
    if (args[^4] != "--pip" || !(device == "fixture" &&
        Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1" || CameraDevices.IsSelection(device)))
        return 2;
    if (windows && (pattern != (device == "fixture"))) return 2;
    args = args[..^2];
}
int corner = -1;
if (args.Length >= 4 && args[^2] == "--pip")
{
    if ((device == null && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") != "1") ||
        !int.TryParse(args[^1], out corner) || corner is < 0 or > 3 ||
        width < 64 || height < 48) return 2;
    args = args[..^2];
}
string size = FormattableString.Invariant($"{width}x{height}");
bool mix = args.Length == 3 && args[2] == "--mix";
bool monitor = mix || (args.Length == 3 && args[2] == "--monitor");
bool mic = mix || (args.Length == 3 && args[2] == "--mic");
bool restoring = args.Length == 3 && args[2] == "--restore";
if ((windows && corner >= 0 && device == null) || (restoring && corner >= 0)) return 2;
bool audio = monitor || mic;
Microphone? microphone = null;
bool muted = false;
string display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
if (desktop && (restoring || (audio && !RecordingHost.LocalAudio) || !RecordingHost.LocalX11 ||
    !File.Exists(RecorderProcess.BundledEncoder) || device == "fixture" || (corner >= 0 && device == null)))
    return 2;
if (window != null && (restoring || (args.Length != 2 && !audio) || left != 0 || top != 0 ||
    (audio && !RecordingHost.PortalAudio) || (corner >= 0 && device == null) ||
    (device == "fixture" && !RecordingHost.Fixture))) return 2;
if (!mac && window == null && !windows && !restoring && ((args.Length != 2 && !audio) || !OperatingSystem.IsLinux() ||
    (!desktop && (!RecordingHost.Fixture ||
        !System.Text.RegularExpressions.Regex.IsMatch(display, @"^:[0-9]+$")))))
    return 2;

if (!mac && window == null && !desktop && !windows && audio && (Environment.GetEnvironmentVariable("PULSE_SINK") != "flypin_test" ||
              Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not string runtime ||
              Environment.GetEnvironmentVariable("PULSE_SERVER") != $"unix:{runtime}/pulse/native"))
    return 2;
// Offline restoration never opens an audio input, even for a mixed session.
if (restoring)
{
    var profile = Path.Combine(args[0], "format.txt");
    audio = File.Exists(profile) && File.ReadAllText(profile) == "ffv1-12-pcm48-mono";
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
    try { audio = await store.InspectRecoveryAsync(width, height); }
    catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException)
    {
        Console.Error.WriteLine(error.Message);
        Console.WriteLine("INVALID_STREAMS");
        return 5;
    }
}
Console.WriteLine($"READY {store.Count} {store.Frames} {store.Interrupted}");
Process? capture = null;
Task? progress = null;
int latestFrame = 0;
var recordingTime = new Stopwatch();
async Task Drain(Process p)
{
    while (await p.StandardOutput.ReadLineAsync() is string line)
        if (line.StartsWith("frame="))
            Volatile.Write(ref latestFrame, int.Parse(line[6..]));
}
var temporary = new List<string>();
var route = new MonitorRoute(desktop || window != null);
string? microphoneName = null;
CancellationTokenSource? stop = null;
Task? watcher = null;

async Task StopWatching()
{
    if (stop == null) return;
    using var pending = stop;
    stop = null;
    pending.Cancel();
    if (watcher != null) await watcher;
    watcher = null;
}
try
{
    // Do not block the worker that must keep the PCM pipe supplied.
    while (true)
    {
        var input = Task.Factory.StartNew(Console.ReadLine, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (mac && transfer != null && capture != null)
        {
            // If ScreenCaptureKit loses the display or the encoder stops, the
            // toolbar must not keep counting a recording that no longer exists.
            if (await Task.WhenAny(input, transfer, progress!) != input)
            {
                Console.WriteLine("INTERRUPTED");
                return 4;
            }
        }
        if (await input is not string command) break;
        if (restoring && command is not ("recover" or "export" or "quit")) return 2;
        if (command == "start" && capture == null)
        {
            if (mic && mac)
            {
                try
                {
                    macMic = new MacMicrophone(muted);
                    await macMic.Ready;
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
            if (mic && !windows && !mac && microphoneName == null)
            {
                try { microphoneName = desktop || window != null ? await MonitorRoute.DefaultMicrophone() : "flypin_mic.monitor"; }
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
                if (pattern)
                {
                    info.ArgumentList.Clear();
                    Add("-n", "-v", "error", "-nostats", "-progress", "pipe:1", "-stats_period", "0.1",
                        "-re", "-f", "lavfi", "-i", $"color=green:s={size}:r={RecordingExport.Fps}");
                }
                else Add("-offset_x", FormattableString.Invariant($"{left}"), "-offset_y", FormattableString.Invariant($"{top}"),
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
#if WINDOWS_AUDIO
            if (windows && audio)
            {
                bool test = pattern || (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                    Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_TONES") == "1");
                try { windowsAudio = new WindowsAudio(monitor, mic, muted, test); }
                catch (Exception e)
                {
                    Console.Error.WriteLine(e.GetType().Name);
                    Console.WriteLine("NO_WINDOWS_AUDIO");
                    return 3;
                }
                Add("-thread_queue_size", "32", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "1", "-i", windowsAudio.PathName);
                nextInput++;
            }
#endif
            if (mac && audio)
            {
                macSound = new MacFrameAudio(macMic, monitor);
                Add("-thread_queue_size", "32", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "1", "-i", macSound.Input);
                nextInput++;
            }
            if (monitor && !windows && !mac)
            {
                Add("-thread_queue_size", "512", "-probesize", "32", "-f", "pulse",
                    "-channels", "1", "-stream_name", route.Stream, "-fragment_size", "3840", "-i", output + ".monitor");
                nextInput++;
            }
            if (mic && !windows && !mac)
            {
                microphone = new Microphone(microphoneName!);
                microphone.SetMuted(muted);
                Add("-thread_queue_size", "512", "-probesize", "32", "-f", "s16le",
                    "-ar", "48000", "-ac", "1", "-i", microphone.Input);
                nextInput++;
            }

            // x11grab paces reads at a fixed rate but labels frames with wall
            // time. A host clock correction must not delete or duplicate frames.
            const string pad = "pad=ceil(iw/2)*2:ceil(ih/2)*2";
            string timeline = $"setpts=N/({RecordingExport.Fps}*TB)";
            if (corner >= 0)
            {
                if (device == null)
                    Add("-re", "-f", "lavfi", "-i", $"testsrc2=size=320x240:rate={RecordingExport.Fps}");
                else
                {
                    camera = new CameraInput(device);
                    if (mac) await camera.WarmUp();
                    Add("-thread_queue_size", "8", "-f", "rawvideo", "-pixel_format", "rgba",
                        "-video_size", "320x240", "-framerate", RecordingExport.Fps.ToString(), "-i", camera.Input);
                }
                Add("-filter_complex", PictureInPicture.Compose(nextInput, width, height, corner, timeline, pad),
                    "-map", "[composite]");
            }
            else Add("-map", "0:v:0", "-vf", timeline + "," + pad);

            const string align = "aresample=48000,asetpts=N/SR/TB";
            // A screen change between samples first appears in the next frame.
            // Align continuous audio to the centre of this sampling interval.
            // Apply only to live capture, never on repair, concatenation or export.
            string center = $"adelay={48000 / (2 * RecordingExport.Fps)}S:all=1";
            if (mac && audio) Add("-map", "1:a:0");
            else if (windows && audio) Add("-map", "1:a:0", "-af", center);
            else if (mix)
                Add("-filter_complex", $"[1:a]{align},aformat=channel_layouts=mono[sys];" +
                    $"[sys][2:a]amix=inputs=2:duration=first:normalize=1,{center}[mixed]", "-map", "[mixed]");
            else if (monitor) Add("-map", "1:a:0", "-af", align + "," + center);
            else if (mic) Add("-map", "1:a:0", "-af", center);
            if (audio) Add("-ac", "1", "-c:a", "pcm_s16le");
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
                if (monitor) source.ArgumentList.Add("--monitor");
                screen = Process.Start(source) ?? throw new IOException("Cannot start ScreenCaptureKit");
            }
            capture = windows || mac ? Process.Start(info) ?? throw new IOException("Cannot launch desktop capture")
                : RecorderProcess.Start(info);
            if (screen != null) transfer = ForwardFrames(screen, capture, macSound, camera, checked(width * height * 4));
            while (true)
            {
                var line = await capture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(mac ? 12 : 6));
                if (line == null && mac)
                {
                    Console.WriteLine(monitor ? "NO_MAC_MEDIA" : "NO_MAC_SCREEN");
                    return 3;
                }
                if (line == null) throw new IOException("No captured frames");
                if (line.StartsWith("frame=")) break;
            }
            // Drain -progress throughout recording. A full stdout pipe stalls
            // the encoder before it can flush the last second at pause.
            latestFrame = 0;
            recordingTime.Restart();
            progress = Drain(capture);
            if (monitor && !windows && !mac)
            {
                stop = new CancellationTokenSource();
                watcher = route.Watch(capture, output, stop.Token);
            }
            Console.WriteLine("RECORDING");
        }
        else if (mic && command is "mute" or "unmute")
        {
            muted = command == "mute";
            macMic?.SetMuted(muted);
            microphone?.SetMuted(muted);
#if WINDOWS_AUDIO
            windowsAudio?.SetMuted(muted);
#endif
            Console.WriteLine(muted ? "MUTED" : "UNMUTED");
        }
        else if (command == "pause" && capture != null)
        {
            recordingTime.Stop();
            int minimum = (int)(recordingTime.Elapsed.TotalSeconds * RecordingExport.Fps) - 2;
            await StopWatching();
            // A lagging encoder may still have screens in its input queue.
            // Let it catch up before 'q' discards them. Never silently seal a short recording.
            for (int i = 0; i < 100 && Volatile.Read(ref latestFrame) < minimum && !progress!.IsCompleted; i++)
                await Task.Delay(20);
            bool endedEarly = capture.HasExited;
            if (screen != null)
            {
                if (screen.HasExited) endedEarly = true;
                else
                {
                    try { await screen.StandardInput.WriteLineAsync("q"); await screen.StandardInput.FlushAsync(); }
                    catch (IOException) { endedEarly = true; }
                }
                await screen.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
                await transfer!.WaitAsync(TimeSpan.FromSeconds(6));
                endedEarly |= screen.ExitCode != 0;
                screen.Dispose();
                screen = null;
                transfer = null;
                macSound?.Dispose();
                macSound = null;
                if (macMic != null) await macMic.DisposeAsync();
                macMic = null;
            }
            else if (!endedEarly)
            {
                try
                {
                    await capture.StandardInput.WriteLineAsync("q");
                    await capture.StandardInput.FlushAsync();
                }
                catch (IOException) { endedEarly = true; }
            }
            await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
#if WINDOWS_AUDIO
            if (windowsAudio != null)
            {
                var finished = windowsAudio;
                windowsAudio = null;
                await finished.DisposeAsync();
            }
#endif
            if (microphone != null)
            {
                await microphone.DisposeAsync();
                microphone = null;
            }
            if (camera != null) { await camera.DisposeAsync(); camera = null; }
            await progress!;
            if (endedEarly || capture.ExitCode != 0 || latestFrame < minimum)
            {
                Console.WriteLine($"INTERRUPTED {latestFrame} {minimum} {capture.ExitCode}");
                return 4; // Reopen the session to recover the untouched fragment.
            }
            await store.SealAsync(latestFrame);
            capture.Dispose();
            capture = null;
            Console.WriteLine($"PAUSED {store.Count} {store.Frames}");
        }
        else if (command == "recover" && capture == null)
        {
            if (store.InterruptedClip == null)
            {
                Console.WriteLine("NO_UNIQUE_FRAGMENT");
                continue;
            }
            // Rebuild into a new staging file. An interrupted repair never
            // displaces the source, and an already sealed slot is not replayed.
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "-v", "error", "-n", "-nostdin", "-progress", "pipe:1",
                    "-protocol_whitelist", "file", "-f", "matroska", "-c:v", "ffv1", "-i", store.InterruptedClip,
                    "-map", "0:v:0", "-c:v", "ffv1", "-pix_fmt", "yuv420p", "-fps_mode", "passthrough" }
            };
            if (audio)
                foreach (var arg in new[] { "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-c:a", "pcm_s16le" })
                    info.ArgumentList.Add(arg);
            else info.ArgumentList.Add("-an");
            var repaired = store.Begin(repairing: true);
            info.ArgumentList.Add(repaired);
            using var repair = Process.Start(info) ?? throw new IOException("Cannot open interrupted clip");
            try
            {
                var output = repair.StandardOutput.ReadToEndAsync();
                await RecorderProcess.WaitForOutput(repair, repaired);
                if (repair.ExitCode != 0) throw new IOException("Cannot decode interrupted clip");
                var last = (await output).Split('\n').Last(x => x.StartsWith("frame="));
                await store.SealAsync(int.Parse(last[6..]));
            }
            finally { if (!repair.HasExited) { repair.Kill(); repair.WaitForExit(); } }
            Console.WriteLine($"RECOVERED {store.Count} {store.Frames}");
        }
        else if (command == "export" && capture == null)
        {
            var target = Path.Combine(Path.GetFullPath(args[0]), "output.mp4");
            var temp = Path.Combine(Path.GetFullPath(args[0]), Guid.NewGuid().ToString("N") + ".mp4");
            var options = RecordingExport.Arguments(Path.GetFileName(await store.WriteManifestAsync(restoring ? temporary : null)), Path.GetFileName(temp), 0, store.Frames,
                                                     1, audio, "", bool.Parse(args[1]));
            using var process = Process.Start(new ProcessStartInfo(RecorderProcess.Encoder, "-nostdin -n -v error -xerror " + options)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetFullPath(args[0]) }) ?? throw new IOException("Export launch failed");
            try
            {
                await RecorderProcess.WaitForOutput(process, temp);
                if (process.ExitCode != 0) throw new IOException("Export failed");
                File.Move(temp, target);
            }
            finally
            {
                if (!process.HasExited) { process.Kill(); process.WaitForExit(); }
                if (File.Exists(temp)) File.Delete(temp);
            }
            Console.WriteLine($"EXPORTED {store.Frames}");
        }
        else if (command == "quit") return 0;
        else throw new InvalidOperationException("Unexpected transition");
    }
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
    stop?.Cancel();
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
    await StopWatching();
}
return 0;
