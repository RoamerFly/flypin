using System.Diagnostics;
using System.Net.Sockets;

// The desktop encoder must keep receiving frames even when the camera stops.
// Only the selected camera can be opened, once per recording segment.
internal sealed class CameraInput : IAsyncDisposable
{
    private const int Bytes = 320 * 240 * 4;
    private readonly CancellationTokenSource stop = new();
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("flypin-camera-");
    private readonly Task pump;
    private readonly string path;
    private readonly Lock gate = new();
    private byte[]? latest;
    internal string Input => "unix:" + path;

    internal CameraInput(string device)
    {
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
        try
        {
            var info = new ProcessStartInfo(RecorderProcess.Encoder)
            {
                RedirectStandardOutput = true, UseShellExecute = false,
                ArgumentList = { "-v", "error", "-nostdin" }
            };
            if (device == "fixture" && Environment.GetEnvironmentVariable("FLYPIN_XVFB_CAMERA") == "1")
                foreach (var arg in new[] { "-re", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=12" })
                    info.ArgumentList.Add(arg);
            else
            {
                if (!CameraDevices.List().Contains(device)) return;
                foreach (var arg in new[] { "-f", "v4l2", "-i", device }) info.ArgumentList.Add(arg);
            }
            foreach (var arg in new[] { "-vf", "fps=12,scale=320:240:force_original_aspect_ratio=decrease," +
                "format=rgba,pad=320:240:(ow-iw)/2:(oh-ih)/2:color=black@0",
                "-threads", "1", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1" })
                info.ArgumentList.Add(arg);
            using var process = RecorderProcess.Start(info);
            try
            {
                bool first = true;
                var frame = new byte[Bytes];
                var spare = new byte[Bytes];
                while (true)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(first ? 5000 : 1200);
                    await process.StandardOutput.BaseStream.ReadExactlyAsync(frame, deadline.Token);
                    lock (gate)
                    {
                        latest = frame;
                        (frame, spare) = (spare, frame);
                    }
                    if (first) Console.Error.WriteLine("CAMERA_CONNECTED");
                    first = false;
                }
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
            lock (gate) latest = null;
            if (!token.IsCancellationRequested) Console.Error.WriteLine("CAMERA_LOST");
        }
    }

    private async Task Feed(CancellationToken token)
    {
        var output = new byte[Bytes];
        try
        {
            using var socket = await listener.AcceptAsync(token);
            using var stream = new NetworkStream(socket);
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
        finally { listener.Dispose(); stop.Dispose(); directory.Delete(true); }
    }
}
