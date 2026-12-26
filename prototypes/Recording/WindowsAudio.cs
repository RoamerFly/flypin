#if WINDOWS_AUDIO
using System.Diagnostics;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal sealed class WindowsAudio : IAsyncDisposable
{
    private sealed class Input : IDisposable
    {
        private MMDevice? device;
        private WasapiCapture? capture;
        private readonly BufferedWaveProvider queue;
        private readonly IWaveProvider? generator;
        private readonly byte[] generated = [];
        private volatile bool suppress;
        private ISampleProvider samples = null!;
        private float[] data = [];
        private volatile bool closed;

        internal Input(bool system, bool synthetic)
        {
            try
            {
                WaveFormat format;
                if (synthetic)
                {
                    var signal = new SignalGenerator(system ? 44100 : 48000, system ? 2 : 1)
                    {
                        Frequency = system ? 800 : 1200, Gain = 0.4, Type = SignalGeneratorType.Sin
                    };
                    generator = system ? new SampleToWaveProvider(signal) : new SampleToWaveProvider16(signal);
                    format = generator.WaveFormat;
                    generated = new byte[format.AverageBytesPerSecond / 50];
                }
                else
                {
                    using var endpoints = new MMDeviceEnumerator();
                    device = endpoints.GetDefaultAudioEndpoint(system ? DataFlow.Render : DataFlow.Capture, Role.Multimedia);
                    capture = system ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
                    format = capture.WaveFormat;
                    if (format is WaveFormatExtensible ext) format = ext.ToStandardWaveFormat();
                }
                queue = new BufferedWaveProvider(format) {
                    BufferDuration = TimeSpan.FromMilliseconds(500), DiscardOnBufferOverflow = true, ReadFully = true
                };
                var source = queue.ToSampleProvider();
                if (capture != null)
                {
                    capture.DataAvailable += (_, e) => {
                        if (!suppress) queue.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    };
                    capture.RecordingStopped += (_, _) => {
                        if (!closed) Console.Error.WriteLine(system ? "MONITOR_DISCONNECTED" : "MIC_DISCONNECTED");
                    };
                }
                samples = source.WaveFormat.SampleRate == Rate ? source : new WdlResamplingSampleProvider(source, Rate);
                data = new float[Block * samples.WaveFormat.Channels];
                capture?.StartRecording();
            }
            catch { Dispose(); throw; }
        }

        internal void Reset() => queue.ClearBuffer();
        internal void Suppress(bool value)
        {
            suppress = value;
            queue.ClearBuffer();
        }

        internal void Add(float[] output, float gain)
        {
            if (generator != null && !suppress)
                queue.AddSamples(generated, 0, generator.Read(generated, 0, generated.Length));
            int count = samples.Read(data, 0, data.Length);
            int channels = samples.WaveFormat.Channels;
            for (int i = 0; i < count / channels; i++)
            {
                float sum = 0;
                for (int ch = 0; ch < channels; ch++) sum += data[i*channels+ch];
                output[i] += sum * gain / channels;
            }
        }

        public void Dispose()
        {
            closed = true;
            capture?.Dispose();
            device?.Dispose();
        }
    }

    private const int Rate = 48000, Block = Rate / 50;
    private readonly CancellationTokenSource stop = new();
    private readonly NamedPipeServerStream pipe;
    private readonly Input? system, mic;
    private readonly Task pump;
    private volatile bool muted;
    internal string PathName { get; }

    internal WindowsAudio(bool loopback, bool microphone, bool silence, bool synthetic)
    {
        muted = silence;
        string name = "FlyPin-" + Guid.NewGuid().ToString("N");
        PathName = @"\\.\pipe\" + name;
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            if (loopback) system = new Input(true, synthetic);
            if (microphone) mic = new Input(false, synthetic);
            mic?.Suppress(silence);
            pump = Feed(stop.Token);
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

    internal void SetMuted(bool value)
    {
        if (value) muted = true;
        mic?.Suppress(value);
        muted = value;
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
                // Drain muted input too, so old samples cannot play on unmute.
                mic?.Add(mix, muted ? 0 : gain);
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
        try { await pump; }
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
