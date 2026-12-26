using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    internal static bool UsesPortal => OperatingSystem.IsLinux() &&
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    internal static async Task<SKBitmap?> Grab(PixelRect region, bool fixture, CancellationToken token)
    {
        if (region.Width <= 0 || region.Height <= 0 || (long)region.Width * region.Height > 32000000)
            throw new IOException("截取范围超出 3200 万像素。");
        if (UsesPortal) return await ScreenshotPortal.Capture(token);
        if (OperatingSystem.IsMacOS()) return await Mac(region, fixture, token);
        return await Task.Run(() => OperatingSystem.IsWindows() ? Windows(region) : X11(region), token);
    }

    internal static SKBitmap ReadImage(string path)
    {
        using var file = File.OpenRead(path);
        using var codec = SKCodec.Create(file) ?? throw new IOException("无法读取图片");
        var info = codec.Info;
        if (info.Width < 1 || info.Height < 1 || Math.Max(info.Width, info.Height) > 32768 ||
            (long)info.Width * info.Height > 32000000)
            throw new IOException("图片超出可编辑范围。");
        return SKBitmap.Decode(codec) ?? throw new IOException("图片解码失败");
    }

    private static async Task<SKBitmap?> Mac(PixelRect region, bool fixture, CancellationToken token)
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
    [DllImport(Xlib)] private static extern int XDisplayWidth(nint display, int screen);
    [DllImport(Xlib)] private static extern int XDisplayHeight(nint display, int screen);
    [DllImport(Xlib)] private static extern nint XGetImage(nint display, nint window,
        int x, int y, uint width, uint height, nuint planes, int format);
    [DllImport(Xlib)] private static extern int XDestroyImage(nint image);
    [DllImport(Xlib)] private static extern int XCloseDisplay(nint display);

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
            if (info.Order != 0 || info.Bits != 32 || info.Red != 0xff0000 ||
                info.Green != 0xff00 || info.Blue != 0xff || info.Stride < r.Width * 4)
                throw new IOException("此 X11 像素格式暂不支持。");
            var result = new SKBitmap(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var row = new byte[r.Width * 4];
            for (int y = 0; y < r.Height; y++)
            {
                Marshal.Copy(info.Data + y * info.Stride, row, 0, row.Length);
                Marshal.Copy(row, 0, result.GetPixels() + y * result.RowBytes, row.Length);
            }
            return MakeOpaque(result);
        }
        finally
        {
            if (image != 0) XDestroyImage(image);
            XCloseDisplay(display);
        }
    }
}
