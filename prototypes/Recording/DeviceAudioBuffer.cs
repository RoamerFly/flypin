#if WINDOWS_AUDIO
using NAudio.Dsp;
using NAudio.Wave;

// One instance per WASAPI device. A full or empty queue must not be the
// mechanism that synchronizes two independent sample clocks.
internal sealed class DeviceAudioBuffer
{
    internal const int Rate = 48000, Block = Rate / 50;
    private readonly BufferedWaveProvider queue;
    private readonly ISampleProvider source;
    private readonly int channels, inputRate;
    private readonly object gate = new();
    private WdlResampler converter = null!;
    private int blocks, low;
    private bool muted;

    internal DeviceAudioBuffer(WaveFormat format)
    {
        queue = new BufferedWaveProvider(format) {
            BufferDuration = TimeSpan.FromMilliseconds(500), DiscardOnBufferOverflow = true, ReadFully = true
        };
        source = queue.ToSampleProvider();
        inputRate = format.SampleRate;
        channels = format.Channels;
        Reset(false);
    }

    internal void Reset(bool? suppress = null)
    {
        lock (gate)
        {
            if (suppress.HasValue) muted = suppress.Value;
            queue.ClearBuffer();
            // Discard interpolation history as well as pending packets on mute.
            converter = new WdlResampler();
            converter.SetMode(true, inputRate == Rate ? 0 : 2, false);
            converter.SetFeedMode(false);
            converter.SetRates(inputRate, Rate);
            blocks = 0;
            low = int.MaxValue;
        }
    }

    internal void Push(byte[] bytes, int count)
    {
        lock (gate)
            if (!muted) queue.AddSamples(bytes, 0, count);
    }

    internal void Read(float[] output)
    {
        lock (gate)
        {
            if (muted) { Array.Clear(output); return; }
            // Sample the low-water mark over a second, so a burst of WASAPI
            // packets or a delayed timer tick does not immediately change pitch.
            low = Math.Min(low, queue.BufferedBytes / queue.WaveFormat.BlockAlign);
            if (++blocks == 50)
            {
                // Keep 5 ms spare after each 20 ms read. Correct over four
                // seconds, capped at 0.2% even after a long scheduling pause.
                double error = (double)low / inputRate - .025;
                converter.SetRates(inputRate * (1 + Math.Clamp(error / 4, -.002, .002)), Rate);
                blocks = 0;
                low = int.MaxValue;
            }
            int needed = converter.ResamplePrepare(Block, channels, out float[] buffer, out int offset);
            int read = source.Read(buffer, offset, needed * channels);
            int written = converter.ResampleOut(output, 0, read / channels, Block, channels);
            if (written < Block) Array.Clear(output, written * channels, (Block - written) * channels);
        }
    }
}
#endif
