using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Read a portal monitor without the transient PAUSED state of pipewiresrc.
// The compatibility path still handles other formats and window streams.
internal sealed class PortalMonitor : IDisposable
{
    private delegate nint Open(int fd, uint node, ulong serial);
    private delegate int Take(nint capture, out nint pixels, out int width, out int height);
    private delegate void Release(nint value);
    private sealed record Api(Open Connect, Take Next, Release Close, Release Free);
    private static readonly Lazy<Api?> Reader = new(Load);
    private readonly Api api;
    private readonly object gate = new();
    private nint capture;

    private static Api? Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "env", "bin", "libflypin-portal.so");
        if (!NativeLibrary.TryLoad(path, out var library)) return null;
        T Symbol<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, "flypin_pw_" + name));
        try { return new(Symbol<Open>("open"), Symbol<Take>("take"), Symbol<Release>("close"), Symbol<Release>("free")); }
        catch (EntryPointNotFoundException) { NativeLibrary.Free(library); return null; }
    }

    internal static bool Available => Reader.Value != null;

    internal PortalMonitor(SafeFileHandle remote, uint node, ulong? serial)
    {
        api = Reader.Value!;
        capture = api.Connect(remote.DangerousGetHandle().ToInt32(), node, serial ?? 0);
        GC.KeepAlive(remote);
        if (capture == 0) throw new IOException("无法连接共享显示器。");
    }

    internal SKBitmap? Read(bool first, CancellationToken cancel)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            cancel.ThrowIfCancellationRequested();
            int status;
            nint pixels;
            int width, height;
            lock (gate)
            {
                if (capture == 0) throw new ObjectDisposedException(nameof(PortalMonitor));
                status = api.Next(capture, out pixels, out width, out height);
            }
            if (status < 0) throw new IOException("共享显示器的视频连接已中断。");
            if (status == 0) continue;
            var bitmap = new SKBitmap();
            try
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                if (!bitmap.InstallPixels(info, pixels, info.RowBytes, (addr, _) => api.Free(addr)))
                    throw new IOException("无法读取共享显示器画面。");
                return DesktopCapture.MakeOpaque(bitmap);
            }
            catch { bitmap.Dispose(); throw; }
        } while (first && timer.Elapsed.TotalSeconds < 3);
        if (first) throw new IOException("未收到共享显示器的首帧。");
        return null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (capture != 0) api.Close(capture);
            capture = 0;
        }
    }
}
