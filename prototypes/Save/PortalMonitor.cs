using Avalonia;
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
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCursor
    {
        internal int X, Y, HotX, HotY, Width, Height;
        internal nint Pixels;
    }
    private delegate int TakeCursor(nint capture, out nint pixels, out int width, out int height, out NativeCursor cursor);
    private delegate void Release(nint value);
    private sealed record Api(Open Connect, Take Next, Release Close, Release Free, Open? ConnectCursor, TakeCursor? NextCursor, Open? ConnectStill, Open? ConnectWindow, Take? Latest);
    private static readonly Lazy<Api?> Reader = new(Load);
    private readonly Api api;
    private readonly object gate = new();
    private nint capture;
    private readonly bool windowStream;
    internal bool ReadsCursor { get; }
    internal PortalCursor? Cursor { get; private set; }
    internal bool CursorOnly { get; private set; }

    private static Api? Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "env", "bin", "libflypin-portal.so");
        if (!NativeLibrary.TryLoad(path, out var library)) return null;
        T Symbol<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, "flypin_pw_" + name));
        T? Optional<T>(string name) where T : Delegate =>
            NativeLibrary.TryGetExport(library, "flypin_pw_" + name, out var entry)
                ? Marshal.GetDelegateForFunctionPointer<T>(entry) : null;
        try { return new(Symbol<Open>("open"), Symbol<Take>("take"), Symbol<Release>("close"), Symbol<Release>("free"),
            Optional<Open>("open_cursor"),Optional<TakeCursor>("take_cursor"),Optional<Open>("open_still"),Optional<Open>("open_window"),Optional<Take>("take_latest")); }
        catch (EntryPointNotFoundException) { NativeLibrary.Free(library); return null; }
    }

    internal static bool Available => Reader.Value != null;

    internal static bool SupportsCursor => Reader.Value is { ConnectCursor:not null, NextCursor:not null };

    internal static bool SupportsWindow => Reader.Value?.ConnectWindow != null;
    internal static bool SupportsStill => SupportsCursor && Reader.Value?.ConnectStill != null;

    internal PortalMonitor(SafeFileHandle remote, uint node, ulong? serial, bool cursor = false, bool still = false, bool window = false)
    {
        api = Reader.Value!;
        windowStream = window;
        ReadsCursor = cursor && SupportsCursor;
        var connect = window ? api.ConnectWindow! : still ? api.ConnectStill! : ReadsCursor ? api.ConnectCursor! : api.Connect;
        capture = connect(remote.DangerousGetHandle().ToInt32(), node, serial ?? 0);
        GC.KeepAlive(remote);
        if (capture == 0) throw new IOException(windowStream ? "无法连接共享窗口。" : "无法连接共享显示器。");
    }

    internal bool CanPoll => !ReadsCursor && !windowStream && api.Latest != null;
    internal SKBitmap? Read(bool first, CancellationToken cancel, bool poll=false)
    {
        CursorOnly = false;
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
                if (poll) status = api.Latest!(capture,out pixels,out width,out height);
                else if (!ReadsCursor) status = api.Next(capture, out pixels, out width, out height);
                else
                {
                    status = api.NextCursor!(capture, out pixels, out width, out height, out var next);
                    if (status > 0)
                    {
                        Cursor = null;
                        if (next.Pixels != 0)
                        {
                            try
                            {
                                if (next.Width is > 0 and <= 512 && next.Height is > 0 and <= 512 &&
                                    next.HotX >= 0 && next.HotX < next.Width && next.HotY >= 0 && next.HotY < next.Height)
                                {
                                    byte[] bytes = new byte[next.Width * next.Height * 4];
                                    Marshal.Copy(next.Pixels, bytes, 0, bytes.Length);
                                    Cursor = new(new(next.X,next.Y),new(next.HotX,next.HotY),next.Width,next.Height,bytes);
                                }
                            }
                            finally { api.Free(next.Pixels); }
                        }
                    }
                }
            }
            if (status < 0) throw new IOException(windowStream ? "共享窗口已关闭或连接中断。" : "共享显示器的视频连接已中断。");
            if (status == 0) continue;
            if (status == 2)
            {
                // A cursor move alone is never a first frame or a resize.
                if (first) continue;
                CursorOnly = true;
                return null;
            }
            var bitmap = new SKBitmap();
            try
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                if (!bitmap.InstallPixels(info, pixels, info.RowBytes, (addr, _) => api.Free(addr)))
                    throw new IOException(windowStream ? "无法读取共享窗口画面。" : "无法读取共享显示器画面。");
                // Only the recording socket polls. It normalizes BGRx padding
                // after cropping so small regions never scan a full 4K desktop.
                return poll ? bitmap : DesktopCapture.MakeOpaque(bitmap);
            }
            catch { bitmap.Dispose(); throw; }
        } while (first && timer.Elapsed.TotalSeconds < 3);
        if (first) throw new IOException(windowStream ? "未收到共享窗口的首帧。" : "未收到共享显示器的首帧。");
        return null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            Cursor = null;
            if (capture != 0) api.Close(capture);
            capture = 0;
        }
    }
}

// Coordinates belong to the granted stream, not the compositor's desktop.
internal sealed record PortalCursor(PixelPoint Position, PixelPoint Hotspot, int Width, int Height, byte[] Pixels)
{
    internal (PixelPoint, SKBitmap)? Sample(PixelRect crop)
    {
        if (Position.X < crop.X || Position.X >= crop.Right || Position.Y < crop.Y || Position.Y >= crop.Bottom) return null;
        var bitmap = new SKBitmap(Width,Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        Pixels.AsSpan().CopyTo(bitmap.GetPixelSpan());
        return (new(Position.X-crop.X-Hotspot.X,Position.Y-crop.Y-Hotspot.Y),bitmap);
    }
}
