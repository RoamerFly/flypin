using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;

// Isolated Linux fixture: a second virtual monitor simulates an independent mic.
// Maintain the mixer clock when the input disappears; never reopen a default mic.
internal sealed class Microphone : IAsyncDisposable
{
    private const int Bytes = 48000 * 2 / 50;
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly string path = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!,
        Guid.NewGuid().ToString("N") + ".pcm");
    private readonly CancellationTokenSource stop = new();
    private readonly Task pump;
    private readonly Channel<byte[]> samples = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest });
    private volatile bool muted;

    internal string Input => "unix:" + path;
    internal void SetMuted(bool value) => muted = value;

    internal Microphone()
    {
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        pump = Task.WhenAll(Read(stop.Token), Feed(stop.Token));
    }

    private async Task Read(CancellationToken token)
    {
        bool connected = false;
        while (!token.IsCancellationRequested)
        {
            var info = new ProcessStartInfo("pacat")
            {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { "--record", "--raw", "--device=flypin_mic.monitor",
                    "--property=node.dont-reconnect=true", "--channels=1", "--format=s16le",
                    "--rate=48000", "--latency-msec=20" }
            };
            using var source = Process.Start(info) ?? throw new IOException("Cannot open virtual mic");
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
                    if (!muted) samples.Writer.TryWrite(block);
                }
            }
            catch (Exception e) when (e is EndOfStreamException or TimeoutException)
            {
                if (connected) Console.Error.WriteLine("MIC_DISCONNECTED");
                connected = false;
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
        while (samples.Reader.TryRead(out _)) { }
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
                var data = samples.Reader.TryRead(out var block) && !muted ? block : silence;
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
        finally { listener.Dispose(); File.Delete(path); stop.Dispose(); }
    }
}
