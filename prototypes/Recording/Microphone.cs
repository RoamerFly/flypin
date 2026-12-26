using System.Diagnostics;
using System.Net.Sockets;

// Keep the selected source for the whole session, including reconnects.
// Maintain the mixer clock when the input disappears; never reopen a default mic.
internal sealed class Microphone : IAsyncDisposable
{
    private const int Bytes = 48000 * 2 / 50;
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly string path = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!,
        Guid.NewGuid().ToString("N") + ".pcm");
    private readonly CancellationTokenSource stop = new();
    private readonly Task pump;
    // The capture and mixer clocks are independent. Keep two spare 20 ms
    // blocks for delivery jitter, including after a device reconnect.
    private const int StartBlocks = 3;
    private readonly Queue<byte[]> samples = new();
    private bool muted, playing;
    private int underruns;

    internal string Input => "unix:" + path;
    internal void SetMuted(bool value)
    {
        lock (samples)
        {
            muted = value;
            samples.Clear();
            playing = false;
        }
    }

    private void Enqueue(byte[] block)
    {
        lock (samples)
        {
            if (muted) return;
            if (samples.Count >= 7) samples.Dequeue();
            samples.Enqueue(block);
        }
    }

    private byte[] Next(byte[] silence)
    {
        lock (samples)
        {
            if (muted) return silence;
            if (!playing && samples.Count < StartBlocks) return silence;
            if (samples.TryDequeue(out var block))
            {
                playing = true;
                return block;
            }
            underruns++;
            playing = false;
            return silence;
        }
    }

    internal Microphone(string name)
    {
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        pump = Task.WhenAll(Read(name, stop.Token), Feed(stop.Token));
    }

    private async Task Read(string name, CancellationToken token)
    {
        bool connected = false, initial = true;
        while (!token.IsCancellationRequested)
        {
            var info = new ProcessStartInfo("pacat")
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "--record", "--raw", "--device=" + name,
                    "--property=node.dont-reconnect=true", "--channels=1", "--format=s16le",
                    "--rate=48000", "--latency-msec=20" }
            };
            using var source = RecorderProcess.Start(info);
            try
            {
                while (true)
                {
                    var block = new byte[Bytes];
                    await source.StandardOutput.BaseStream.ReadExactlyAsync(block, token)
                        .AsTask().WaitAsync(TimeSpan.FromMilliseconds(600), token);
                    if (!connected)
                    {
                        connected = true;
                        Console.Error.WriteLine("MIC_CONNECTED");
                    }
                    Enqueue(block);
                }
            }
            catch (Exception e) when (e is EndOfStreamException or TimeoutException)
            {
                if (initial || connected) Console.Error.WriteLine("MIC_DISCONNECTED");
                initial = false;
                connected = false;
                lock (samples) { samples.Clear(); playing = false; }
            }
            finally
            {
                if (!source.HasExited) source.Kill();
                await source.WaitForExitAsync();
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
        lock (samples) samples.Clear();
        var silence = new byte[Bytes];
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
                var data = Next(silence);
                await pipe.WriteAsync(data, token);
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
            Console.Error.WriteLine($"MIC_UNDERRUNS {underruns}");
            listener.Dispose();
            File.Delete(path);
            stop.Dispose();
        }
    }
}
