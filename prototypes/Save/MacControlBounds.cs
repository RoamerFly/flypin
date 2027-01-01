using Avalonia;
using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

internal static partial class MacPointer
{
    internal const int AxDeniedExit=5, AxUnavailableExit=7;
    private const string Services = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    [DllImport(Services)] private static extern byte AXIsProcessTrusted();
    [DllImport(Services)] private static extern nint AXUIElementCreateApplication(int pid);
    [DllImport(Services)] private static extern int AXUIElementSetMessagingTimeout(nint item,float seconds);
    [DllImport(Services)] private static extern int AXUIElementCopyAttributeValue(nint item,nint attribute,out nint value);
    [DllImport(Services)] private static extern int AXUIElementCopyAttributeValues(nint item,nint attribute,
        nint index,nint count,out nint values);
    [DllImport(Services)] private static extern nuint AXUIElementGetTypeID();
    [DllImport(Services)] private static extern nuint AXValueGetTypeID();
    [DllImport(Services)] private static extern byte AXValueGetValue(nint value,int kind,out Pair pair);
    [DllImport(Foundation)] private static extern nuint CFGetTypeID(nint value);
    [DllImport(Foundation)] private static extern nuint CFStringGetTypeID();
    [DllImport(Foundation)] private static extern nint CFStringCreateWithCString(nint allocator,string text,uint encoding);
    [DllImport(Foundation)] private static extern byte CFStringGetCString(nint text,[Out] byte[] buffer,nint size,uint encoding);

    internal static bool CanReadControls()
    {
        try { return AXIsProcessTrusted()!=0; }
        catch (Exception) { return false; }
    }

