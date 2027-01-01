#if WINDOWS_AUDIO
using System.Diagnostics;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal sealed class WindowsAudio : IAsyncDisposable
{
    // Read endpoint metadata only. Capture is created later, after Start.
    internal static RecordingAudioDevice[] ListDevices()
    {
        using var endpoints = new MMDeviceEnumerator();
        var result = new List<RecordingAudioDevice>();
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
            foreach (var device in endpoints.EnumerateAudioEndPoints(flow, DeviceState.Active))
                using (device)
                {
                    try { result.Add(new(device.ID, device.FriendlyName, flow == DataFlow.Render)); }
                    catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
                    {
                        // A device can be removed between enumeration and reading its properties.
                    }
                }
        return result.ToArray();
    }

    private sealed class Input : IDisposable
    {
        private MMDevice? device;
        private WasapiCapture? capture;
        private readonly DeviceAudioBuffer queue;
        private readonly IWaveProvider? generator;
        private readonly byte[] generated = [];
        private readonly int channels;
        private float[] data = [];
        internal volatile bool Stopped;
        internal bool Active => !Stopped && (device == null || device.State == DeviceState.Active);
        internal string Id { get; }

        internal Input(bool system, bool synthetic, string id, bool muted)
        {
            try
            {
                Id = id;
                WaveFormat format;
                if (synthetic)
                {
                    var signal = new SignalGenerator(system ? 44100 : 48000, system ? 2 : 1)
                    {
                        Frequency = system ? (id == "B" ? 1600 : 800) : 1200, Gain = 0.4, Type = SignalGeneratorType.Sin
                    };
                    generator = system ? new SampleToWaveProvider(signal) : new SampleToWaveProvider16(signal);
                    format = generator.WaveFormat;
                    generated = new byte[format.AverageBytesPerSecond / 50];
                }
                else
                {
                    using var endpoints = new MMDeviceEnumerator();
                    device = endpoints.GetDevice(id);
                    if (device.State != DeviceState.Active)
                        throw new InvalidOperationException("Audio endpoint unavailable");
                    capture = system ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
                    format = capture.WaveFormat;
                    if (format is WaveFormatExtensible ext) format = ext.ToStandardWaveFormat();
                }
                queue = new DeviceAudioBuffer(format);
                if (muted) queue.Reset(true);
                channels = format.Channels;
                if (capture != null)
                {
                    capture.DataAvailable += (_, e) => {
                        queue.Push(e.Buffer, e.BytesRecorded);
                    };
                    capture.RecordingStopped += (_, _) => Stopped = true;
                }
                data = new float[Block * channels];
                capture?.StartRecording();
            }
            catch { Dispose(); throw; }
        }

        internal void Reset() => queue.Reset();
        internal void Suppress(bool value) => queue.Reset(value);

        internal void Add(float[] output, float gain)
        {
            if (generator != null)
                queue.Push(generated, generator.Read(generated, 0, generated.Length));
            queue.Read(data);
            for (int i = 0; i < Block; i++)
            {
                float sum = 0;
                for (int ch = 0; ch < channels; ch++) sum += data[i*channels+ch];
                output[i] += sum * gain / channels;
            }
        }

        public void Dispose()
        {
            try { capture?.Dispose(); }
            catch (System.Runtime.InteropServices.COMException) when (Stopped) { }
            finally { device?.Dispose(); }
        }
    }

    // Keep the pipe and its clock running while a device disappears. Only
    // swap the capture object under the mixer lock, never open a driver there.
    private sealed class Route : IDisposable
    {
        private readonly bool system, synthetic, followDefault;
        private readonly string initial;
        private readonly object gate = new();
        private Input? current;
        private volatile bool muted;
        private volatile string? simulated = "A";
        internal volatile bool Interrupted;

        internal Route(bool system, bool synthetic, bool muted, string? selected)
        {
            this.system = system;
            this.synthetic = synthetic;
            this.muted = muted;
            followDefault = system && selected == null;
            initial = synthetic ? "A" : selected ?? DefaultId(system);
            current = new Input(system, synthetic, initial, muted);
        }

        private static string DefaultId(bool system)
        {
            using var endpoints = new MMDeviceEnumerator();
            using var device = endpoints.GetDefaultAudioEndpoint(system ? DataFlow.Render : DataFlow.Capture,
                Role.Multimedia);
            return device.ID;
        }

        internal void Simulate(string? id)
        {
            if (!synthetic) throw new InvalidOperationException();
#if FLYPIN_DIAGNOSTICS
            // A driver can stop capture while the endpoint still enumerates.
            if (id == "stopped")
            {
                lock (gate)
                    if (current != null) current.Stopped = true;
                return;
            }
#endif
            simulated = id;
        }

        internal void Reset() { lock (gate) current?.Reset(); }
        internal void Suppress(bool value)
        {
            lock (gate)
            {
                muted = value;
                current?.Suppress(value);
            }
        }

        internal void Add(float[] output, float gain)
        {
            lock (gate)
                if (current is { Stopped: false } source && !muted) source.Add(output, gain);
        }

        internal void Refresh(CancellationToken token)
        {
            var previous = current;
            Input? next = null;
            try
            {
                // Follow only an unpinned playback route. A selected device
                // must reconnect by ID, never switch to a different endpoint.
                string? id = synthetic ? simulated : followDefault ? DefaultId(true) : initial;
                if (!system && id != initial) id = null;
                if (previous != null && id == previous.Id)
                {
                    if (previous.Active) return;
                    // RecordingStopped is a real interruption even when the
                    // same endpoint is already available again. Report loss
                    // before retrying it on the next poll so the UI can pause.
                    id = null;
                }
                if (id != null && !token.IsCancellationRequested)
                    next = new Input(system, synthetic, id, muted);
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or
                InvalidOperationException or ArgumentException or NotSupportedException or
                UnauthorizedAccessException or NAudio.MmException)
            {
                // Unplugged endpoints may remain listed until the next refresh.
            }

            if (next == null && previous == null) return;
            lock (gate)
            {
                next?.Suppress(muted);
                current = next;
            }
            if (next == null)
            {
                Interrupted = true;
                Console.Error.WriteLine(system ? "MONITOR_DISCONNECTED" : "MIC_DISCONNECTED");
            }
            else if (previous == null) Console.Error.WriteLine(system ? "MONITOR_CONNECTED" : "MIC_CONNECTED");
            else if (system) Console.Error.WriteLine("MONITOR_CHANGED");
            // A driver can fail while releasing an unplugged endpoint. Keep
            // watching both routes so the next device change is still handled.
            try { previous?.Dispose(); }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or
                InvalidOperationException or NAudio.MmException) { Console.Error.WriteLine("AUDIO_RELEASE_FAILED"); }
        }

        public void Dispose() => current?.Dispose();
    }

    private const int Block = DeviceAudioBuffer.Block;
    private readonly CancellationTokenSource stop = new();
    private readonly NamedPipeServerStream pipe;
    private readonly Route? system, mic;
    internal bool Interrupted => system?.Interrupted == true || mic?.Interrupted == true;
    private readonly Task pump, watcher;
    // FFmpeg stops on a whole video frame. Retain only the already-mixed
    // fraction that won't fit in that frame, never samples from the pause.
    private const int FrameBytes = 2 * 48000 / RecordingExport.Fps;
    internal readonly record struct Tail(byte[] Mix, byte[]? Monitor)
    {
        // A mute request must exclude the preceding microphone samples,
        // while loopback keeps playing at its original gain.
        internal Tail Muted() => new(Monitor ?? [], Monitor);
    }

    private readonly byte[] tail = new byte[FrameBytes];
    private readonly byte[]? monitorTail;
    private long submitted;

    private void Remember(byte[] packet, byte[]? monitor)
    {
        int offset = (int)(submitted % FrameBytes);
        int first = Math.Min(FrameBytes - offset, packet.Length);
        void Copy(byte[] source, byte[] buffer)
        {
            source.AsSpan(0, first).CopyTo(buffer.AsSpan(offset));
            source.AsSpan(first).CopyTo(buffer);
        }
        Copy(packet, tail);
        if (monitorTail != null) Copy(monitor ?? packet, monitorTail);
        submitted += packet.Length;
    }

    // Only the caller that has joined the pipe pump may take its final samples.
    internal Tail Remainder(int frames)
    {
        long length = submitted - (long)frames * FrameBytes;
        if (length is <= 0 or >= FrameBytes) return new([], null);
        // The last sealed frame ends exactly at the ring's index zero.
        return new(tail[..(int)length], monitorTail?[..(int)length]);
    }

    internal string PathName { get; }

    internal WindowsAudio(bool loopback, bool microphone, bool silence, bool synthetic,
        string? selectedOutput, string? selectedMic, Tail? prefix)
    {
        string name = "FlyPin-" + Guid.NewGuid().ToString("N");
        PathName = @"\\.\pipe\" + name;
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            if (loopback) system = new Route(true, synthetic, false, selectedOutput);
            if (microphone) mic = new Route(false, synthetic, silence, selectedMic);
            if (loopback && microphone) monitorTail = new byte[FrameBytes];
            pump = Feed(prefix ?? new Tail(new byte[FrameBytes / 2], null), stop.Token);
            watcher = Watch(stop.Token);
        }
        catch
        {
            pipe.Dispose();
            Release(system);
            Release(mic);
            stop.Dispose();
            throw;
        }
    }

    internal void SetMuted(bool value) => mic?.Suppress(value);

    internal void Simulate(bool output, string? id) => (output ? system : mic)?.Simulate(id);

    private async Task Watch(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(token))
        {
            system?.Refresh(token);
            mic?.Refresh(token);
        }
    }

    private static void Encode(float[] mix, byte[] pcm)
    {
        for (int i = 0; i < Block; i++)
        {
            short sample = (short)(Math.Clamp(mix[i], -1, 1) * short.MaxValue);
            pcm[i*2] = (byte)sample;
            pcm[i*2+1] = (byte)(sample >> 8);
        }
    }

    private async Task Feed(Tail prefix, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token);
        system?.Reset();
        mic?.Reset();
        var mix = new float[Block];
        var pcm = new byte[Block * 2];
        float gain = system != null && mic != null ? 0.5f : 1;
        long sent = 0;
        var clock = Stopwatch.StartNew();
        var monitor = monitorTail == null ? null : new byte[pcm.Length];
        if (prefix.Mix.Length > 0)
        {
            await pipe.WriteAsync(prefix.Mix, token);
            Remember(prefix.Mix, prefix.Monitor);
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (await timer.WaitForNextTickAsync(token))
        {
            long due = clock.ElapsedMilliseconds / 20;
            while (sent < due)
            {
                Array.Clear(mix);
                system?.Add(mix, gain);
                if (monitor != null) Encode(mix, monitor);
                // The input rejects muted packets and resets interpolation on each transition.
                mic?.Add(mix, gain);
                Encode(mix, pcm);
                await pipe.WriteAsync(pcm, token);
                Remember(pcm, monitor);
                sent++;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await pump; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) when (!pipe.IsConnected) { }
        finally
        {
            // Signal EOF to FFmpeg before waiting on any endpoint driver.
            pipe.Dispose();
            try { await watcher; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                Release(system);
                Release(mic);
                stop.Dispose();
            }
        }
    }

    private static void Release(Route? route)
    {
        try { route?.Dispose(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or
            InvalidOperationException or NAudio.MmException) { Console.Error.WriteLine("AUDIO_RELEASE_FAILED"); }
    }
}
#endif
