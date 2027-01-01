#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static class HostedWinInput
{
    [ComImport, Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProfiles {
        [PreserveSig] int ActivateProfile(uint type, ushort language, ref Guid clsid, ref Guid profile, IntPtr keyboard, uint flags);
    }
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("imm32")] static extern IntPtr ImmGetContext(IntPtr hwnd);
    [DllImport("imm32")] static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr context);
    [DllImport("imm32")] static extern bool ImmSetOpenStatus(IntPtr context,bool open);
    [DllImport("imm32")] static extern bool ImmGetOpenStatus(IntPtr context);
    [DllImport("imm32")] static extern bool ImmSetConversionStatus(IntPtr context,uint mode,uint sentence);
    [DllImport("user32")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32")] static extern uint MapVirtualKey(uint code,uint mode);

    [DllImport("user32")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,nuint extra);
    [DllImport("user32")] static extern nint WindowFromPoint(PixelPoint point);

    internal static void RequireSeat()
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsWindows() || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_OS")!="Windows" || Env("FLYPIN_NATIVE_WIN")!="ime" ||
            Path.GetDirectoryName(ClassicDesktopCheck.Root)!=Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","parity","win-x64"))
            throw new IOException("Hosted Windows IME workstation required");
    }

    private static nint Handle(Window host)=>host.TryGetPlatformHandle()?.Handle ?? 0;
    private static nint Guard(Window host,Control field)
    {
        RequireSeat();
        var hwnd=Handle(host);
        if (hwnd==0 || !host.IsActive || GetForegroundWindow()!=hwnd ||
            TopLevel.GetTopLevel(field)!=host || !field.IsEffectivelyVisible)
            throw new IOException("Wrong foreground window");
        return hwnd;
    }

    internal static async Task Focus(Window host)
    {
        RequireSeat();
        host.UpdateLayout();
        host.Activate();
        await InkUndoCase.Until(()=>host.IsActive && GetForegroundWindow()==Handle(host),"foreground "+host.Title,default);
    }

    internal static async Task Click(Window host,Control field,bool right)
    {
        var hwnd=Guard(host,field);
        var point=field.PointToScreen(new Point(Math.Min(13,field.Bounds.Width/2),Math.Min(14,field.Bounds.Height/2)));
        if (!SetCursorPos(point.X,point.Y)) throw new IOException("Move pointer");
        await Task.Delay(140);
        Guard(host,field);
        if (WindowFromPoint(point)!=hwnd) throw new IOException("Obscured editor");
        mouse_event(right?8u:2u,0,0,0,0);
        mouse_event(right?16u:4u,0,0,0,0);
        await Task.Delay(130);
    }

    internal static async Task SetPinyin(Window host,TextBox field)
    {
        var hwnd=Guard(host,field);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var manager=(IProfiles)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("33C53A50-F456-4884-B049-85FD643ECFED"))!)!;
        var clsid=new Guid("81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E");
        var profile=new Guid("FA550B04-5AD7-411F-A5AC-CA038EC515D7");
        const uint ForProcess=0x10000000, EnableProfile=1, IgnoreCurrentLanguage=4;
        var hr=manager.ActivateProfile(1,0x0804,ref clsid,ref profile,IntPtr.Zero,ForProcess|EnableProfile|IgnoreCurrentLanguage);
        Marshal.ThrowExceptionForHR(hr);
        await Task.Delay(1500);
        Guard(host,field);
        var context=ImmGetContext(hwnd);
        if (context==0) throw new IOException("Missing IMM context");
        try
        {
            ImmSetOpenStatus(context,true);
            ImmSetConversionStatus(context,0x401,0);
            await Task.Delay(650);
            if (!ImmGetOpenStatus(context) || (GetKeyboardLayout(0).ToInt64()&65535)!=0x804)
                throw new IOException($"IME closed or wrong keyboard {GetKeyboardLayout(0):X}");
        }
        finally { ImmReleaseContext(hwnd,context); }
    }

    internal static async Task Keys(Window host,TextBox field,params string[] names)
    {
        static void Press(byte key,uint flags)=>keybd_event(key,(byte)MapVirtualKey(key,0),flags,0);
        foreach(var name in names)
        {
            Guard(host,field);
            if (!field.IsFocused) throw new IOException("Text field not focused");
            bool ctrl=name.StartsWith("ctrl+",StringComparison.Ordinal);
            var key=ctrl?name[5..]:name;
            byte code=key switch {
                "End"=>35,"space"=>32,"Return"=>13,"Escape"=>27,
                _ when key.Length==1 && char.IsAsciiLetter(key[0])=>(byte)char.ToUpperInvariant(key[0]),
                _=>throw new IOException("Unexpected key "+name)
            };
            if (ctrl) Press(17,0);
            Press(code,0);
            Press(code,2);
            if (ctrl) Press(17,2);
            await Task.Delay(145);
        }
        await Task.Delay(160);
    }
}
#endif
