using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed class MacMicrophone : IAsyncDisposable
{
    internal sealed class PermissionException(bool restricted, Exception inner)
        : IOException(restricted ? "麦克风访问受系统限制。" : "麦克风访问被拒绝。", inner)
    {
        internal bool Restricted { get; } = restricted;
    }

    private readonly Process child;
    private readonly Task pump;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Mirror the capture helper's twelve queued picture periods plus its
    // two-period startup reserve. A slow pipe must not evict the matching
    // microphone samples while SCK keeps buffering their system audio.
    private const int Period = 48000 / RecordingExport.Fps;
    private readonly StereoQueue queue = new(14 * Period, Period);
    private bool muted, started, stalled;
    private readonly SemaphoreSlim available = new(0, 1);
    private void Signal()
    {
        if (available.CurrentCount == 0) available.Release();
    }
    private volatile bool closing, disconnected;
    internal bool Disconnected => disconnected;

    private static ProcessStartInfo Helper() => new(Path.Combine(AppContext.BaseDirectory, "FlyPin.Microphone"))
    {
        RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false
    };

    internal static async Task<RecordingAudioDevice[]> ListDevices()
    {
        var info = Helper();
        info.ArgumentList.Add("--list");
        info.StandardOutputEncoding = System.Text.Encoding.UTF8;
        using var process = Process.Start(info) ?? throw new IOException("无法获取麦克风列表。");
        process.StandardInput.Close();
        try
        {
            var names = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            if (process.ExitCode != 0) throw new IOException("无法获取麦克风列表。");
            var devices = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(await names)
                ?? throw new IOException("无法读取麦克风列表。");
            return devices.Select(d => new RecordingAudioDevice(d.Key, d.Value, false))
                .Where(d => d.Valid && d.Id.StartsWith("av:", StringComparison.Ordinal)).ToArray();
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    internal MacMicrophone(bool muted, string? selectedMic = null)
    {
        this.muted = muted;
        var info = Helper();
        info.ArgumentList.Add("--stereo");
        if (selectedMic != null) info.ArgumentList.Add(selectedMic);
        child = Process.Start(info) ?? throw new IOException("Cannot open microphone");
        pump = Pump();
    }

    internal Task Ready => ready.Task.WaitAsync(TimeSpan.FromSeconds(45));

    private async Task Pump()
    {
        byte[] block = new byte[960 * 2 * sizeof(short)];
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
                        queue.Push(MemoryMarshal.Cast<byte, short>(block));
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
                disconnected = true;
                lock (queue)
                {
                    stalled = true;
                    Signal();
                }
                IOException failure = new("Microphone unavailable", e);
                if (!ready.Task.IsCompleted && e is EndOfStreamException)
                {
                    // EOF may arrive before the helper exit is observable.
                    // Closing stdin first can trigger its normal shutdown path.
                    try
                    {
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1));
                        if (child.ExitCode is 7 or 8)
                            failure = new PermissionException(child.ExitCode == 8, e);
                    }
                    catch (TimeoutException) { }
                }
                child.StandardInput.Close();
                if (!ready.TrySetException(failure))
                    Console.Error.WriteLine("MIC_DISCONNECTED");
            }
        }
    }

    internal void SetMuted(bool value)
    {
        lock (queue)
        {
            muted = value;
            queue.Reset();
            started = false;
            Signal();
        }
    }

    internal async Task Mix(byte[] pcm, bool system)
    {
        // A delayed CoreAudio callback can deliver several periods at once.
        // Wait only when short of a full frame, bounded by three frame periods.
        // Disconnect and mute signal the wait immediately. A silent source
        // can exhaust this allowance only once until fresh input arrives.
        const int budgetMs = 3000 / RecordingExport.Fps;
        long limit = Environment.TickCount64 + budgetMs;
        while (true)
        {
            lock (queue)
            {
                if (muted || stalled || queue.Count >= Period) break;
                if (Environment.TickCount64 >= limit)
                {
                    stalled = true;
                    Console.Error.WriteLine($"Microphone underrun: {queue.Count} samples");
                    break;
                }
            }
            await available.WaitAsync((int)Math.Clamp(limit - Environment.TickCount64, 1, budgetMs));
        }
        lock (queue)
        {
            var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
            if (muted)
            {
                PcmClock.FillSilence(samples, system);
                return;
            }
            // Discard time spent opening the display. Leave one period for callback jitter.
            if (!started)
            {
                queue.TrimStartup(Period * 2);
                started = true;
            }
            queue.Read(samples, system);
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
