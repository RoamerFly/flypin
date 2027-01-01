using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

PcmTests.Run();

const int seconds = 45 * 60 + 3;
foreach (var (rate, ppm, batch) in new[] { (44100, 150, 1), (48000, -200, 1), (48000, 180, 3), (44100, -150, 3) })
{
    var before = Measure(rate, ppm, batch, false);
    var after = Measure(rate, ppm, batch, true);
    if (ppm > 0 ? before.delay < 350 : before.gaps < 5000)
        throw new Exception("Baseline did not reproduce the clock error");
    if (after.delay > 15 || after.gaps > 0)
        throw new Exception("Excess drift or missing samples after warm-up");
}
// Deliver 60 ms packets only when all three blocks have actually elapsed.
// Measure drift separately from the resulting fixed 40 ms delivery delay.
foreach (var (rate, ppm) in new[] { (44100, 150), (48000, -200) })
{
    var late = Measure(rate, ppm, 3, true, delayed: true);
    if (late.delay > 15 || late.gaps != 0) throw new Exception("Batched delivery lost synchronization");
}
Console.WriteLine("PASS 45-minute independent sample clocks");

foreach (int rate in new[] { 44100, 48000, 96000 })
{
    var buffer = new DeviceAudioBuffer(WaveFormat.CreateIeeeFloatWaveFormat(rate, 2));
    var input = new byte[rate / 10 * 2 * sizeof(float)];
    MemoryMarshal.Cast<byte,float>(input.AsSpan()).Fill(.8f);
    var output = new float[960 * 2];
    buffer.Push(input, input.Length);
    buffer.Read(output);
    if (output[^1] < .7f) throw new Exception("No initial audio");
    buffer.Reset(true);
    buffer.Push(input, input.Length);
    buffer.Read(output);
    if (output.Any(s => s != 0)) throw new Exception("Muted output leaked");
    buffer.Reset(false);
    buffer.Read(output);
    if (output.Any(s => s != 0)) throw new Exception("Old samples replayed");
    buffer.Push(input, input.Length);
    buffer.Read(output);
    if (output[^1] < .7f) throw new Exception("Fresh input lost after unmute");
}
Console.WriteLine("PASS stereo mute reset and fresh signal");

static (double delay, int gaps) Measure(int rate, int ppm, int batch, bool adjust, bool delayed = false)
{
    var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
    var input = new DeviceAudioBuffer(format);
    // The former fixed-ratio path runs against the same packets as a control.
    var queue = new BufferedWaveProvider(format) {
        BufferDuration = TimeSpan.FromMilliseconds(500), DiscardOnBufferOverflow = true, ReadFully = true
    };
    ISampleProvider fixedRate = queue.ToSampleProvider();
    if (rate != 48000) fixedRate = new WdlResamplingSampleProvider(fixedRate, 48000);
    var packet = new byte[4 * (batch * rate / 50 + 4)];
    var output = new float[960];
    int gaps = 0, markers = 0;
    double delay = 0;
    long lastPulse = -48000;
    long position = 0;
    int lag = delayed ? batch - 1 : 0;
    for (int block = -lag; block < seconds * 50; block++)
    {
        if (block % batch == 0)
        {
            // Every minute, mark 100 ms on the source timeline. A nonzero
            // floor makes zero padding distinguishable from genuine silence.
            int consecutive = Math.Min(batch, seconds * 50 - block);
            long end = (block + consecutive) * (long)rate * (1000000 + ppm) / 50000000;
            int count = (int)(end - position);
            var samples = MemoryMarshal.Cast<byte,float>(packet.AsSpan(0,count*4));
            long tick = block % 3000;
            samples.Fill(.2f);
            if (tick + consecutive > 50 && tick < 55)
            {
                int first = (int)((block / 3000 * 3000L + 50) * rate * (1000000 + ppm) / 50000000 - position);
                int last = (int)((block / 3000 * 3000L + 55) * rate * (1000000 + ppm) / 50000000 - position);
                samples[Math.Max(first,0)..Math.Min(last,count)].Fill(.8f);
            }
            if (adjust) input.Push(packet, count*4);
            else queue.AddSamples(packet, 0, count*4);
            position = end;
        }
        if (adjust) input.Read(output);
        else fixedRate.Read(output, 0, output.Length);
        for (int i = 0; i < output.Length; i++)
        {
            // The resampling filter rings at a marker's falling edge.
            // Check the .2 floor outside a 2 ms band around that transition.
            long sincePulse = block * 960L + i - lastPulse;
            if (block >= 30 * 50 && Math.Abs(sincePulse - 4800) > 96 && output[i] < .16f) gaps++;
            // Do not count a zero-padded hole inside the same 100 ms pulse twice.
            if (output[i] > .5f && block * 960L + i - lastPulse > 24000)
            {
                long expected = (markers * 60L + 1) * 48000;
                delay = Math.Max(delay, Math.Abs(block * 960L + i - expected) / 48.0);
                lastPulse = block * 960L + i;
                markers++;
            }
        }
    }
    Console.WriteLine($"adaptive={adjust} rate={rate} ppm={ppm} batch={batch} lag_ms={lag * 20} markers={markers} max_ms={delay:F2} gaps={gaps}");
    if (markers != 46) throw new Exception("Missing marker");
    return (delay, gaps);
}
