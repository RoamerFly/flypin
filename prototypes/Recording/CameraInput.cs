using System.Buffers;
using System.Threading.Channels;
using System.IO.Pipes;
using System.Diagnostics;
using System.Net.Sockets;

// The desktop encoder must keep receiving frames even when the camera stops.
// Only the selected camera can be opened, once per recording segment.
internal sealed class CameraInput : IAsyncDisposable
{
#if FLYPIN_DIAGNOSTICS
    private static int interruptedFixture;
#endif
    private readonly int Bytes;
    private readonly PictureInPicture pip;
    private readonly CancellationTokenSource stop = new();
    private readonly Socket? listener;
    private readonly NamedPipeServerStream? pipe;
    private readonly DirectoryInfo? directory;
    private readonly Task pump;
    private readonly string path;
    private readonly Lock gate = new();
    private byte[]? latest;
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Give a previously authorized camera time to start before the desktop.
    // A pending permission prompt must not indefinitely block screen capture.
    internal async Task WarmUp()
    {
        await Task.WhenAny(firstFrame.Task, Task.Delay(1500, stop.Token));
        // Serialize the timeout with both possible first-frame outcomes. A
        // delayed continuation must not replace a connected or failed state.
        lock (gate)
        {
            if (!firstFrame.Task.IsCompleted && !stop.IsCancellationRequested)
                Console.Error.WriteLine("CAMERA_WAITING");
        }
    }

    // ScreenCaptureKit can deliver a burst after a scheduling delay. Take
    // each snapshot with its desktop frame, not when FFmpeg reads the socket.
    private readonly Channel<byte[]>? frames = OperatingSystem.IsMacOS()
        ? Channel.CreateBounded<byte[]>(32) : null;

    internal void Snapshot()
    {
        var copy = ArrayPool<byte>.Shared.Rent(Bytes);
        lock (gate)
        {
            if (latest == null) Array.Clear(copy, 0, Bytes);
            else latest.CopyTo(copy, 0);
        }
        if (frames!.Writer.TryWrite(copy)) return;
        ArrayPool<byte>.Shared.Return(copy, clearArray: true);
        throw new IOException("Camera encoder stopped accepting frames");
    }

    internal void FinishFrames() => frames?.Writer.TryComplete();

    internal string Input => pipe == null ? "unix:" + path : path;

    internal CameraInput(string device, PictureInPicture pip)
    {
        this.pip = pip;
        Bytes = checked(pip.Width * pip.Height * 4);
        if (OperatingSystem.IsWindows())
        {
            string name = "FlyPin-Camera-" + Guid.NewGuid().ToString("N");
            path = @"\\.\pipe\" + name;
            pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            pump = Task.WhenAll(Read(device, stop.Token), Feed(stop.Token));
            return;
        }
        listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        directory = Directory.CreateTempSubdirectory("flypin-camera-");
        path = Path.Combine(directory.FullName, "v");
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            pump = Task.WhenAll(Read(device, stop.Token), Feed(stop.Token));
        }
        catch { listener.Dispose(); directory.Delete(true); throw; }
    }

    private async Task Read(string device, CancellationToken token)
    {
        string failure = "CAMERA_LOST";
        bool macHelper = false;
        try
        {
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                CreateNoWindow = true, RedirectStandardOutput = true, UseShellExecute = false,
                ArgumentList = { "-v", "error", "-nostdin" }
            };
#if FLYPIN_DIAGNOSTICS
            if (device == "fixture" && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1")
            {
                if (Environment.GetEnvironmentVariable("FLYPIN_CAMERA_WAIT_PAUSE")=="1" &&
                    Interlocked.Exchange(ref interruptedFixture,1)==0)
                    await Task.Delay(4500,token);
                if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("FLYPIN_CAMERA_DROP") == "missing" &&
                    Interlocked.Exchange(ref interruptedFixture,1)==0) return;
                if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("FLYPIN_CAMERA_DROP") == "1")
                    foreach (var arg in new[] { "-t", "1.5" }) info.ArgumentList.Add(arg);
                if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("FLYPIN_SLOW_CAMERA")=="1")
                    await Task.Delay(700,token);
                var pattern = "testsrc2=size=320x240:rate=12";
                if (OperatingSystem.IsLinux() && RecordingHost.Fixture && Environment.GetEnvironmentVariable("CLOCK_CAMERA") == "1")
                {
                    await Task.Delay(700, token);
                    if (Environment.GetEnvironmentVariable("FLYPIN_TEST_CAMERA_MISSING")=="1" &&
                        Interlocked.Exchange(ref interruptedFixture,1)==0) return;
                    pattern = "color=red:size=320x240:rate=12";
                    if (Environment.GetEnvironmentVariable("CLOCK_CAMERA_DROP") == "1" &&
                        Interlocked.Exchange(ref interruptedFixture, 1) == 0)
                        foreach (var arg in new[] { "-t", "1.25" }) info.ArgumentList.Add(arg);
                }
                pattern = Environment.GetEnvironmentVariable("FLYPIN_TEST_CAMERA_SHAPE") switch
                {
                    "wide" => "color=red:size=640x360:rate=12",
                    "tall" => "color=red:size=360x640:rate=12",
                    _ => pattern
                };
                foreach (var arg in new[] { "-re", "-f", "lavfi", "-i", pattern })
                    info.ArgumentList.Add(arg);
            }
            else
