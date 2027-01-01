using FlyPin.Core;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Keep the Windows print dialog on the owning STA, then spool the selected
// page range off the UI thread. The printer driver handles copies and collation.
internal static partial class PrintWindows
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Dialog
    {
        public int Size;
        public nint Owner, Mode, Names, DC;
        public uint Flags;
        public ushort From, To, Min, Max, Copies;
        public nint Instance, Custom, PrintHook, SetupHook, PrintName, SetupName, PrintTemplate, SetupTemplate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedDialog
    {
        public int Size;
        public nint Owner, Mode, Names, DC;
        public uint Flags, Flags2, ExclusionFlags, RangeCount, MaxRanges;
        public nint Ranges;
        public uint Min, Max, Copies;
        public nint Instance, Template, Callback;
        public uint PageCount;
        public nint Pages;
        public uint StartPage, Action;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Doc
    {
        public int Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Title;
        public nint Output, DataType;
        public int Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dib
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, Bytes, X, Y, Used, Important;
    }

#if !CLASSIC_NATIVE || HOSTED_LOCAL_PRINT
    // The isolated desktop test build supplies in-memory implementations
    // at this boundary. It cannot ask the system for a printer or a queue.
    [DllImport("comdlg32.dll", ExactSpelling = true)] private static extern bool PrintDlgW(ref Dialog dialog);
    [DllImport("comdlg32.dll", ExactSpelling = true)] private static extern int PrintDlgExW(ref ExtendedDialog dialog);
    [DllImport("comdlg32.dll")] private static extern int CommDlgExtendedError();
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int StartDocW(nint dc, ref Doc document);
    [DllImport("gdi32.dll")] private static extern int EndDoc(nint dc);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(nint dc);
    [DllImport("gdi32.dll")] private static extern int StartPage(nint dc);
    [DllImport("gdi32.dll")] private static extern int EndPage(nint dc);
    [DllImport("gdi32.dll")] private static extern int StretchDIBits(nint dc,
        int x, int y, int width, int height, int sx, int sy, int sw, int sh,
        nint pixels, ref Dib dib, int usage, int operation);
#endif

    private static void Paper(nint mode, bool landscape, PrintLayout? layout)
    {
        var ptr = GlobalLock(mode);
        if (ptr == 0) return;
        try
        {
            // Public DEVMODEW fields following the 32-character device name.
            // Direct print keeps the driver's default paper, including custom sizes.
            if (Marshal.ReadInt16(ptr, 68) < 80) return;
            Marshal.WriteInt32(ptr, 72, Marshal.ReadInt32(ptr, 72) | 1);
            Marshal.WriteInt16(ptr, 76, (short)(landscape ? 2 : 1));
            if (layout == null) return;
            Marshal.WriteInt32(ptr, 72, (Marshal.ReadInt32(ptr, 72) & ~12) | 2);
            Marshal.WriteInt16(ptr, 78, (short)(layout.Paper switch {
                PrintPaper.A4 => 9, PrintPaper.A3 => 8, _ => 1
            }));
        }
        finally { GlobalUnlock(mode); }
    }

    internal static bool RequestedPrint(int status, uint action)
    {
        if (status != 0) throw new IOException("无法打开系统打印窗口，请检查打印服务或保存为 PDF。");
        return action == 1; // PD_RESULT_PRINT only. Apply, Cancel and unknown results never spool.
    }

    private static bool SelectPrinter(ref Dialog dialog, bool direct)
    {
        // UseEXDialog in 1.0.1. PrintDlgEx requires a valid owner HWND. A tray
        // selection before the workbench exists still gets the interactive chooser.
        if (direct && dialog.Owner != 0)
        {
            const uint noCurrentPage = 0x00800000, general = 0xffffffff;
            var sheet = new ExtendedDialog
            {
                Size = Marshal.SizeOf<ExtendedDialog>(), Owner = dialog.Owner,
                Mode = dialog.Mode, Names = dialog.Names, Flags = dialog.Flags | noCurrentPage,
                Min = 1, Max = 1, Copies = 1, StartPage = general
            };
            int status = PrintDlgExW(ref sheet);
            // A driver may replace the DEVMODE and DEVNAMES handles even when
            // the user only applied settings. Release the final handles once.
            dialog.Flags = sheet.Flags;
            dialog.Mode = sheet.Mode;
            dialog.Names = sheet.Names;
            dialog.DC = sheet.DC;
            return RequestedPrint(status, sheet.Action);
        }
        if (PrintDlgW(ref dialog)) return true;
        if (CommDlgExtendedError() == 0) return false;
        throw new IOException("无法打开系统打印窗口，请检查打印服务或保存为 PDF。");
    }

    internal static async Task<bool> Send(nint owner, SKBitmap image, PrintLayout? layout, CancellationToken token)
    {
        const uint defaults = 0x400, returnDC = 0x100, noSelection = 4, driverCopies = 0x40000,
            hidePrintToFile = 0x100000, printToFile = 0x20, pageNumbers = 2;
        int pageCount = layout?.Pages.Count ?? 1;
        var dialog = new Dialog { Size = Marshal.SizeOf<Dialog>(), Owner = owner, Flags = defaults };
        try
        {
            token.ThrowIfCancellationRequested();
            // With no default printer, still allow choosing one interactively.
            if (PrintDlgW(ref dialog) && dialog.Mode != 0) Paper(dialog.Mode, PrintOutput.Landscape(image, layout), layout);
            dialog.Flags = returnDC | noSelection | driverCopies | hidePrintToFile;
            if (pageCount == 1) dialog.Flags |= 8; // PD_NOPAGENUMS
            dialog.From = dialog.Min = dialog.Copies = 1;
            dialog.To = dialog.Max = (ushort)pageCount;
            token.ThrowIfCancellationRequested();
            // Match AllowPrintToFile=false even if a driver returns the flag
            // despite the hidden checkbox. PDF export has its own save path.
            if (!SelectPrinter(ref dialog, layout == null) || (dialog.Flags & printToFile) != 0) return false;
            token.ThrowIfCancellationRequested();
            int first = (dialog.Flags & pageNumbers) == 0 ? 1 : dialog.From;
            int last = (dialog.Flags & pageNumbers) == 0 ? pageCount : dialog.To;
            if (first < 1 || last > pageCount || first > last || dialog.DC == 0)
                throw new IOException("打印机或页码范围无效。");
            await Task.Run(() => Spool(dialog.DC, image, layout, first, last, token), token);
            return true;
        }
        finally
        {
            if (dialog.DC != 0) DeleteDC(dialog.DC);
            if (dialog.Mode != 0) GlobalFree(dialog.Mode);
            if (dialog.Names != 0) GlobalFree(dialog.Names);
        }
    }

    internal static SKRectI Position(int imageWidth, int imageHeight, int width, int height, int dx, int dy,
        int physicalWidth, int physicalHeight, int left, int top)
    {
        if (width <= 0 || height <= 0 || dx <= 0 || dy <= 0)
            throw new IOException("打印机未返回可用的纸张或分辨率。");
        if (left < 0 || physicalWidth < width + left) { physicalWidth = width; left = 0; }
        if (top < 0 || physicalHeight < height + top) { physicalHeight = height; top = 0; }
        double x = 72.0 / dx, y = 72.0 / dy;
        var sheet = new PrintSheet(physicalWidth * x, physicalHeight * y, left * x, top * y,
            (physicalWidth - left - width) * x, (physicalHeight - top - height) * y);
        var page = sheet.Fit(imageWidth, imageHeight);
        int w = Math.Clamp((int)Math.Round(page.Width / x), 1, width);
        int h = Math.Clamp((int)Math.Round(page.Height / y), 1, height);
        return SKRectI.Create(Math.Clamp((int)Math.Round(page.X / x) - left, 0, width - w),
            Math.Clamp((int)Math.Round(page.Y / y) - top, 0, height - h), w, h);
    }

    internal static SKBitmap OnWhite(SKBitmap image)
    {
        var pixels = new SKBitmap(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        try
        {
            using var canvas = new SKCanvas(pixels);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(image, 0, 0);
            return pixels;
        }
        catch { pixels.Dispose(); throw; }
    }

    private static void Spool(nint dc, SKBitmap image, PrintLayout? layout, int first, int last, CancellationToken token)
    {
        static void Require(int result)
        {
            if (result <= 0) throw new IOException("打印未完成，请检查打印机和打印队列。");
        }
        int width = GetDeviceCaps(dc, 8), height = GetDeviceCaps(dc, 10);
        int dx = GetDeviceCaps(dc, 88), dy = GetDeviceCaps(dc, 90);
        Require(width); Require(height); Require(dx); Require(dy);
        SKRectI target;
        if (layout == null)
        {
            // Read the DC *after* confirmation. The user may have switched to
            // another printer, paper size, orientation or non-square resolution.
            target = Position(image.Width, image.Height, width, height, dx, dy, GetDeviceCaps(dc, 110),
                GetDeviceCaps(dc, 111), GetDeviceCaps(dc, 112), GetDeviceCaps(dc, 113));
        }
        else
        {
            double scale = Math.Min((double)width / dx / layout.Width, (double)height / dy / layout.Height);
            int w = Math.Clamp((int)Math.Round(scale * dx * layout.Width), 1, width);
            int h = Math.Clamp((int)Math.Round(scale * dy * layout.Height), 1, height);
            target = SKRectI.Create((width - w) / 2, (height - h) / 2, w, h);
        }
        var doc = new Doc { Size = Marshal.SizeOf<Doc>(), Title = "FlyPin 截图" };
        token.ThrowIfCancellationRequested();
        Require(StartDocW(dc, ref doc));
        try
        {
            for (int page = first; page <= last; page++)
            {
                token.ThrowIfCancellationRequested();
                using var bitmap = layout == null ? OnWhite(image) : PrintOutput.Raster(image, layout, page - 1, 3);
                var dib = new Dib { Size = Marshal.SizeOf<Dib>(), Width = bitmap.Width, Height = -bitmap.Height,
                    Planes = 1, Bits = 32 };
                token.ThrowIfCancellationRequested();
                Require(StartPage(dc));
                Require(StretchDIBits(dc, target.Left, target.Top, target.Width, target.Height, 0, 0,
                    bitmap.Width, bitmap.Height, bitmap.GetPixels(), ref dib, 0, 0x00CC0020));
                Require(EndPage(dc));
            }
            token.ThrowIfCancellationRequested();
            Require(EndDoc(dc));
        }
        catch { AbortDoc(dc); throw; }
    }
}
