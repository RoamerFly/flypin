using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    private const string Kit="/System/Library/Frameworks/ScreenCaptureKit.framework/ScreenCaptureKit";
    [DllImport(CG)] private static extern byte CGPreflightScreenCaptureAccess();
    internal static bool CanReadScreen() => CGPreflightScreenCaptureAccess()!=0;
    [DllImport(CG)] private static extern byte CGRequestScreenCaptureAccess();
    [DllImport(CG)] private static extern nint CGImageRetain(nint image);
    [DllImport(CG)] private static extern void CGImageRelease(nint image);
    [DllImport(CG)] private static extern nuint CGImageGetWidth(nint image);
    [DllImport(CG)] private static extern nuint CGImageGetHeight(nint image);
    [DllImport(Obj)] private static extern nint objc_retain(nint obj);
    [DllImport(Obj)] private static extern void objc_release(nint obj);
    [DllImport(Obj)] private static extern nint objc_autoreleasePoolPush();
    [DllImport(Obj)] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(Foundation)] private static extern int CFRunLoopRunInMode(nint mode,double seconds,byte once);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern nint WithObject(nint obj,nint selector,nint value);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern void SetNumber(nint obj,nint selector,nint value);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern void SetFlag(nint obj,nint selector,byte value);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern float Scale(nint obj,nint selector);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern void RequestContent(nint cls,nint selector,byte exclude,byte onScreen,nint completion);
    [DllImport(Obj,EntryPoint="objc_msgSend")] private static extern void RequestImage(nint cls,nint selector,nint filter,nint configuration,nint completion);

    internal static void CheckLiveAccess()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(14))
            throw new IOException("实时窗口贴图需要 macOS 14 或更高版本。");
        if (CGPreflightScreenCaptureAccess()==0 && CGRequestScreenCaptureAccess()==0)
            throw new IOException("请在系统设置的隐私与安全性中允许 FlyPin 录制屏幕，重新启动后再试。");
    }

    // Two process-lifetime Objective-C global blocks. The isolated worker runs one
    // request at a time, and terminates on timeout rather than reusing a late result.
    private static class Replies
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Completion(nint block,nint result,nint error);
        private static readonly Completion content=(_,obj,error)=>Complete(obj,error,false);
        private static readonly Completion image=(_,obj,error)=>Complete(obj,error,true);
        private static readonly nint system=NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
        private static readonly nint mode=Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(Foundation),"kCFRunLoopDefaultMode"));
        internal static readonly nint Content=Block(content),Image=Block(image);
        private static nint value;
        private static int done;

        private static nint Block(Completion invoke)
        {
            nint descriptor=Marshal.AllocHGlobal(16);
            Marshal.WriteInt64(descriptor,0,0);
            Marshal.WriteInt64(descriptor,8,32);
            nint block=Marshal.AllocHGlobal(32);
            Marshal.WriteIntPtr(block,0,NativeLibrary.GetExport(system,"_NSConcreteGlobalBlock"));
            Marshal.WriteInt32(block,8,1<<28);
            Marshal.WriteInt32(block,12,0);
            Marshal.WriteIntPtr(block,16,Marshal.GetFunctionPointerForDelegate(invoke));
            Marshal.WriteIntPtr(block,24,descriptor);
            return block;
        }

        private static void Complete(nint obj,nint error,bool cg)
        {
            value=error!=0 || obj==0 ? 0 : cg ? CGImageRetain(obj) : objc_retain(obj);
            Volatile.Write(ref done,1);
        }

        internal static nint Wait()
        {
            var elapsed=Stopwatch.StartNew();
            while (Volatile.Read(ref done)==0)
            {
                if (elapsed.ElapsedMilliseconds>6500) throw new IOException("ScreenCaptureKit 超时。");
                if (CFRunLoopRunInMode(mode,.01,1)==1) Thread.Sleep(2);
            }
            Volatile.Write(ref done,0);
            return value;
        }
    }

    private readonly record struct Source(nint Handle,uint Id,int Pid,double Width,double Height,string Title);

    private static string Name(nint obj,string key)
    {
        nint text=Send(obj,sel_registerName(key));
        if (text==0) return "";
        var s=Marshal.PtrToStringUTF8(Send(text,sel_registerName("UTF8String"))) ?? "";
        return new string(s.Where(c=>!char.IsControl(c)).Take(160).ToArray()).Trim();
    }

    private static Dictionary<uint,(int Pid,double W,double H)> VisibleWindows()
    {
        var result=new Dictionary<uint,(int,double,double)>();
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) return result;
        try
        {
            var integer=sel_registerName("intValue");
            nint count=CFArrayGetCount(list);
            for (int i=0;i<count;i++)
            {
                nint w=CFArrayGetValueAtIndex(list,i);
                if (GetInteger(CFDictionaryGetValue(w,WindowKeys.Layer),integer)!=0) continue;
                var frame=CFDictionaryGetValue(w,WindowKeys.Frame);
                if (frame==0 || CGRectMakeWithDictionaryRepresentation(frame,out var r)==0) continue;
                int pid=GetInteger(CFDictionaryGetValue(w,WindowKeys.Owner),integer);
                uint id=(uint)GetInteger(CFDictionaryGetValue(w,WindowKeys.Number),integer);
                if (id!=0 && pid>0 && r.Size.X>0 && r.Size.Y>0) result[id]=(pid,r.Size.X,r.Size.Y);
            }
        }
        finally { CFRelease(list); }
        return result;
    }

    private static Source[] Sources(nint content)
    {
        var visible=VisibleWindows();
        var items=Send(content,sel_registerName("windows"));
        var sources=new List<Source>();
        if (items==0) return [];
        nint count=CFArrayGetCount(items);
        for (int i=0;i<count;i++)
        {
            var window=CFArrayGetValueAtIndex(items,i);
            uint id=(uint)GetInteger(window,sel_registerName("windowID"));
            var owner=Send(window,sel_registerName("owningApplication"));
            if (!visible.TryGetValue(id,out var size) || owner==0 ||
                GetInteger(owner,sel_registerName("processID"))!=size.Pid) continue;
            string app=Name(owner,"applicationName"),name=Name(window,"title");
            if (app.Length+name.Length==0) continue;
            string title=string.Join(" · ",new[]{name,app}.Where(t=>t.Length>0));
            sources.Add(new(window,id,size.Pid,size.W,size.H,$"{title}   ·   {size.W} × {size.H}"));
        }
        return sources.ToArray();
    }

    private static bool StillVisible(Source source) =>
        CGPreflightScreenCaptureAccess()!=0 && VisibleWindows().TryGetValue(source.Id,out var current) &&
        current==(source.Pid,source.Width,source.Height);

    internal readonly record struct LiveSource(uint Id,int Pid,double Width,double Height)
    {
        // NSRunningApplication activates a process, not a specific window.
        // Without an unambiguous owner, a sibling could receive the user's input.
        internal bool IsOnlyVisibleWindow()
        {
            if (!OperatingSystem.IsMacOS() || Pid<=0 || Pid==Environment.ProcessId || CGPreflightScreenCaptureAccess()==0)
                return false;
            var windows=VisibleWindows();
            int owner=Pid;
            return windows.TryGetValue(Id,out var current) && current==(Pid,Width,Height)
                && windows.Values.Count(w=>w.Pid==owner)==1;
        }
    }

    internal static int RunMacWindowWorker()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(14) || CGPreflightScreenCaptureAccess()==0) return 5;
        nint pool=objc_autoreleasePoolPush(),content=0,filter=0,settings=0,space=0;
        try
        {
            NativeLibrary.Load(Kit);
            if (WindowKeys.Number==0 || WindowKeys.Layer==0 || WindowKeys.Frame==0 || WindowKeys.Owner==0) return 2;
            var share=objc_getClass("SCShareableContent");
            var manager=objc_getClass("SCScreenshotManager");
            if (share==0 || manager==0) return 2;
            RequestContent(share,sel_registerName("getShareableContentExcludingDesktopWindows:onScreenWindowsOnly:completionHandler:"),1,1,Replies.Content);
            content=Replies.Wait();
            if (content==0) return 5;
            var items=Sources(content);
            using var output=new BinaryWriter(Console.OpenStandardOutput(),Encoding.UTF8);
            int index=DesktopCapture.ChooseClient(output,items.Select(w=>w.Title).ToArray(),i =>
            {
                var source=items[i];
                return new LivePinTarget.Identity((nint)source.Id,(uint)source.Pid,0,
                    (int)Math.Round(source.Width),(int)Math.Round(source.Height));
            });
            if (index<0) return 0;
            var selected=items[index];
            if (!StillVisible(selected)) return 3;
            filter=WithObject(Send(objc_getClass("SCContentFilter"),sel_registerName("alloc")),
                sel_registerName("initWithDesktopIndependentWindow:"),selected.Handle);
            settings=Send(objc_getClass("SCStreamConfiguration"),sel_registerName("new"));
            if (filter==0 || settings==0) return 2;
            var size=MacWindowPixels.Size(selected.Width,selected.Height,Scale(filter,sel_registerName("pointPixelScale")));
            SetNumber(settings,sel_registerName("setWidth:"),size.Width);
            SetNumber(settings,sel_registerName("setHeight:"),size.Height);
            SetFlag(settings,sel_registerName("setShowsCursor:"),0);
            SetFlag(settings,sel_registerName("setIgnoreShadowsSingleWindow:"),1);
            space=CGColorSpaceCreateDeviceRGB();
            if (space==0) return 2;
            var capture=sel_registerName("captureImageWithFilter:configuration:completionHandler:");
            byte[] buffer=[];
            while (Console.ReadLine() is { } request)
            {
                bool review=request=="review-frame";
                if (review)
                {
                    if (!VisibleWindows().TryGetValue(selected.Id,out var now) || now.Pid!=selected.Pid) return 3;
                    selected=selected with { Width=now.W,Height=now.H };
                    size=MacWindowPixels.Size(now.W,now.H,Scale(filter,sel_registerName("pointPixelScale")));
                    SetNumber(settings,sel_registerName("setWidth:"),size.Width);
                    SetNumber(settings,sel_registerName("setHeight:"),size.Height);
                }
                if (!DesktopCapture.ReadArea(review || request=="frame-source" ? "frame" : request,size.Width,size.Height,out int x,out int y,out int width,out int height))
                    return 3;
                nint framePool=objc_autoreleasePoolPush(),image=0,ctx=0;
                GCHandle handle=default;
                try
                {
                    if (!StillVisible(selected)) return 3;
                    RequestImage(manager,capture,filter,settings,Replies.Image);
                    image=Replies.Wait();
                    if (image==0 || CGImageGetWidth(image)!=(nuint)size.Width || CGImageGetHeight(image)!=(nuint)size.Height ||
                        !StillVisible(selected)) return 3;
                    if (buffer.Length!=width*height*4) buffer=new byte[checked(width*height*4)];
                    else Array.Clear(buffer);
                    handle=GCHandle.Alloc(buffer,GCHandleType.Pinned);
                    ctx=CGBitmapContextCreate(handle.AddrOfPinnedObject(),(nuint)width,(nuint)height,8,(nuint)width*4,space,0x2002);
                    if (ctx==0) return 2;
                    var origin=MacWindowPixels.DrawOrigin(size,new PixelRect(x,y,width,height));
                    CGContextDrawImage(ctx,new Bounds { Origin=new Pair { X=origin.X,Y=origin.Y },
                        Size=new Pair { X=size.Width,Y=size.Height } },image);
                }
                finally
                {
                    if (ctx!=0) CGContextRelease(ctx);
                    if (handle.IsAllocated) handle.Free();
                    if (image!=0) CGImageRelease(image);
                    objc_autoreleasePoolPop(framePool);
                }
                output.Write(width);
                output.Write(height);
                output.Write(buffer);
                if (request=="frame-source")
                {
                    output.Write(selected.Id);
                    output.Write(selected.Pid);
                    output.Write(selected.Width);
                    output.Write(selected.Height);
                }
                output.Flush();
            }
            return 0;
        }
        catch (Exception) { return 2; }
        finally
        {
            if (space!=0) CGColorSpaceRelease(space);
            if (settings!=0) objc_release(settings);
            if (filter!=0) objc_release(filter);
            if (content!=0) objc_release(content);
            objc_autoreleasePoolPop(pool);
        }
    }
}
