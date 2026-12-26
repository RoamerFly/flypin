using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed class MacMicrophone : IAsyncDisposable
{
    private readonly Process child;
    private readonly Task pump;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly short[] queue = new short[16000];
    private int head, count;
    private bool muted, started, stalled;
    private readonly SemaphoreSlim available = new(0, 1);
    private void Signal()
    {
        if (available.CurrentCount == 0) available.Release();
    }
    private volatile bool closing;

    internal MacMicrophone(bool muted)
    {
        this.muted = muted;
        child = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "FlyPin.Microphone"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false
        }) ?? throw new IOException("Cannot open microphone");
        pump = Pump();
    }

    internal Task Ready => ready.Task.WaitAsync(TimeSpan.FromSeconds(45));

    private async Task Pump()
    {
        byte[] block = new byte[1920];
        try
        {
            while (!closing)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ready.Task.IsCompleted ? 2 : 45));
                await child.StandardOutput.BaseStream.ReadExactlyAsync(block, timeout.Token);
                lock (queue)
                {
                    if (!muted)
                    {
                        stalled = false;
                        foreach (short sample in MemoryMarshal.Cast<byte, short>(block))
                        {
                            queue[(head + count) % queue.Length] = sample;
                            if (count == queue.Length) head = (head + 1) % queue.Length;
                            else count++;
                        }
                        Signal();
                    }
                }
                if (ready.TrySetResult()) Console.Error.WriteLine("MIC_CONNECTED");
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            if (!closing)
            {
                lock (queue)
                {
                    stalled = true;
                    Signal();
                }
                child.StandardInput.Close();
                if (!ready.TrySetException(new IOException("Microphone unavailable", e)))
                    Console.Error.WriteLine("MIC_DISCONNECTED");
            }
        }
    }

    internal void SetMuted(bool value)
    {
        lock (queue)
        {
            muted = value;
            count = 0;
            Signal();
        }
    }

    internal async Task Mix(byte[] pcm, bool system)
    {
        // Do not turn a late callback into a hole. If input disappears, only
        // the first short frame may wait. Further frames pass through immediately.
        long limit = Environment.TickCount64 + 100;
        while (true)
        {
            lock (queue)
            {
                if (muted || stalled || count >= pcm.Length / 2) break;
                if (Environment.TickCount64 >= limit)
                {
                    stalled = true;
                    Console.Error.WriteLine($"Microphone underrun: {count} samples");
                    break;
                }
            }
            await available.WaitAsync((int)Math.Clamp(limit - Environment.TickCount64, 1, 100));
        }
        lock (queue)
        {
            if (muted) return;
            var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
            // Discard time spent opening the display. Leave one period for callback jitter.
            if (!started)
            {
                int skip = Math.Max(0, count - samples.Length * 2);
                head = (head + skip) % queue.Length;
                count -= skip;
                started = true;
            }
            for (int i = 0; i < samples.Length && count > 0; i++)
            {
                samples[i] = system ? (short)((samples[i] + queue[head]) / 2) : queue[head];
                head = (head + 1) % queue.Length;
                count--;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        closing = true;
        child.StandardInput.Close();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { child.Kill(); await child.WaitForExitAsync(); }
        await pump;
        child.Dispose();
    }
}
