#if WINDOWS_AUDIO
using System.Diagnostics;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal sealed class WindowsAudio : IAsyncDisposable
{
    internal sealed class AccessDeniedException(bool systemSound, Exception cause)
        : IOException(systemSound ? "Playback capture access denied" : "Microphone capture access denied", cause)
    {
        internal bool SystemSound { get; } = systemSound;
    }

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

#if FLYPIN_DIAGNOSTICS
    // Pass through the same device buffer and resampler as a physical input.
    // The opposite-polarity component would vanish in a mono downmix.
    private sealed class StereoProbe(int rate) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
        private int position;
        public int Read(float[] buffer, int offset, int count)
        {
            for (int i=0; i<count; i+=2)
            {
                double phase = Math.Tau * position / rate;
                position = (position + 1) % rate;
                float opposite = (float)Math.Sin(400 * phase) * .2f;
                buffer[offset+i] = (float)Math.Sin(800 * phase) * .4f + opposite;
                buffer[offset+i+1] = (float)Math.Sin(1600 * phase) * .4f - opposite;
            }
            return count;
        }
    }
#endif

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
        private readonly bool watchMicrophone;
        private long lastPacket;
        // An active endpoint can stop delivering WASAPI packets without a
        // RecordingStopped event. Silence is valid data. Loopback, unlike a
        // microphone, can legitimately produce no packets during silence.
        internal bool Active => !Stopped && (device == null || device.State == DeviceState.Active)
            && (!watchMicrophone || Environment.TickCount64 - Volatile.Read(ref lastPacket) < 2000);
        private void Packet(byte[] bytes, int count)
        {
            if (count == 0) return;
            if (watchMicrophone) Volatile.Write(ref lastPacket, Environment.TickCount64);
            queue.Push(bytes, count);
        }

#if FLYPIN_DIAGNOSTICS
        private long gapStart;
        internal void SimulatePacketLoss() => gapStart = Environment.TickCount64;
