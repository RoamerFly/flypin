using FlyPin.Core;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Keep the Windows print dialog on the owning STA, then spool the selected
// page range off the UI thread. The printer driver handles copies and collation.
internal static class PrintWindows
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

    [DllImport("comdlg32.dll", ExactSpelling = true)] private static extern bool PrintDlgW(ref Dialog dialog);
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

    private static void Paper(nint mode, PrintLayout layout)
    {
        var ptr = GlobalLock(mode);
        if (ptr == 0) return;
        try
        {
            // Public DEVMODEW fields following the 32-character device name.
            // Keep driver-specific data, remove explicit paper width and length.
            if (Marshal.ReadInt16(ptr, 68) < 80) return;
            Marshal.WriteInt32(ptr, 72, (Marshal.ReadInt32(ptr, 72) & ~12) | 3);
            Marshal.WriteInt16(ptr, 76, (short)(layout.Width > layout.Height ? 2 : 1));
            Marshal.WriteInt16(ptr, 78, (short)(layout.Paper switch {
                PrintPaper.A4 => 9, PrintPaper.A3 => 8, _ => 1
            }));
        }
        finally { GlobalUnlock(mode); }
    }

    internal static async Task<bool> Send(nint owner, SKBitmap image, PrintLayout layout, CancellationToken token)
    {
        const uint defaults = 0x400, returnDC = 0x100, noSelection = 4, driverCopies = 0x40000,
            hidePrintToFile = 0x100000, pageNumbers = 2;
        var dialog = new Dialog { Size = Marshal.SizeOf<Dialog>(), Owner = owner, Flags = defaults };
        try
        {
            // With no default printer, still allow choosing one interactively.
            if (PrintDlgW(ref dialog) && dialog.Mode != 0) Paper(dialog.Mode, layout);
            dialog.Flags = returnDC | noSelection | driverCopies | hidePrintToFile;
            dialog.From = dialog.Min = dialog.Copies = 1;
            dialog.To = dialog.Max = (ushort)layout.Pages.Count;
            if (!PrintDlgW(ref dialog))
            {
                if (CommDlgExtendedError() == 0) return false;
                throw new IOException("无法打开系统打印窗口，请检查打印服务或保存为 PDF。");
            }
            int first = (dialog.Flags & pageNumbers) == 0 ? 1 : dialog.From;
            int last = (dialog.Flags & pageNumbers) == 0 ? layout.Pages.Count : dialog.To;
            if (first < 1 || last > layout.Pages.Count || first > last || dialog.DC == 0)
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

    private static void Spool(nint dc, SKBitmap image, PrintLayout layout, int first, int last, CancellationToken token)
    {
        static void Require(int result)
        {
            if (result <= 0) throw new IOException("打印未完成，请检查打印机和打印队列。");
        }
        int width = GetDeviceCaps(dc, 8), height = GetDeviceCaps(dc, 10);
        int dx = GetDeviceCaps(dc, 88), dy = GetDeviceCaps(dc, 90);
        Require(width); Require(height); Require(dx); Require(dy);
        double scale = Math.Min((double)width / dx / layout.Width, (double)height / dy / layout.Height);
        int w = (int)Math.Round(scale * dx * layout.Width), h = (int)Math.Round(scale * dy * layout.Height);
        var doc = new Doc { Size = Marshal.SizeOf<Doc>(), Title = "FlyPin 截图" };
        token.ThrowIfCancellationRequested();
        Require(StartDocW(dc, ref doc));
        try
        {
            for (int page = first; page <= last; page++)
            {
                token.ThrowIfCancellationRequested();
                using var bitmap = PrintOutput.Raster(image, layout, page - 1, 3);
                var dib = new Dib { Size = Marshal.SizeOf<Dib>(), Width = bitmap.Width, Height = -bitmap.Height,
                    Planes = 1, Bits = 32 };
                Require(StartPage(dc));
                Require(StretchDIBits(dc, (width - w) / 2, (height - h) / 2, w, h, 0, 0,
                    bitmap.Width, bitmap.Height, bitmap.GetPixels(), ref dib, 0, 0x00CC0020));
                Require(EndPage(dc));
            }
            token.ThrowIfCancellationRequested();
            Require(EndDoc(dc));
        }
        catch { AbortDoc(dc); throw; }
    }
}
