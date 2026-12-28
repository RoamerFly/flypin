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
                if (previous != null && id == previous.Id && previous.Active) return;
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
            if (next == null) Console.Error.WriteLine(system ? "MONITOR_DISCONNECTED" : "MIC_DISCONNECTED");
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
    private readonly Task pump, watcher;
    internal string PathName { get; }

    internal WindowsAudio(bool loopback, bool microphone, bool silence, bool synthetic,
        string? selectedOutput = null, string? selectedMic = null)
    {
        string name = "FlyPin-" + Guid.NewGuid().ToString("N");
        PathName = @"\\.\pipe\" + name;
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            if (loopback) system = new Route(true, synthetic, false, selectedOutput);
            if (microphone) mic = new Route(false, synthetic, silence, selectedMic);
            pump = Feed(stop.Token);
            watcher = Watch(stop.Token);
        }
        catch
        {
            system?.Dispose();
            mic?.Dispose();
            pipe.Dispose();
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

    private async Task Feed(CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token);
        system?.Reset();
        mic?.Reset();
        var mix = new float[Block];
        var pcm = new byte[Block * 2];
        float gain = system != null && mic != null ? 0.5f : 1;
        long sent = 0;
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (await timer.WaitForNextTickAsync(token))
        {
            long due = clock.ElapsedMilliseconds / 20;
            while (sent < due)
            {
                Array.Clear(mix);
                system?.Add(mix, gain);
                // The input rejects muted packets and resets interpolation on each transition.
                mic?.Add(mix, gain);
                for (int i = 0; i < Block; i++)
                {
                    short sample = (short)(Math.Clamp(mix[i], -1, 1) * short.MaxValue);
                    pcm[i*2] = (byte)sample;
                    pcm[i*2+1] = (byte)(sample >> 8);
                }
                await pipe.WriteAsync(pcm, token);
                sent++;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await Task.WhenAll(pump, watcher); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) when (!pipe.IsConnected) { }
        finally
        {
            pipe.Dispose();
            system?.Dispose();
            mic?.Dispose();
            stop.Dispose();
        }
    }
}
#endif
