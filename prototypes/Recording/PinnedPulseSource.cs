using System.Runtime.InteropServices;

// A Pulse server may move an ordinary recording to its default source as
// soon as a device disappears. Checking the route afterwards is too
// late: samples from a different device can already be in the mixer.
internal static class PinnedPulseSource
{
    private const string Pulse = "libpulse.so.0";
    private const uint NoAutoSpawn = 1, DontMove = 0x0200, AdjustLatency = 0x2000;
    private const int S16LE = 3, ContextReady = 4, StreamReady = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr { public uint MaxLength, TargetLength, Prebuffer, Minimum, Fragment; }

    [DllImport(Pulse)] private static extern nint pa_mainloop_new();
    [DllImport(Pulse)] private static extern nint pa_mainloop_get_api(nint loop);
    [DllImport(Pulse)] private static extern int pa_mainloop_prepare(nint loop, int microseconds);
    [DllImport(Pulse)] private static extern int pa_mainloop_poll(nint loop);
    [DllImport(Pulse)] private static extern int pa_mainloop_dispatch(nint loop);
    [DllImport(Pulse)] private static extern void pa_mainloop_free(nint loop);
    [DllImport(Pulse)] private static extern nint pa_context_new(nint api, string app);
    [DllImport(Pulse)] private static extern int pa_context_connect(nint context, nint server, uint flags, nint options);
    [DllImport(Pulse)] private static extern int pa_context_get_state(nint context);
    [DllImport(Pulse)] private static extern void pa_context_disconnect(nint context);
    [DllImport(Pulse)] private static extern void pa_context_unref(nint context);
    [DllImport(Pulse)] private static extern nint pa_stream_new(nint context, string name, in SampleSpec spec, nint map);
    [DllImport(Pulse)] private static extern int pa_stream_connect_record(nint stream,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string device, in BufferAttr attributes, uint flags);
    [DllImport(Pulse)] private static extern int pa_stream_get_state(nint stream);
    [DllImport(Pulse)] private static extern nint pa_stream_get_device_name(nint stream);
    [DllImport(Pulse)] private static extern nuint pa_stream_readable_size(nint stream);
    [DllImport(Pulse)] private static extern int pa_stream_peek(nint stream, out nint data, out nuint bytes);
    [DllImport(Pulse)] private static extern int pa_stream_drop(nint stream);
    [DllImport(Pulse)] private static extern int pa_stream_disconnect(nint stream);
    [DllImport(Pulse)] private static extern void pa_stream_unref(nint stream);

    // One worker owns every native object. Bounded polling also handles
    // cancellation during connection, a stalled source and a stopped server.
    internal static void Read(string device, int blockBytes, Action<byte[]> submit, CancellationToken cancel)
    {
        nint loop = pa_mainloop_new(), context = 0, stream = 0;
        long deadline = Environment.TickCount64 + 3000;
        static void Require(bool ok)
        {
            if (!ok) throw new IOException("指定的音频设备已断开或不可用。");
        }
        void Dispatch()
        {
            cancel.ThrowIfCancellationRequested();
            Require(Environment.TickCount64 < deadline && pa_mainloop_prepare(loop, 20000) >= 0 &&
                pa_mainloop_poll(loop) >= 0 && pa_mainloop_dispatch(loop) >= 0);
            Require(pa_context_get_state(context) <= ContextReady);
        }
        try
        {
            Require(loop != 0);
            context = pa_context_new(pa_mainloop_get_api(loop), "FlyPin");
            Require(context != 0 && pa_context_connect(context, 0, NoAutoSpawn, 0) >= 0);
            while (pa_context_get_state(context) != ContextReady) Dispatch();
            // Pulse's standard two-channel map preserves front-left/right
            // and remixes a mono microphone to the centre on the server.
            var spec = new SampleSpec { Format = S16LE, Rate = 48000, Channels = 2 };
            var attr = new BufferAttr { MaxLength = uint.MaxValue, TargetLength = uint.MaxValue,
                Prebuffer = uint.MaxValue, Minimum = uint.MaxValue, Fragment = (uint)blockBytes };
            stream = pa_stream_new(context, "flypin-" + Guid.NewGuid().ToString("N"), spec, 0);
            Require(stream != 0 && pa_stream_connect_record(stream, device, attr, DontMove | AdjustLatency) >= 0);
            while (pa_stream_get_state(stream) != StreamReady)
            {
                Dispatch();
                Require(pa_stream_get_state(stream) <= StreamReady);
            }
            var block = new byte[blockBytes];
            int offset = 0;
            while (true)
            {
                Dispatch();
                Require(pa_stream_get_state(stream) == StreamReady);
                while (pa_stream_readable_size(stream) != 0)
                {
                    // A server that cannot honor the requested device must
                    // never deliver data from a different one, even at startup.
                    Require(Marshal.PtrToStringUTF8(pa_stream_get_device_name(stream)) == device);
                    Require(pa_stream_peek(stream, out var data, out var size) >= 0 && size <= int.MaxValue);
                    if (size == 0) break;
                    for (int i = 0; i < (int)size;)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int count = Math.Min(blockBytes - offset, (int)size - i);
                        // A Pulse hole represents missing samples, not a new input.
                        if (data == 0) Array.Clear(block,offset,count);
                        else Marshal.Copy(data + i,block,offset,count);
                        i += count;
                        offset += count;
                        if (offset != blockBytes) continue;
                        submit(block);
                        offset = 0;
                        deadline = Environment.TickCount64 + 600;
                    }
                    Require(pa_stream_drop(stream) >= 0);
                }
            }
        }
        finally
        {
            if (stream != 0) { pa_stream_disconnect(stream); pa_stream_unref(stream); }
            if (context != 0) { pa_context_disconnect(context); pa_context_unref(context); }
            if (loop != 0) pa_mainloop_free(loop);
        }
    }
}
