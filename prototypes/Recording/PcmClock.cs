// Mono 48 kHz PCM from pacat and the macOS microphone helper.
// The owner serializes access and controls startup, mute and device changes.
internal sealed class PcmClock(int capacity)
{
    private readonly short[] ring = new short[capacity];
    private int head, elapsed;
    private long total;
    private double phase, step = 1;
    internal int Count { get; private set; }

    internal void Reset()
    {
        head = Count = elapsed = 0;
        total = 0;
        phase = 0;
        step = 1;
    }

    internal void Push(ReadOnlySpan<short> input)
    {
        foreach (short sample in input)
        {
            ring[(head + Count) % ring.Length] = sample;
            if (Count == ring.Length) head = (head + 1) % ring.Length;
            else Count++;
        }
    }

    internal void TrimStartup(int keep)
    {
        if (Count <= keep) return;
        head = (head + Count - keep) % ring.Length;
        Count = keep;
    }

    internal void Read(Span<short> output, bool mix)
    {
        // Use a one-second mean to absorb the 20 ms packet cadence. Keep
        // 40 ms in reserve and retire excess over 8 s, bounded to 800 ppm.
        total += (long)(Count - output.Length) * output.Length;
        elapsed += output.Length;
        if (elapsed >= 48000)
        {
            step = 1 + Math.Clamp(((double)total / elapsed - 1920) / 384000, -.0008, .0008);
            elapsed = 0;
            total = 0;
        }

        // Do not consume the last samples early if delivery stalls just
        // after a high-water interval. Never stretch a disconnected device.
        double stride = step > 1 && Count < Math.Ceiling(output.Length * step + phase) ? 1 : step;
        int i = 0;
        for (; i < output.Length && Count > 0; i++)
        {
            int a = ring[head], b = Count > 1 ? ring[(head + 1) % ring.Length] : a;
            int sample = (int)(a + (b - a) * phase);
            output[i] = (short)(mix ? (output[i] + sample) / 2 : sample);
            phase += stride;
            int advance = Math.Min((int)phase, Count);
            phase -= advance;
            head = (head + advance) % ring.Length;
            Count -= advance;
        }
        if (Count == 0) phase = 0;
        FillSilence(output[i..], mix);
    }

    // Silence is a zero-valued microphone, not a change of mix weights.
    // Keep the system track at the same gain across mute and input underruns.
    internal static void FillSilence(Span<short> output, bool mix)
    {
        if (!mix) output.Clear();
        else for (int i = 0; i < output.Length; i++) output[i] /= 2;
    }
}
