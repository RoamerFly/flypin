using Avalonia;
using SkiaSharp;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Keep the portal descriptor in the editor. The encoder only receives the crop.
internal sealed class WindowRecording : IAsyncDisposable
{
    private readonly WindowCast cast;
    private readonly PixelRect crop;
    private readonly PixelSize size;
    private readonly Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("flypin-window-");
    internal string Address => Path.Combine(directory.FullName, "v");
    private readonly CancellationTokenSource stop;
    private readonly Task worker;
    private readonly byte[] pixels;

    internal WindowRecording(WindowCast cast, SKBitmap first, PixelRect crop, Action<string> failed)
    {
        this.cast = cast;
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
                        await Feed(stream, stop.Token);
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception error) { failed(error.Message); }
            });
        }
        catch { listener.Dispose(); stop.Dispose(); directory.Delete(true); throw; }
    }

    private void Copy(SKBitmap frame, byte[] output)
    {
        if (frame.Width != size.Width || frame.Height != size.Height ||
            frame.ColorType != SKColorType.Bgra8888 || crop.X < 0 || crop.Y < 0 ||
            crop.Right > size.Width || crop.Bottom > size.Height)
            throw new IOException("共享窗口尺寸已改变，请重新选择录制区域。");
        int length = crop.Width * 4;
        for (int i = 0; i < crop.Height; i++)
            Marshal.Copy(frame.GetPixels() + (crop.Y + i) * frame.RowBytes + crop.X * 4, output, i * length, length);
    }

    private async Task Feed(NetworkStream stream, CancellationToken cancel)
    {
        // A static window may send no updates. Sample at the clip clock even in that case.
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Task<SKBitmap?>? next = null;
        try
        {
            using (var current = await cast.Read(false, cancel))
                if (current != null) Copy(current, pixels);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long count = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (next?.IsCompleted == true)
                {
                    using var frame = await next;
                    next = null;
                    if (frame != null) Copy(frame, pixels);
                }
                next ??= cast.Read(false, pending.Token);
                try { await stream.WriteAsync(pixels, cancel); }
                catch (IOException) { return; } // Each pause closes one encoder connection.
                long delay = ++count * 1000 / 12 - clock.ElapsedMilliseconds;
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