#endif
        internal string Id { get; }

        internal Input(bool system, bool synthetic, string id, bool muted)
        {
            // Scope E_ACCESSDENIED to opening WASAPI. A pipe, endpoint query
            // or buffer failure is not evidence of denied capture access.
            bool openingCapture = false;
            try
            {
                Id = id;
                watchMicrophone = !system && !synthetic;
#if FLYPIN_DIAGNOSTICS
                if (synthetic && !system && Environment.GetEnvironmentVariable("FLYPIN_RECORD_LOSS") is "stall" or "quick-stall")
                    watchMicrophone = true;
#endif
                WaveFormat format;
                if (synthetic)
                {
                    ISampleProvider signal = new SignalGenerator(system ? 44100 : 48000, system ? 2 : 1)
                    {
                        Frequency = system ? (id == "B" ? 1600 : 800) : 1200, Gain = 0.4, Type = SignalGeneratorType.Sin
                    };
#if FLYPIN_DIAGNOSTICS
                    var fault = Environment.GetEnvironmentVariable("FLYPIN_TEST_AUDIO_DENIED");
                    if ((system ? fault is "output" or "failure" : fault == "mic") &&
                        Environment.GetCommandLineArgs().Contains("--windows-pattern"))
                    {
                        openingCapture = true;
                        if (fault == "failure") throw new InvalidOperationException("Pattern loopback failed to open");
                        if (system) throw new System.Runtime.InteropServices.COMException("Pattern loopback denied", unchecked((int)0x80070005));
                        throw new UnauthorizedAccessException("Pattern microphone denied");
                    }
                    if (Environment.GetEnvironmentVariable("FLYPIN_TEST_STEREO") == (system ? "1" : "mic"))
                        signal = new StereoProbe(system ? 44100 : 48000);
#endif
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
                    openingCapture = true;
                    capture = system ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
                    format = capture.WaveFormat;
                    openingCapture = false;
                    if (format is WaveFormatExtensible ext) format = ext.ToStandardWaveFormat();
                }
                queue = new DeviceAudioBuffer(format);
                if (muted) queue.Reset(true);
                channels = format.Channels;
                if (capture != null)
                {
                    capture.DataAvailable += (_, e) => Packet(e.Buffer, e.BytesRecorded);
                    capture.RecordingStopped += (_, _) => Stopped = true;
                }
                data = new float[Block * channels];
                lastPacket = Environment.TickCount64;
                if (capture != null)
                {
                    openingCapture = true;
                    capture.StartRecording();
                }
            }
            catch (Exception error) when (openingCapture && (error is UnauthorizedAccessException ||
                error is System.Runtime.InteropServices.COMException && error.HResult == unchecked((int)0x80070005)))
            {
                try { Dispose(); }
                catch (Exception cleanup) when (cleanup is System.Runtime.InteropServices.COMException or
                    UnauthorizedAccessException or InvalidOperationException or NAudio.MmException)
                {
                    Console.Error.WriteLine("AUDIO_RELEASE_FAILED");
                }
                throw new AccessDeniedException(system, error);
            }
            catch { Dispose(); throw; }
        }

        internal void Reset() => queue.Reset();
        internal void Suppress(bool value) => queue.Reset(value);

        internal void Add(float[] output, float gain)
        {
            if (generator != null)
            {
#if FLYPIN_DIAGNOSTICS
                if (gapStart != 0)
                {
                    // Keep the endpoint active. Send 2.7 seconds of actual
                    // silent packets, skip 600 ms, recover for a second,
                    // then stop packets without setting Stopped.
                    long elapsed = Environment.TickCount64 - gapStart;
                    if (elapsed < 2700)
                    {
                        Array.Clear(generated);
                        Packet(generated, generated.Length);
                    }
                    else if (elapsed >= 3300 && elapsed < 4300)
                        Packet(generated, generator.Read(generated, 0, generated.Length));
                }
                else
#endif
                    Packet(generated, generator.Read(generated, 0, generated.Length));
            }
            queue.Read(data);
            for (int i = 0; i < Block; i++)
            {
                int from = i * channels;
                float left = data[from], right = channels == 1 ? left : data[from+1];
                // Keep all additional channels audible on surround endpoints.
                // The common contribution cannot cancel the front stereo pair.
                if (channels > 2)
                {
                    float extra = 0;
                    for (int ch=2; ch<channels; ch++) extra += data[from+ch];
                    left = (left * 2 + extra) / channels;
                    right = (right * 2 + extra) / channels;
                }
                output[i*2] += left * gain;
                output[i*2+1] += right * gain;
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
            if (!system && id == null && Environment.GetEnvironmentVariable("FLYPIN_RECORD_LOSS") is "stall" or "quick-stall")
            {
                lock (gate) current!.SimulatePacketLoss();
                return;
            }
            // A driver can stop capture while the endpoint still enumerates.
            if (id is "stopped" or "stopped-B")
            {
                lock (gate)
                {
                    if (current != null) current.Stopped = true;
                    if (id == "stopped-B") simulated = "B";
                }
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
                if (previous != null)
                {
                    // A device removal can change the default before we poll.
                    // Only a live old stream permits a seamless handoff.
                    if (!previous.Active) id = null;
                    else if (id == previous.Id) return;
                }
                if (id != null && !token.IsCancellationRequested)
                    next = new Input(system, synthetic, id, muted);
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or
                InvalidOperationException or ArgumentException or NotSupportedException or
                UnauthorizedAccessException or AccessDeniedException or NAudio.MmException)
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
    private const int FrameBytes = 2 * sizeof(short) * DeviceAudioBuffer.Rate / RecordingExport.Fps;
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
            // A mute immediately before Pause may predate creation of this
            // tail. Never replay microphone samples into a muted segment.
            var lead = prefix ?? new Tail(new byte[FrameBytes / 2], null);
            pump = Feed(silence && prefix.HasValue ? lead.Muted() : lead, stop.Token);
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
        for (int i = 0; i < mix.Length; i++)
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
        var mix = new float[Block * 2];
        var pcm = new byte[mix.Length * sizeof(short)];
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
