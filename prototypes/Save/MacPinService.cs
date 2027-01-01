using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// The system owns discovery and visibility. The opt-in controls whether
// FlyPin accepts a request, including when launched cold by Services.
internal static partial class MacPinService
{
    private const string Message = "flypinPinImage";
    private const string Selector = Message + ":userData:error:";
    private static readonly SwitchPreference Setting = new("finder-pin-service", "FinderPinService", "Finder 置顶图片服务", false);
    private static SaveWindow? owner;
    private static nint app, provider;
    private static string unavailable = "请使用支持 Finder 置顶图片服务的 FlyPin.app。";

    internal static bool Registration(bool? enabled)
    {
        if (provider == 0) throw new NotSupportedException(unavailable);
        if (Get(app, Sel("servicesProvider")) != provider)
            throw new NotSupportedException("当前应用的服务提供程序已更改。");
        if (enabled.HasValue) Setting.Write(Portable.Data, enabled.Value);
        try { return Setting.Read(Portable.Data); }
        catch (InvalidDataException e) { throw new IOException(e.Message, e); }
    }

    internal static void Install(SaveWindow window)
    {
        if (provider != 0 || FlyPin.Updates.BundleProfile.Root == null) return;
        try
        {
            var bundle = Get(Class("NSBundle"), Sel("mainBundle"));
            var services = One(bundle, Sel("objectForInfoDictionaryKey:"), Str("NSServices"));
            var entry = Get(services, Sel("firstObject"));
            if (Text(One(entry, Sel("objectForKey:"), Str("NSMessage"))) != Message) return;
            app = Get(Class("NSApplication"), Sel("sharedApplication"));
            if (app == 0 || Get(app, Sel("servicesProvider")) != 0)
            {
                unavailable = "当前应用已有其他服务提供程序，无法接管。";
                return;
            }
            var type = objc_allocateClassPair(Class("NSObject"), "FlyPinImageService", 0);
            if (type == 0) return;
            if (class_addMethod(type, Sel(Selector), Marshal.GetFunctionPointerForDelegate(Callback), "v@:@O@o^@") == 0)
            {
                objc_disposeClassPair(type);
                return;
            }
            objc_registerClassPair(type);
            provider = Get(type, Sel("new"));
            if (provider == 0) return;
            owner = window;
            window.Closed += (_, _) => Uninstall();
            // AppKit may dispatch a pending service synchronously during installation.
            Send(app, Sel("setServicesProvider:"), provider);
        }
        catch (Exception e)
        {
            unavailable = "无法启动 Finder 置顶图片服务。" + e.Message;
            Uninstall();
        }
    }

    private static void Uninstall()
    {
        owner = null;
        var current = provider;
        provider = 0;
        if (current == 0) return;
        if (Get(app, Sel("servicesProvider")) == current) Send(app, Sel("setServicesProvider:"), 0);
        Release(current, Sel("release"));
    }

    // Implemented only in the isolated AppKit acceptance target.
    static partial void ServiceTrace(string eventName);

    private static void Receive(nint self, nint command, nint board, nint userData, nint error)
    {
        try
        {
            ServiceTrace("callback");
            string? reason = Accept(self, board);
            ServiceTrace(reason ?? "accepted");
            if (error != 0) Marshal.WriteIntPtr(error, reason == null ? 0 : Str(reason));
        }
        catch (Exception ex)
        {
            ServiceTrace(ex.GetType().Name);
            // Managed exceptions must never escape an Objective-C callback.
            if (error != 0) Marshal.WriteIntPtr(error, Str("无法接收图片，请检查 FlyPin 服务设置和文件权限。"));
        }
    }

    private static string? Accept(nint self, nint board)
    {
        if (self != provider || owner is not { } window || !Dispatcher.UIThread.CheckAccess())
            return "FlyPin 暂时无法接收图片。";
        if (!Registration(null)) return "置顶图片服务已关闭。请先在 FlyPin 偏好设置中启用 Finder 置顶图片服务。";
        const string invalid = "请在 Finder 中选择一张受支持的本地图片。";
        if (Get(Get(board, Sel("pasteboardItems")), Sel("count")) != 1) return invalid;
        var classes = One(Class("NSArray"), Sel("arrayWithObject:"), Class("NSURL"));
        var urls = Two(board, Sel("readObjectsForClasses:options:"), classes, 0);
        if (Get(urls, Sel("count")) != 1) return invalid;
        var url = Get(urls, Sel("firstObject"));
        if (Flag(url, Sel("isFileURL")) == 0 || Text(Get(url, Sel("host"))) is not (null or "" or "localhost"))
            return invalid;
        var path = Text(Get(url, Sel("path")));
        if (path == null || !DesktopActivation.LocalDocument(path) || !DesktopActivation.IsImage(path) || !File.Exists(path))
            return invalid;
        Dispatcher.UIThread.Post(() =>
        {
            ServiceTrace(owner == window ? "dispatch" : "closed");
            if (owner == window) window.OpenDocuments([path], forcePin: true);
        });
        return null;
    }

    private static string? Text(nint value) => Marshal.PtrToStringUTF8(Get(value, Sel("UTF8String")));
    private static nint Str(string value) => StringMessage(Class("NSString"), Sel("stringWithUTF8String:"), value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Service(nint self, nint command, nint board, nint userData, nint error);
    private static readonly Service Callback = Receive;

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC, EntryPoint="objc_getClass")] private static extern nint Class(string name);
    [DllImport(ObjC, EntryPoint="sel_registerName")] private static extern nint Sel(string name);
    [DllImport(ObjC)] private static extern nint objc_allocateClassPair(nint parent, string name, nuint extra);
    [DllImport(ObjC)] private static extern void objc_registerClassPair(nint type);
    [DllImport(ObjC)] private static extern void objc_disposeClassPair(nint type);
    [DllImport(ObjC)] private static extern byte class_addMethod(nint type, nint sel, nint impl, string encoding);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern nint Get(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern nint One(nint obj, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern nint Two(nint obj, nint sel, nint a, nint b);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern byte Flag(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern void Send(nint obj, nint sel, nint arg);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern void Release(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern nint StringMessage(nint obj, nint sel,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
}
