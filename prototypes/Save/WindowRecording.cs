using Avalonia;
using SkiaSharp;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Keep the portal descriptor in the editor. The encoder only receives the crop.
internal sealed class WindowRecording : IAsyncDisposable
{
    internal sealed class SizeChanged() : IOException("共享窗口尺寸已改变，请重新选择录制区域。") { }

    private readonly IRecordingCast cast;
    private readonly Action resized;
    private readonly PixelRect crop;
    private readonly PixelSize size;
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("flypin-window-");
    internal string Address => Path.Combine(directory.FullName, "v");
    private readonly CancellationTokenSource stop;
    private readonly Task worker;
    private readonly SemaphoreSlim reader = new(1,1);
    private readonly byte[] pixels;

    internal WindowRecording(IRecordingCast cast, SKBitmap first, PixelRect crop, Action<string> failed, Action resized)
    {
        this.cast = cast;
        this.resized = resized;
        this.crop = crop;
        size = new(first.Width, first.Height);
        stop = CancellationTokenSource.CreateLinkedTokenSource(cast.Revoked);
        try
        {
            pixels = new byte[checked(crop.Width * crop.Height * 4)];
            Copy(first, pixels);
            listener.Bind(new UnixDomainSocketEndPoint(Address));
            listener.Listen(1);
            worker = Task.Run(async () => {
                try
                {
                    while (true)
                    {
                        using var socket = await listener.AcceptAsync(stop.Token);
                        using var stream = new NetworkStream(socket);
                        await reader.WaitAsync(stop.Token);
                        try { await Feed(stream, stop.Token); }
                        finally { reader.Release(); }
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                // WindowCast converts cancelled native reads into an IOException.
                // Session.Closed follows the toolbar's normal seal/recovery path.
                catch (IOException) when (cast.Revoked.IsCancellationRequested) { }
                catch (Exception error) { failed(error.Message); }
                // No accept loop remains. Do not let a late encoder connect
                // to an abandoned socket and wait for a frame indefinitely.
                finally { listener.Dispose(); }
            });
        }
        catch { listener.Dispose(); stop.Dispose(); directory.Delete(true); throw; }
    }

    private void Copy(SKBitmap frame, byte[] output, bool normalizeAlpha=false)
    {
        if (frame.Width != size.Width || frame.Height != size.Height ||
            frame.ColorType != SKColorType.Bgra8888 || crop.X < 0 || crop.Y < 0 ||
            crop.Right > size.Width || crop.Bottom > size.Height)
            throw new SizeChanged();
        int length = crop.Width * 4;
        lock (pixels)
        {
            for (int i = 0; i < crop.Height; i++)
                Marshal.Copy(frame.GetPixels() + (crop.Y + i) * frame.RowBytes + crop.X * 4, output, i * length, length);
            if (normalizeAlpha)
                for (int i=3;i<output.Length;i+=4) output[i]=255;
        }
    }

    // Read only the approved crop. The portal still has a single consumer.
    internal SKBitmap Preview()
    {
        var frame = new SKBitmap(crop.Width, crop.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        lock (pixels) Marshal.Copy(pixels, 0, frame.GetPixels(), pixels.Length);
        return frame;
    }

    internal async Task VerifyRecordingBeforeLaunch()
    {
        if (cast is not WindowCast { CheckRecordingCrop:not null } bound) return;
        using var current = await cast.Read(false,stop.Token);
        bound.VerifyRecordingCrop(current);
        Copy(current!,pixels);
    }

    // Pause closes the old socket, but the old feed may still be finishing
    // its last read. Validate the current crop before the encoder opens a file.
    internal async Task PrepareClip(bool requireFreshSize)
    {
        var cancel = stop.Token;
        await reader.WaitAsync(cancel);
        try
        {
            using var current = await cast.Read(false, cancel);
            // After a resize, the last valid pixels belong to the sealed
            // segment only. Never use that cache to start a new one.
            if (requireFreshSize && !cast.HideRecordingControls && current == null) throw new SizeChanged();
            var bound = cast as WindowCast;
            if (current != null || !cast.HideRecordingControls) bound?.VerifyRecordingCrop(current);
            if (current != null) Copy(current, pixels);
            if (cast.HideRecordingControls)
            {
                // Neither a changed frame (hover/press animation) nor a gap
                // in delivery proves that the compositor has hidden the bar.
                // Let the latest-frame queue settle before sampling it once.
                // A static monitor may never send another frame.
                await Task.Delay(500, cancel);
                using var fresh = await cast.Read(false, cancel);
                if (requireFreshSize && fresh == null) throw new SizeChanged();
                if (fresh != null || current == null) bound?.VerifyRecordingCrop(fresh);
                if (fresh != null) Copy(fresh, pixels);
            }
            // After the first release, the crop belongs to this authorized
            // live stream. Later content changes and resumes are expected.
            if (bound != null) bound.CheckRecordingCrop = null;
        }
        finally { reader.Release(); }
    }

    // The encoder has not connected yet, so Feed cannot observe a resize
    // during camera or audio warm-up. Sample the same grant without waiting for a
    // second control-bar animation. Static sources may have no new frame.
    internal async Task CheckAfterWarmUp()
    {
        var cancel = stop.Token;
        await reader.WaitAsync(cancel);
        try
        {
            var monitor = cast as WindowCast;
            using var frame = monitor?.CanPollMonitor == true
                ? await monitor.PollMonitor(cancel) : await cast.Read(false,cancel);
            cancel.ThrowIfCancellationRequested();
            if (frame != null) Copy(frame,pixels,normalizeAlpha:monitor?.CanPollMonitor==true);
        }
        finally { reader.Release(); }
    }

    private async Task Feed(NetworkStream stream, CancellationToken cancel)
    {
        // A static window may send no updates. Sample at the clip clock even in that case.
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Task<SKBitmap?>? next = null;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long count = 0;
            bool frozen = false;
            // Native PipeWire already keeps the latest frame. Taking it one
            // tick early delays every picture by a full frame relative to PCM.
            var monitor = cast is WindowCast { CanPollMonitor:true } portal ? portal : null;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!frozen && monitor!=null) next=monitor.PollMonitor(pending.Token);
                if (next!=null && (monitor!=null || next.IsCompleted))
                {
                    using var frame = await next;
                    next = null;
                    cancel.ThrowIfCancellationRequested();
                    if (frame != null && (frame.Width != size.Width || frame.Height != size.Height))
                    {
                        // Keep the encoder socket alive until pause seals the clip. Never
                        // forward pixels from the newly sized source using the old crop.
                        frozen = true;
                        resized();
                    }
                    else if (frame != null) Copy(frame, pixels, normalizeAlpha:monitor!=null);
                }
                if (!frozen && monitor==null) next ??= cast.Read(false, pending.Token);
                try { await stream.WriteAsync(pixels, cancel); }
                catch (IOException) { return; } // Each pause closes one encoder connection.
                long delay = ++count * 1000 / RecordingExport.Fps - clock.ElapsedMilliseconds;
                if (delay > 0) await Task.Delay((int)delay, cancel);
            }
        }
        finally
        {
            pending.Cancel();
            if (next != null)
                try { (await next)?.Dispose(); }
                catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await worker; }
        finally { listener.Dispose(); stop.Dispose(); directory.Delete(true); }
    }
}