    // Both Quartz window bounds and AX positions are in global screen points.
    // Round the far edge independently before mapping into the captured bitmap.
    internal static PixelRect? ScreenRect(double x,double y,double w,double h)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x)>1000000 || Math.Abs(y)>1000000 ||
            !(w>=2 && w<=65536 && h>=2 && h<=65536)) return null;
        int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
        return new(left,top,(int)Math.Ceiling(x+w)-left,(int)Math.Ceiling(y+h)-top);
    }

    internal interface IControlTree
    {
        IEnumerable<nint> Children(nint item,bool windows,int limit);
        PixelRect? BoundsFor(nint item);
        string Role(nint item);
    }

    private sealed class AxTree : IControlTree, IDisposable
    {
        internal int Unavailable { get; private set; }
        private bool Failed(int status)
        {
            // A blocked AX provider is not a window with no controls.
            if (status==-25211) Unavailable=AxDeniedExit; // kAXErrorAPIDisabled
            if (status==-25204 && Unavailable==0) Unavailable=AxUnavailableExit; // kAXErrorCannotComplete
            return status!=0;
        }
        private const uint Utf8 = 0x08000100;
        private readonly Dictionary<string,nint> keys = [];
        internal nint Key(string name)
        {
            if (keys.TryGetValue(name,out var key)) return key;
            key = CFStringCreateWithCString(0,name,Utf8);
            if (key==0) throw new IOException("AX attribute unavailable");
            return keys[name]=key;
        }

        public void Dispose()
        {
            foreach (var key in keys.Values) CFRelease(key);
            keys.Clear();
        }

        public IEnumerable<nint> Children(nint item,bool windows,int limit)
        {
            if (limit<=0) yield break;
            int status = AXUIElementCopyAttributeValues(item,Key(windows ? "AXWindows" : "AXVisibleChildren"),
                0,limit,out var values);
            if (!windows && status==-25205) // kAXErrorAttributeUnsupported
                status = AXUIElementCopyAttributeValues(item,Key("AXChildren"),0,limit,out values);
            if (Failed(status) || values==0) yield break;
            try
            {
                int count = (int)CFArrayGetCount(values);
                for (int i=0;i<count;i++)
                {
                    var child = CFArrayGetValueAtIndex(values,i);
                    if (child!=0 && CFGetTypeID(child)==AXUIElementGetTypeID()) yield return child;
                }
            }
            finally { CFRelease(values); }
        }

        private Pair? ReadPair(nint item,string name,int kind)
        {
            if (Failed(AXUIElementCopyAttributeValue(item,Key(name),out var value)) || value==0) return null;
            try
            {
                return CFGetTypeID(value)==AXValueGetTypeID() && AXValueGetValue(value,kind,out var pair)!=0
                    ? pair : null;
            }
            finally { CFRelease(value); }
        }

        public PixelRect? BoundsFor(nint item) =>
            ReadPair(item,"AXPosition",1) is Pair p && ReadPair(item,"AXSize",2) is Pair size
                ? ScreenRect(p.X,p.Y,size.X,size.Y) : null;

        public string Role(nint item)
        {
            if (Failed(AXUIElementCopyAttributeValue(item,Key("AXRole"),out var value)) || value==0) return "";
            try
            {
                var buffer = new byte[96];
                return CFGetTypeID(value)==CFStringGetTypeID() && CFStringGetCString(value,buffer,buffer.Length,Utf8)!=0
                    ? Encoding.UTF8.GetString(buffer,0,Array.IndexOf(buffer,(byte)0)) : "";
            }
            finally { CFRelease(value); }
        }
    }

    internal static List<PixelRect> ControlRects(IControlTree tree,nint app,PixelRect window)
    {
        var result = new List<PixelRect>();
        int remaining = SnapBox.Limit;
        void Visit(nint parent,int depth)
        {
            if (depth>24 || remaining<=0) return;
            foreach (var child in tree.Children(parent,false,remaining))
            {
                if (--remaining<0) break;
                string role = tree.Role(child);
                if (role is "AXButton" or "AXCheckBox" or "AXRadioButton" or "AXTextField" or
                    "AXTextArea" or "AXLink" or "AXPopUpButton" or "AXComboBox" or "AXSlider" or
                    "AXMenuItem" or "AXRow" or "AXCell" or "AXIncrementor" or "AXDisclosureTriangle")
                {
                    if (tree.BoundsFor(child) is PixelRect rect && rect!=window &&
                        rect.X>=window.X && rect.Y>=window.Y && rect.Right<=window.Right && rect.Bottom<=window.Bottom)
                        result.Add(rect);
                }
                if (role is not ("AXStaticText" or "AXImage" or "AXWindow")) Visit(child,depth+1);
            }
        }

        bool found = false;
        foreach (var item in tree.Children(app,true,SnapBox.Limit))
        {
            if (tree.BoundsFor(item)!=window) continue;
            if (found) return []; // Same PID and geometry cannot identify two windows uniquely.
            found = true;
            Visit(item,1);
        }
        return result;
    }

    internal static int CollectControls()
    {
        using var input = new BinaryReader(Console.OpenStandardInput());
        var window = new SnapWindow((nint)input.ReadInt64(),input.ReadUInt32(),
            new(input.ReadInt32(),input.ReadInt32(),input.ReadInt32(),input.ReadInt32()));
        if (!CanReadControls()) return AxDeniedExit;
        bool Current()
        {
            var windows = new Dictionary<int,SnapWindow>();
            WindowBoxes(windows);
            return windows.Values.Contains(window) &&
                windows.Values.Count(w => w.ProcessId==window.ProcessId && w.Bounds==window.Bounds)==1;
        }
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (!Current()) return 3;
            var app = AXUIElementCreateApplication((int)window.ProcessId);
            if (app==0) return 3;
            try
            {
                AXUIElementSetMessagingTimeout(app,.15f);
                using var tree = new AxTree();
                var controls = ControlRects(tree,app,window.Bounds);
                if (!Current()) return 3;
                if (tree.Unavailable==AxDeniedExit || controls.Count==0 && tree.Unavailable!=0)
                    return tree.Unavailable;
                using var output = new BinaryWriter(Console.OpenStandardOutput());
                foreach (var r in controls)
                {
                    output.Write(r.X);
                    output.Write(r.Y);
                    output.Write(r.Width);
                    output.Write(r.Height);
                }
                return 0;
            }
            finally { CFRelease(app); }
        }
        finally { objc_autoreleasePoolPop(pool); }
    }
}
