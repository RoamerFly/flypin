using System.Net.Sockets;

// The helper sends one cropped BGRA frame followed by 1/12 second of PCM.
// Keep both inputs paced by the same clock, including when the screen is still.
internal sealed class MacFrameAudio : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("fp-a-");
    private readonly Socket server = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    internal string Input => "unix:" + Path.Combine(folder.FullName, "a");

    private readonly MacMicrophone? microphone;
    private readonly bool system;

    // Correlate the same 45 windows checked by the disposable desktop test.
    // No PCM, device names or paths are included in this report.
    private sealed class Peaks
    {
        private int offset;
        private readonly int[] input = new int[45], mixed = new int[45];

        internal void Observe(byte[] block, bool beforeMix)
        {
            if (offset >= 62400) return;
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(block.AsSpan());
            var values = beforeMix ? input : mixed;
            for (int i = Math.Max(0, 19200 - offset); i < samples.Length / 2 && offset + i < 62400; i++)
            {
                int index = (offset + i - 19200) / 960;
                values[index] = Math.Max(values[index], Math.Max(Math.Abs((int)samples[i*2]), Math.Abs((int)samples[i*2+1])));
            }
            if (beforeMix) return;
            offset += samples.Length / 2;
            if (offset >= 62400)
                Console.Error.WriteLine($"AUDIO_PEAKS {string.Join(',', input)} {string.Join(',', mixed)}");
        }
    }

    internal MacFrameAudio(MacMicrophone? microphone = null, bool system = true)
    {
        this.microphone = microphone;
        this.system = system;
        try
        {
            server.Bind(new UnixDomainSocketEndPoint(Input[5..]));
            server.Listen(1);
        }
        catch { Dispose(); throw; }
    }

    internal static async Task Forward(Stream source, Stream video, int frameBytes, MacFrameAudio? audio, CameraInput? camera)
    {
        var block = new byte[Math.Min(frameBytes, 131072)];
        var pcm = new byte[48000 * 4 / RecordingExport.Fps];
        NetworkStream? sound = null;
#if FLYPIN_DIAGNOSTICS
        var peaks = audio != null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("FLYPIN_TEST_PEAKS") == "1" ? new Peaks() : null;
#else
        Peaks? peaks = null;
#endif
        try
        {
            while (true)
            {
                int remaining = frameBytes;
                while (remaining > 0)
                {
                    int count = await source.ReadAsync(block.AsMemory(0, Math.Min(block.Length, remaining)));
                    if (count == 0)
                    {
                        if (remaining != frameBytes) throw new EndOfStreamException();
                        return;
                    }
                    if (remaining == frameBytes) camera?.Snapshot();
                    await video.WriteAsync(block.AsMemory(0, count));
                    remaining -= count;
                }
                if (audio == null) continue;
                if (audio.system) await source.ReadExactlyAsync(pcm);
                else Array.Clear(pcm);
                peaks?.Observe(pcm, beforeMix: true);
                if (audio.microphone != null) await audio.microphone.Mix(pcm, audio.system);
                peaks?.Observe(pcm, beforeMix: false);
                if (sound == null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    sound = new NetworkStream(await audio.server.AcceptAsync(timeout.Token), ownsSocket: true);
                }
                await sound.WriteAsync(pcm);
            }
        }
        finally { sound?.Dispose(); }
    }

    public void Dispose()
    {
        server.Dispose();
        folder.Delete(true);
    }
}
