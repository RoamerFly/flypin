internal static class PcmTests
{
    internal static void Run()
    {
        CheckMixGain();
        foreach (int block in new[] { 960, 4000 })
        {
            // A delayed delivery after sustained backlog can leave exactly
            // one complete period available while the correction is positive.
            var full = new PcmClock(16000);
            short[] supply = new short[16000], period = new short[block];
            supply.AsSpan().Fill(4000);
            for (int i = 0; i < 48000 / block; i++)
            {
                full.Push(supply);
                full.Read(period, false);
            }
            full.TrimStartup(block);
            full.Read(period, false);
            if (period.Any(sample => sample != 4000)) throw new Exception("Lost end of available PCM period");
            CheckTone(block);
            foreach (int ppm in new[] { 200, -200, 0 }) Measure(block, ppm);
        }
    }

    internal static void CheckMixGain()
    {
        short[] system = [10000, -10000, 32767, -32768, 1, -1];
        short[] expected = [5000, -5000, 16383, -16384, 0, 0];
        var clock = new PcmClock(16);
        foreach (int count in new[] { system.Length, 2, 0 })
        {
            clock.Push(new short[count]);
            var mixed = system.ToArray();
            clock.Read(mixed, true);
            if (!mixed.SequenceEqual(expected)) throw new Exception($"Mix gain changed with {count} microphone samples");
        }
        var muted = system.ToArray();
        PcmClock.FillSilence(muted, true);
        if (!muted.SequenceEqual(expected)) throw new Exception("Mute changed system gain");
        PcmClock.FillSilence(muted, false);
        if (muted.Any(s => s != 0)) throw new Exception("Muted microphone-only recording was not silent");
        clock.Push([2000, 2000]);
        clock.Read(system, true);
        if (!system.SequenceEqual(new short[] { 6000, -4000, 16383, -16384, 0, 0 }))
            throw new Exception("Mixed period did not preserve gain at the microphone boundary");
    }

    // Reproduce the 200 ms tone measurement used by verify_resume.py.
    // A full queue must not produce a large pitch change after reconnect.
    private static void CheckTone(int block)
    {
        var clock = new PcmClock(block == 960 ? 6720 : 16000);
        short[] packet = new short[960], output = new short[block];
        for (int i = 0; i < packet.Length; ++i)
            packet[i] = (short)(10500 * Math.Sin(Math.Tau * i / 40));
        for (int i = 0; i < 16; ++i) clock.Push(packet);
        int sent = 0;
        double x = 0, y = 0;
        for (int now = 0; now < 57600; now += block)
        {
            while (sent < now)
            {
                clock.Push(packet);
                sent += packet.Length;
            }
            clock.Read(output, false);
            for (int i = 0; i < output.Length && now+i < 57600; i++)
            {
                if (now+i < 48000) continue;
                double angle = Math.Tau * (now+i) / 40;
                x += output[i] * Math.Sin(angle);
                y += output[i] * Math.Cos(angle);
            }
        }
        double level = Math.Sqrt(x*x + y*y) / 4800;
        Console.WriteLine($"PCM block={block} 1200Hz level={level:F1}");
        if (Math.Abs(level - 10500) >= 1700) throw new Exception("Excessive PCM pitch change");
    }

    private static void Measure(int block, int ppm)
    {
        int capacity = block == 960 ? 6720 : 16000;
        var clock = new PcmClock(capacity);
        int fixedDepth = 0, discarded = 0, starved = 0;
        var packet = new short[960];
        var result = new short[block];
        long sent = 0;
        int markers = 0, missing = 0;
        double worst = 0;
        bool high = false;
        // Fixed-size helper reads arrive only after a complete packet.
        // Start with 40 ms buffered and one marker per minute.
        for (long now = 0; now < 2703L * 48000; now += block)
        {
            long available = (now + block + 1920) * (1000000 + ppm) / 1000000;
            while (sent + packet.Length <= available)
            {
                packet.AsSpan().Fill(4000);
                long minute = sent / 2880000;
                long begin = (minute * 2880000 + 48000) * (1000000 + ppm) / 1000000;
                int a = (int)Math.Clamp(begin - sent, 0, packet.Length);
                int b = (int)Math.Clamp(begin + 4800 - sent, 0, packet.Length);
                packet.AsSpan(a, b-a).Fill(16000);
                // Compare an equally sized FIFO consuming exactly one
                // nominal block per tick, without sample rate correction.
                fixedDepth += packet.Length;
                discarded += Math.Max(0, fixedDepth - capacity);
                fixedDepth = Math.Min(capacity, fixedDepth);
                clock.Push(packet);
                sent += packet.Length;
            }
            starved += Math.Max(block - fixedDepth, 0);
            fixedDepth = Math.Max(0, fixedDepth - block);
            bool mix = block == 4000;
            result.AsSpan().Fill(mix ? (short)-2000 : (short)0);
            clock.Read(result, mix);
            for (int i = 0; i < block; ++i)
            {
                if (result[i] < (mix ? 1000 : 4000)) missing++;
                bool pulse = result[i] > (mix ? 4000 : 10000);
                if (pulse && !high)
                {
                    worst = Math.Max(worst, Math.Abs(now+i - (markers*2880000L+48000))/48.0);
                    markers++;
                }
                high = pulse;
            }
        }
        Console.WriteLine($"PCM block={block} ppm={ppm} markers={markers} max_ms={worst:F2} missing={missing} fixed_drop={discarded} fixed_short={starved}");
        if ((ppm > 0 && discarded == 0) || (ppm < 0 && starved == 0))
            throw new Exception("Fixed FIFO did not reproduce clock mismatch");
        if (markers != 46 || missing != 0 || worst > 25) throw new Exception("PCM clock drift");
        clock.Reset();
        result.AsSpan().Fill(999);
        clock.Read(result, true);
        if (result.Any(x => x != 999)) throw new Exception("System audio changed after disconnect");
        clock.Read(result, false);
        if (result.Any(x => x != 0)) throw new Exception("Stale microphone audio after reset");
    }
}
