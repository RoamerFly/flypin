using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Net.Sockets;

// Keep microphone identity across reconnects. Only the monitor follows the
// default output. Supply silence on the same PCM timeline during an outage.
internal sealed class PulseInput : IAsyncDisposable
{
    private readonly MonitorRoute? route;
    private readonly string? filter;
    private readonly bool pinned;
    private string Channel => route == null ? "MIC" : "MONITOR";
    private const int BlockSamples = 48000 / 50;
    private const int PairBytes = 2 * sizeof(short);
    private const int Bytes = BlockSamples * PairBytes;
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly string path = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!,
        Guid.NewGuid().ToString("N") + ".pcm");
    private readonly CancellationTokenSource stop = new();
    private readonly Task pump;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => ready.Task;
    private volatile bool interrupted;
    internal bool Interrupted => interrupted;
    private void ReportDisconnect()
    {
        interrupted = true;
        Console.Error.WriteLine(Channel + "_DISCONNECTED");
    }
    // The capture and mixer clocks are independent. Keep two spare 20 ms
    // blocks for delivery jitter, including after a device reconnect.
    private const int StartBlocks = 3;
    // A PcmClock advances according to queue depth, not sample values.
    // Feed both channels in lockstep so interpolation never crosses from
    // left to right and neither channel can drift relative to the other.
    private sealed class StereoQueue
    {
        private readonly PcmClock left = new(7 * BlockSamples), right = new(7 * BlockSamples);
        private readonly short[] l = new short[BlockSamples], r = new short[BlockSamples];
        internal int Count => left.Count;
        internal void Reset() { left.Reset(); right.Reset(); }
        internal void TrimStartup(int keep) { left.TrimStartup(keep); right.TrimStartup(keep); }
        internal void Push(ReadOnlySpan<short> input)
        {
            for (int i = 0; i < BlockSamples; i++)
            {
                l[i] = input[2*i];
                r[i] = input[2*i+1];
            }
            left.Push(l);
            right.Push(r);
        }
        internal void Read(Span<short> output)
        {
            left.Read(l, false);
            right.Read(r, false);
            for (int i = 0; i < BlockSamples; i++)
            {
                output[2*i] = l[i];
                output[2*i+1] = r[i];
            }
        }
    }
    private readonly StereoQueue samples = new();
    private bool muted, playing;
    private int underruns;
    private readonly byte[]? prefix;
    private const int FrameBytes = 48000 * PairBytes / RecordingExport.Fps;
    private readonly byte[] tail = new byte[FrameBytes];
    private long submitted;

    // Only carry PCM already captured before the pause. The next clip
    // starts at the first sample not included in the sealed video frames.
    internal byte[] Remainder(int frames)
    {
        long excess = submitted - (long)frames * FrameBytes;
        if (excess < 0 || excess >= FrameBytes)
            Console.Error.WriteLine($"{Channel}_CUT_SAMPLE_OFFSET {excess / PairBytes}");
        return excess is > 0 and < FrameBytes ? tail[..(int)excess] : [];
    }

    private void Remember(ReadOnlySpan<byte> packet)
    {
        int index = (int)(submitted % FrameBytes);
        int first = Math.Min(FrameBytes - index, packet.Length);
        packet[..first].CopyTo(tail.AsSpan(index));
        packet[first..].CopyTo(tail);
        submitted += packet.Length;
    }

    internal string Input => "unix:" + path;
    internal void SetMuted(bool value)
    {
        lock (samples)
        {
            muted = value;
            samples.Reset();
            playing = false;
        }
    }

    private void Enqueue(byte[] block)
    {
        lock (samples)
        {
            if (muted) return;
            samples.Push(MemoryMarshal.Cast<byte, short>(block));
        }
    }

    private void Next(byte[] output)
    {
        lock (samples)
        {
            if (!muted && samples.Count >= (playing ? 1 : StartBlocks) * BlockSamples)
            {
                playing = true;
                samples.Read(MemoryMarshal.Cast<byte, short>(output.AsSpan()));
                return;
            }
            if (playing) underruns++;
            playing = false;
            Array.Clear(output);
        }
    }

    internal PulseInput(string name, MonitorRoute? route = null, string? filter = null, bool fixedMic = false, byte[]? previous = null)
    {
        this.route = route;
        prefix = previous;
        this.filter = filter;
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        // Named sources cannot be allowed to follow the default. Keep both
        // on the same 48 kHz PCM clock. Only the default monitor consumes
        // FFmpeg Pulse packet timestamps and tracks output route changes.
        pinned = fixedMic || route?.Fixed == true;
        var input = pinned
            ? Task.Factory.StartNew(() => ReadPinned(route == null ? name : name + ".monitor",stop.Token),stop.Token,
                TaskCreationOptions.LongRunning,TaskScheduler.Default)
            : Read(name,stop.Token);
        pump = Task.WhenAll(input, Feed(stop.Token));
    }

    private void ReadPinned(string name, CancellationToken token)
    {
        try
        {
            PinnedPulseSource.Read(name,Bytes,block =>
            {
                Enqueue(block);
                if (ready.Task.IsCompleted) return;
                lock (samples)
                {
                    if (!muted && samples.Count < StartBlocks * BlockSamples) return;
                    if (ready.TrySetResult()) Console.Error.WriteLine(Channel + "_CONNECTED");
                }
            },token);
        }
        catch (Exception error) when (error is IOException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException)
        {
            if (token.IsCancellationRequested) return;
            lock (samples) { samples.Reset(); playing = false; }
            // No automatic substitute. The UI seals this segment and
            // only an explicit Continue may open the selected ID again.
            if (!ready.TrySetException(new IOException(route == null ? "无法打开所选麦克风。" : "无法打开所选播放设备。",error)))
                ReportDisconnect();
        }
    }

    private async Task Read(string name, CancellationToken token)
    {
        bool connected = false, initial = true;
        while (!token.IsCancellationRequested)
        {
            if (!initial && route != null)
            {
                try { name = await route.DefaultOutput(token); }
                catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    await Task.Delay(400, token);
                    continue;
                }
            }
            var info = route != null ? new ProcessStartInfo(RecorderProcess.Encoder)
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "-nostdin", "-v", "error", "-probesize", "32", "-f", "pulse",
                    "-channels", "2", "-stream_name", route.Stream, "-fragment_size", "7680",
                    "-i", name + ".monitor", "-af", filter!, "-ar", "48000", "-ac", "2",
                    "-f", "s16le", "pipe:1" }
            } : new ProcessStartInfo(RecordingHost.AudioToolPath("pacat") ?? throw new IOException("找不到 pacat。"))
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "--record", "--raw", "--device=" + name,
                    "--property=node.dont-reconnect=true", "--channels=2", "--format=s16le",
                    "--rate=48000", "--latency-msec=20" }
            };
            using var source = RecorderProcess.Start(info);
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(token);
            var watcher = route?.Watch(source, name, watch.Token);
            try
            {
                while (true)
                {
                    var block = new byte[Bytes];
                    await source.StandardOutput.BaseStream.ReadExactlyAsync(block, token)
                        .AsTask().WaitAsync(TimeSpan.FromMilliseconds(!connected ? 3000 : 600), token);
                    if (!connected)
                    {
                        initial = false;
                        connected = true;
                        if (prefix == null) ready.TrySetResult();
                        Console.Error.WriteLine(Channel + "_CONNECTED");
                    }
                    Enqueue(block);
                    if (prefix != null && !ready.Task.IsCompleted)
                        lock (samples)
                            if (muted || samples.Count >= StartBlocks * BlockSamples) ready.TrySetResult();
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException)
            {
                if (token.IsCancellationRequested) return;
                if (initial && route != null)
                {
                    ready.TrySetException(new IOException("无法打开系统声音。"));
                    return;
                }
                // A cold default mic may need another try before its first PCM
                // block. Only loss of a live stream interrupts an active take.
                // Latch the failure before waiting for the route watcher.
                if (connected) ReportDisconnect();
                else if (initial) Console.Error.WriteLine("MIC_RETRY");
                initial = false;
                connected = false;
                lock (samples) { samples.Reset(); playing = false; }
            }
            finally
            {
                watch.Cancel();
                if (!source.HasExited) source.Kill();
                await source.WaitForExitAsync();
                if (watcher != null) await watcher;
            }
            await Task.Delay(200, token);
        }
    }

    private async Task Feed(CancellationToken token)
    {
        // Start the PCM timeline when the mixer actually opens its input.
        // X11/Pulse initialization time must not become a microphone delay.
        using var client = await listener.AcceptAsync(token);
        using var pipe = new NetworkStream(client);
        // Named Pulse streams open after Start. Keep their newest jitter
        // reserve even on the first clip. Resetting it here forces Next()
        // to write silence while the same stream fills a second time.
        lock (samples)
        {
            if (!pinned && prefix == null) samples.Reset();
            else samples.TrimStartup(StartBlocks * BlockSamples);
        }
        if (prefix is { Length: > 0 })
        {
            await pipe.WriteAsync(prefix, token);
            Remember(prefix);
        }
        var data = new byte[Bytes];
        var clock = Stopwatch.StartNew();
        long sent = 0;
        using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (await tick.WaitForNextTickAsync(token))
        {
            // PeriodicTimer coalesces missed ticks. Account for every elapsed
            // block so scheduling delays cannot shorten the audio track.
            long due = clock.ElapsedMilliseconds / 20;
            while (sent < due)
            {
                Next(data);
                await pipe.WriteAsync(data, token);
                Remember(data);
                sent++;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await pump; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) when (stop.IsCancellationRequested) { }
        finally
        {
            Console.Error.WriteLine($"{Channel}_UNDERRUNS {underruns}");
            listener.Dispose();
            File.Delete(path);
            stop.Dispose();
        }
    }
}
