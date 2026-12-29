using Avalonia;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    // Keep an explicit provider refusal distinct from an empty tree, a
    // disappearing window or a timed-out query. The other provider may work.
    private const int ControlAccessDenied=unchecked((int)0x80070005);
    internal const int RestrictedControlsExit=6;
    private static bool ControlReadDenied(Exception error)=>
        error is UnauthorizedAccessException or COMException { HResult:ControlAccessDenied };

    // UIAutomationCore.dll type library. Only the methods needed to cache
    // control types and physical bounds are projected. No text/value requests.
    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomation
    {
        void _VtblGap1_3();
        IElement ElementFromHandle(nint window);
        void _VtblGap2_13();
        ICache CreateCacheRequest();
        ICondition CreateTrueCondition();
    }

    [ComImport, Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICondition { }

    [ComImport, Guid("B32A92B5-BC25-4078-9C08-D7EE95C48E03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICache { void AddProperty(int id); }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElement
    {
        void _VtblGap1_5();
        IElements FindAllBuildCache(int scope,ICondition condition,ICache cache);
        void _VtblGap2_44();
        int CachedControlType();
        void _VtblGap3_16();
        int CachedIsOffscreen();
        void _VtblGap4_4();
        WinBounds CachedBoundingRectangle();
    }

    [ComImport, Guid("14314595-B4BC-4055-95F2-58F2E42C9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElements
    {
        int Length();
        IElement GetElement(int index);
    }

    [SupportedOSPlatform("windows")]
    private static int CollectControls()
    {
        SetThreadDpiAwarenessContext(-4);
        using var input = new BinaryReader(Console.OpenStandardInput());
        var handle = (nint)input.ReadInt64();
        uint pid = input.ReadUInt32();
        bool Valid() => GetWindowThreadProcessId(handle,out var owner) != 0 && owner == pid &&
            IsWindowVisible(handle) && !IsIconic(handle);
        if (!Valid()) return 3;
        // A slow MSAA bridge must not hold up an otherwise useful UIA result.
        var legacy = Task.Run(() => {
            bool refused=false;
            var boxes=LegacyControlBoxes(handle,()=>refused=true);
            return (boxes,refused);
        });
        var result = new HashSet<PixelRect>();
        bool denied=false;
        try { CollectAutomation(handle,result,()=>denied=true); }
        catch (Exception error) when (ControlReadDenied(error)) { denied=true; }
        catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException) { }
        try
        {
            if (legacy.Wait(160))
            {
                result.UnionWith(legacy.Result.boxes);
                denied |= legacy.Result.refused;
            }
        }
        catch (AggregateException) { }
        if (!Valid()) return 3;
        using var output = new BinaryWriter(Console.OpenStandardOutput());
        foreach (var box in result.Take(SnapBox.Limit))
        {
            output.Write(box.X);
            output.Write(box.Y);
            output.Write(box.Width);
            output.Write(box.Height);
        }
        // The selector clips to the capture area and discards whole-window
        // boxes. Only it knows whether a useful fallback control survived.
        return denied ? RestrictedControlsExit : 0;
    }

    [SupportedOSPlatform("windows")]
    private static void CollectAutomation(nint handle,HashSet<PixelRect> result,Action denied)
    {
        var type = Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"),true)!;
        var api = (IAutomation)Activator.CreateInstance(type)!;
        var cache = api.CreateCacheRequest();
        cache.AddProperty(30001); // BoundingRectangle
        cache.AddProperty(30003); // ControlType
        cache.AddProperty(30022); // IsOffscreen
        var root = api.ElementFromHandle(handle);
        var nodes = root.FindAllBuildCache(4,api.CreateTrueCondition(),cache);
        int count = Math.Min(nodes.Length(),SnapBox.Limit);
        for (int i=0;i<count;i++)
        {
            try
            {
                var element = nodes.GetElement(i);
                // Exclude decorative text, layout panes and the window itself.
                if (element.CachedControlType() is not (50000 or 50002 or 50003 or 50004 or 50005
                    or 50007 or 50011 or 50013 or 50014 or 50015 or 50016 or 50019 or 50024 or 50029
                    or 50031 or 50035) || element.CachedIsOffscreen()!=0) continue;
                var r = element.CachedBoundingRectangle();
                if ((long)r.Right-r.Left is < 4 or > 65536 || (long)r.Bottom-r.Top is < 4 or > 65536) continue;
                result.Add(new PixelRect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top));
            }
            catch (Exception error) when (ControlReadDenied(error)) { denied(); }
            catch (COMException) { } // A single invalidated element should not discard siblings.
        }
    }

    private static bool SameSnapWindow(SnapWindow window)
    {
        if (!IsWindowVisible(window.Handle) || IsIconic(window.Handle) ||
            GetWindowThreadProcessId(window.Handle,out var pid)==0 || pid!=window.ProcessId) return false;
        if (FrameBounds(window.Handle,9,out var r,16)!=0 && !GetWindowRect(window.Handle,out r)) return false;
        return r.Left==window.Bounds.X && r.Top==window.Bounds.Y &&
            r.Right==window.Bounds.Right && r.Bottom==window.Bounds.Bottom;
    }
}
