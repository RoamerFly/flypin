using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed class MacMicrophone : IAsyncDisposable
{
    private readonly Process child;
    private readonly Task pump;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly short[] queue = new short[16000];
    private int head, count;
    private bool muted, started;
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
                        foreach (short sample in MemoryMarshal.Cast<byte, short>(block))
                        {
                            queue[(head + count) % queue.Length] = sample;
                            if (count == queue.Length) head = (head + 1) % queue.Length;
                            else count++;
                        }
                    }
                }
                if (ready.TrySetResult()) Console.Error.WriteLine("MIC_CONNECTED");
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            if (!closing)
            {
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
        }
    }

    internal void Mix(byte[] pcm, bool system)
    {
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
