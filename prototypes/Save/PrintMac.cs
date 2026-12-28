using System.Runtime.InteropServices;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

// PDFKit owns the modal AppKit print panel. Copy sharedPrintInfo so cancelling
// the panel cannot leave FlyPin's image orientation in unrelated print jobs.
internal static class PrintMac
{
    private const string Obj = "/usr/lib/libobjc.A.dylib";
    private const string Framework = "/System/Library/Frameworks/PDFKit.framework/PDFKit";
    private const string Msg = "objc_msgSend";
    [StructLayout(LayoutKind.Sequential)] private struct Size { public double Width, Height; }
    [DllImport(Obj)] private static extern nint objc_getClass(string name);
    [DllImport(Obj, EntryPoint = "sel_registerName")] private static extern nint Sel(string name);
    [DllImport(Obj, EntryPoint = Msg)] private static extern nint Get(nint obj, nint method);
    [DllImport(Obj, EntryPoint = Msg)] private static extern void Release(nint obj, nint method);
    [DllImport(Obj, EntryPoint = Msg)] private static extern nint With(nint obj, nint method, nint value);
    [DllImport(Obj, EntryPoint = Msg)] private static extern void Set(nint obj, nint method, nint value);
    [DllImport(Obj, EntryPoint = Msg)] private static extern void SetSize(nint obj, nint method, Size value);
    [DllImport(Obj, EntryPoint = Msg)] private static extern void SetFlag(nint obj, nint method, byte value);
    [DllImport(Obj, EntryPoint = Msg)] private static extern void SetMargin(nint obj, nint method, double value);
    [DllImport(Obj, EntryPoint = Msg)] private static extern nint Data(nint obj, nint method, byte[] bytes, nuint size);
    [DllImport(Obj, EntryPoint = Msg)] private static extern nint Operation(nint obj, nint method, nint info, nint scaling, byte rotate);
    [DllImport(Obj, EntryPoint = Msg)] private static extern byte Run(nint obj, nint method);

    internal static async Task<bool> Send(SKBitmap image, PrintLayout? layout, CancellationToken token)
    {
        var bytes = await Task.Run(() => layout == null ? PrintOutput.ContentPdf(image, token) :
            PrintOutput.Pdf(image, layout, token), token);
        token.ThrowIfCancellationRequested();
        Dispatcher.UIThread.VerifyAccess();
        if (objc_getClass("PDFDocument") == 0 && !NativeLibrary.TryLoad(Framework, out _))
            throw new IOException("无法加载系统 PDFKit，请在打印预览中保存 PDF。");
        nint pool = Get(objc_getClass("NSAutoreleasePool"), Sel("new"));
        nint info = 0, document = 0;
        try
        {
            info = Get(Get(objc_getClass("NSPrintInfo"), Sel("sharedPrintInfo")), Sel("copy"));
            var data = Data(objc_getClass("NSData"), Sel("dataWithBytes:length:"), bytes, (nuint)bytes.Length);
            document = With(Get(objc_getClass("PDFDocument"), Sel("alloc")), Sel("initWithData:"), data);
            if (info == 0 || document == 0) throw new IOException("系统无法读取打印页面。");

            if (layout != null)
                SetSize(info, Sel("setPaperSize:"), new Size { Width = Math.Min(layout.Width, layout.Height),
                    Height = Math.Max(layout.Width, layout.Height) });
            Set(info, Sel("setOrientation:"), PrintOutput.Landscape(image, layout) ? 1 : 0);
            SetFlag(info, Sel("setHorizontallyCentered:"), 1);
            SetFlag(info, Sel("setVerticallyCentered:"), 1);
            // The preview PDF already includes the margins on each page.
            foreach (string side in new[] { "Top", "Bottom", "Left", "Right" })
                SetMargin(info, Sel($"set{side}Margin:"), layout == null ? PrintLayout.Margin : 0);

            const int pageScaleToFit = 1;
            var operation = Operation(document, Sel("printOperationForPrintInfo:scalingMode:autoRotate:"),
                info, pageScaleToFit, 0);
            var panel = Get(operation, Sel("printPanel"));
            if (operation == 0 || panel == 0) throw new IOException("无法打开系统打印窗口，请在打印预览中保存 PDF。");
            const int paperSize = 1 << 2, orientation = 1 << 3;
            Set(panel, Sel("setOptions:"), Get(panel, Sel("options")) | paperSize | orientation);
            SetFlag(operation, Sel("setShowsPrintPanel:"), 1);
            token.ThrowIfCancellationRequested();
            return Run(operation, Sel("runOperation")) != 0;
        }
        finally
        {
            Release(document, Sel("release"));
            Release(info, Sel("release"));
            Release(pool, Sel("drain"));
        }
    }
}
