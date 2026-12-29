using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    internal static bool UsesPortal => OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private sealed class PortalSource : IFrameSource<SKBitmap>
    {
        // Portal images are size-checked on decode. The picker host can be a different screen.
        public Task<SKBitmap?> CaptureAsync(PixelBox region, CancellationToken token) =>
            ScreenshotPortal.Capture(token);
    }

    private sealed class ScreenSource(bool explicitRegion) : IFrameSource<SKBitmap>
    {
        public async Task<SKBitmap?> CaptureAsync(PixelBox region, CancellationToken token)
        {
            FrameLimits.CheckRegion(region);
            var area = new PixelRect(region.X, region.Y, region.Width, region.Height);
            if (OperatingSystem.IsMacOS()) return await Mac(area, explicitRegion, token);
            return await Task.Run(() => OperatingSystem.IsWindows() ? Windows(area) : X11(area), token);
        }
    }

    private static readonly IFrameSource<SKBitmap> Portal = new PortalSource();
    private static readonly IFrameSource<SKBitmap> Screen = new ScreenSource(false);
    private static readonly IFrameSource<SKBitmap> ExplicitScreen = new ScreenSource(true);

    internal static Task<SKBitmap?> Grab(PixelRect region, bool fixture, CancellationToken token) =>
        Grab(region, UsesPortal ? Portal : fixture ? ExplicitScreen : Screen, token);

    internal static async Task<SKBitmap?> Grab(PixelRect region, IFrameSource<SKBitmap> source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = await source.CaptureAsync(new PixelBox(region.X, region.Y, region.Width, region.Height), token);
        if (token.IsCancellationRequested)
        {
            frame?.Dispose();
            token.ThrowIfCancellationRequested();
        }
        return frame;
    }

    internal static SKBitmap ReadImage(string path)
    {
        using var file = File.OpenRead(path);
        if (Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff")
            return RasterExport.ReadTiff(file);
        using var codec = SKCodec.Create(file) ?? throw new IOException("无法读取图片");
        var info = codec.Info;
        CheckImageSize(info.Width, info.Height);
        return SKBitmap.Decode(codec) ?? throw new IOException("图片解码失败");
    }

    internal static void CheckImageSize(int width, int height)
    {
        if (width < 1 || height < 1 || Math.Max(width, height) > 32768 ||
            (long)width * height > FrameLimits.MaxPixels)
            throw new IOException("图片超出可编辑范围。");
    }

    private static async Task<SKBitmap?> MacDisplay(PixelRect region, bool fixture, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("flypin-");
        var path = Path.Combine(folder.FullName, "screen.png");
        try
        {
            var info = new ProcessStartInfo("/usr/sbin/screencapture") {
                UseShellExecute = false, RedirectStandardError = true
            };
            info.ArgumentList.Add("-x");
            info.ArgumentList.Add("-t");
            info.ArgumentList.Add("png");
            info.ArgumentList.Add(fixture || region.Position != default
                ? $"-R{region.X},{region.Y},{region.Width},{region.Height}" : "-m");
            info.ArgumentList.Add(path);
            using var process = Process.Start(info) ?? throw new IOException("无法启动系统截图工具。");
            var error = process.StandardError.ReadToEndAsync();
            using var cancel = token.Register(() => {
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            });
            await process.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || !File.Exists(path))
                throw new IOException("截图失败，请检查屏幕录制权限。" + await error);
            return ReadImage(path);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, Bytes;
        public int XResolution, YResolution;
        public uint Used, Important;
    }

    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern bool BitBlt(nint dst, int x, int y, int width, int height,
        nint src, int left, int top, uint mode);
    [DllImport("gdi32")] private static extern int GetDIBits(nint dc, nint bitmap, int first,
        int lines, nint pixels, ref Header info, uint usage);

    // BGRX capture does not define alpha. Skia may copy those bytes during an
    // unscaled draw even for an opaque source, leaving the entire PNG transparent.
    internal static SKBitmap MakeOpaque(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan();
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return bitmap;
    }

    private static SKBitmap Windows(PixelRect r)
    {
        nint screen = GetDC(0), dc = 0, bitmap = 0;
        if (screen == 0) throw new IOException("无法访问屏幕。");
        try
        {
            dc = CreateCompatibleDC(screen);
            bitmap = CreateCompatibleBitmap(screen, r.Width, r.Height);
            if (dc == 0 || bitmap == 0) throw new IOException("无法分配截图缓冲区。");
            var old = SelectObject(dc, bitmap);
            if (old == 0 || old == -1) throw new IOException("无法准备截图。");
            bool ok = BitBlt(dc, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x40CC0020);
            SelectObject(dc, old);
            if (!ok) throw new IOException("屏幕读取失败。");
            var header = new Header { Size = 40, Width = r.Width, Height = -r.Height, Planes = 1, Bits = 32 };
            var result = new SKBitmap(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            if (GetDIBits(screen, bitmap, 0, r.Height, result.GetPixels(), ref header, 0) == r.Height)
                return MakeOpaque(result);
            result.Dispose();
            throw new IOException("屏幕读取不完整。");
        }
        finally
        {
            if (dc != 0) DeleteDC(dc);
            if (bitmap != 0) DeleteObject(bitmap);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XImage
    {
        public int Width, Height, Offset, Format;
        public nint Data;
        public int Order, Unit, BitOrder, Pad, Depth, Stride, Bits;
        public nuint Red, Green, Blue;
    }

    private const string Xlib = "libX11.so.6";
    [DllImport(Xlib)] private static extern nint XOpenDisplay(nint name);
    [DllImport(Xlib)] private static extern nint XDefaultRootWindow(nint display);
    [DllImport(Xlib)] private static extern int XDefaultScreen(nint display);
    [DllImport(Xlib)] private static extern nint XDefaultVisual(nint display, int screen);
    [DllImport(Xlib)] private static extern int XDisplayWidth(nint display, int screen);
    [DllImport(Xlib)] private static extern int XDisplayHeight(nint display, int screen);
    [DllImport(Xlib)] private static extern nint XGetImage(nint display, nint window,
        int x, int y, uint width, uint height, nuint planes, int format);
    [DllImport(Xlib)] private static extern int XDestroyImage(nint image);
    [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);

    // A window pixmap can have no color masks of its own. Use the source
    // window's TrueColor visual, and keep scanline padding out of the pixels.
    private static void CopyXImage(XImage image, VisualInfo visual, int width, int height,
        Span<byte> destination, int stride, byte[]? windowBuffer = null)
    {
        int outputBytes = checked(width * 4);
        if (image.Width != width || image.Height != height || image.Format != 2 || image.Offset != 0 ||
            image.Data == 0 || image.Bits is not (16 or 24 or 32) || image.Order is not (0 or 1) ||
            image.Stride < width * (image.Bits / 8) || (long)image.Stride * height > int.MaxValue ||
            visual.Class != 4 || !X11Color.Supports(image.Depth, visual.Red, visual.Green, visual.Blue))
            throw new IOException("此 X11 图像的尺寸或颜色格式不可用。");
        bool bgrx = image.Bits == 32 && image.Order == 0 && visual.Red == 0xff0000 &&
            visual.Green == 0xff00 && visual.Blue == 0xff;
        // The window reader sets opaque alpha on receipt. Preserve its single
        // bulk copy for the usual tightly packed little-endian X11 desktop.
        if (bgrx && image.Stride == outputBytes && windowBuffer != null)
        {
            Marshal.Copy(image.Data, windowBuffer, 0, checked(outputBytes * height));
            return;
        }
        var format = new X11Color(image.Depth, image.Bits, image.Order, visual.Red, visual.Green, visual.Blue);
        var row = new byte[width * (image.Bits / 8)];
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(image.Data + y * image.Stride, row, 0, row.Length);
            var target = destination.Slice(y * stride, outputBytes);
            if (bgrx)
            {
                row.AsSpan().CopyTo(target);
                for (int i = 3; i < target.Length; i += 4) target[i] = 255;
            }
            else format.ConvertRow(row, target);
        }
    }

    private static SKBitmap X11(PixelRect r)
    {
        var display = XOpenDisplay(0);
        if (display == 0) throw new IOException("无法连接 X11 桌面。");
        nint image = 0;
        try
        {
            int screen = XDefaultScreen(display);
            if (r.X < 0 || r.Y < 0 || r.Right > XDisplayWidth(display, screen) || r.Bottom > XDisplayHeight(display, screen))
                throw new IOException("屏幕范围已变化，请重新截图。");
            image = XGetImage(display, XDefaultRootWindow(display), r.X, r.Y, (uint)r.Width,
                              (uint)r.Height, nuint.MaxValue, 2);
            if (image == 0) throw new IOException("X11 读取屏幕失败。");
            var info = Marshal.PtrToStructure<XImage>(image);
            var pointer = XDefaultVisual(display, screen);
            if (pointer == 0) throw new IOException("无法读取 X11 显示颜色。");
            var visual = Marshal.PtrToStructure<VisualInfo>(pointer);
            var result = new SKBitmap(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            try
            {
                CopyXImage(info, visual, r.Width, r.Height, result.GetPixelSpan(), result.RowBytes);
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        finally
        {
            if (image != 0) XDestroyImage(image);
            XCloseDisplay(display);
        }
    }
}