#endif
            if (OperatingSystem.IsMacOS())
            {
                macHelper = true;
                info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FlyPin.Camera")) {
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    UseShellExecute = false, ArgumentList = { device,
                        FormattableString.Invariant($"{pip.Width}"), FormattableString.Invariant($"{pip.Height}"),
                        FormattableString.Invariant($"{pip.Corner}") }
                };
            }
            else if (OperatingSystem.IsWindows())
            {
                var devices = await CameraDevices.WindowsList(RecorderProcess.Encoder, token);
                if (!devices.ContainsKey(device)) return;
                foreach (var arg in new[] { "-f", "dshow", "-use_video_device_timestamps", "false", "-i", "video=" + device })
                    info.ArgumentList.Add(arg);
            }
            else
            {
                if (!CameraDevices.List().Contains(device)) return;
                foreach (var arg in new[] { "-f", "v4l2", "-i", device }) info.ArgumentList.Add(arg);
            }
            if (!OperatingSystem.IsMacOS())
                foreach (var arg in new[] { "-vf", "fps=12," + pip.CameraFilter(),
                "-threads", "1", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1" })
                info.ArgumentList.Add(arg);
            token.ThrowIfCancellationRequested();
            using var process = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? Process.Start(info) ?? throw new IOException("Camera launch failed")
                : RecorderProcess.Start(info);
            try
            {
                bool first = true;
                var frame = new byte[Bytes];
                var spare = new byte[Bytes];
                while (true)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(first ? (OperatingSystem.IsMacOS() ? 45000 : 5000) : 1200);
                    await process.StandardOutput.BaseStream.ReadExactlyAsync(frame, deadline.Token)
                        .AsTask().WaitAsync(deadline.Token);
                    lock (gate)
                    {
                        latest = frame;
                        (frame, spare) = (spare, frame);
                        if (first)
                        {
                            Console.Error.WriteLine("CAMERA_CONNECTED");
                            firstFrame.TrySetResult();
                        }
                    }
                    first = false;
                }
            }
            catch (EndOfStreamException) when (macHelper && !token.IsCancellationRequested)
            {
                // EOF may precede the exit notification. Killing the helper
                // immediately would lose the native authorization result.
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1), token);
                    failure = process.ExitCode switch
                    {
                        7 => "CAMERA_DENIED",
                        8 => "CAMERA_RESTRICTED",
                        _ => "CAMERA_LOST"
                    };
                }
                catch (TimeoutException) { }
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                await process.WaitForExitAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        finally
        {
            lock (gate)
            {
                latest = null;
                firstFrame.TrySetResult();
                if (!token.IsCancellationRequested) Console.Error.WriteLine(failure);
            }
        }
    }

    private async Task Feed(CancellationToken token)
    {
        var output = new byte[Bytes];
        try
        {
            using var socket = listener == null ? null : await listener.AcceptAsync(token);
            using var network = socket == null ? null : new NetworkStream(socket);
            if (pipe != null) await pipe.WaitForConnectionAsync(token);
            Stream stream = (Stream?)pipe ?? network!;
            if (frames != null)
            {
                await foreach (var frame in frames.Reader.ReadAllAsync(token))
                {
                    try { await stream.WriteAsync(frame.AsMemory(0, Bytes), token); }
                    finally { ArrayPool<byte>.Shared.Return(frame, clearArray: true); }
                }
                return;
            }
            var clock = Stopwatch.StartNew();
            long sent = 0;
            while (true)
            {
                lock (gate)
                {
                    if (latest == null) Array.Clear(output);
                    else latest.CopyTo(output, 0);
                }
                await stream.WriteAsync(output, token);
                var wait = ++sent * 1000 / RecordingExport.Fps - clock.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay((int)wait, token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await pump; }
        finally
        {
            FinishFrames();
            if (frames != null)
                while (frames.Reader.TryRead(out var pending))
                    ArrayPool<byte>.Shared.Return(pending, clearArray: true);
            pipe?.Dispose();
            listener?.Dispose();
            stop.Dispose();
            directory?.Delete(true);
        }
    }
}
