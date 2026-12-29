#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using System.Runtime.InteropServices;
using SkiaSharp;
using Evidence=FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    [DllImport("user32.dll",EntryPoint="PostMessageW",ExactSpelling=true)]
    private static extern bool PostPrivateShortcut(nint target,uint message,nint wParam,nint lParam);

    internal async Task CheckWindowsBindings(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || IsVisible ||
            canReactivate || tray!=null || registered.Count!=0 || bindings.Count!=0 || testCaptureTray!=null ||
            testCaptureSource!=null || Portable.Data!=Path.Combine(Evidence.Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any()) throw new IOException("Fresh detached session required");
        string? mode=Environment.GetEnvironmentVariable("FLYPIN_WINDOWS_BINDINGS");
        if (mode is not ("fresh" or "legacy")) throw new ArgumentException("Unknown key profile");
        bool legacy=mode=="legacy";
        if (legacy) File.WriteAllText(Path.Combine(Portable.Data,"settings.xml"),"""
            <Preferences><Hotkeys>1</Hotkeys><CaptureKey>Ctrl+Alt+Shift+F18</CaptureKey>
            <DelayKey>Ctrl+Alt+Shift+F19</DelayKey><CopyKey>Ctrl+Alt+Shift+F20</CopyKey>
            <PinKey/><RestoreKey/><ClosePinsKey/></Preferences>
            """);
        var logical=ShortcutProfile.Parse(legacy?
            ["Ctrl+Alt+Shift+F18","","Ctrl+Alt+Shift+F19","","","Ctrl+Alt+Shift+F20"]:ShortcutProfile.Defaults);
        // Keep the user's F1 and normal system chords untouched. Only the final
        // Win32 registration of the empty-profile case uses alternate key codes.
        var chords=logical.ToDictionary(x=>x.Key,x=>legacy?x.Key:new ShortcutBinding("F"+(13+x.Value),7));
        var capture=logical.Single(p=>p.Value==0).Key;
        var key=chords[capture];
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(17));
        var token=timeout.Token;
        Task Wait(Func<bool> done,string what) => InkUndoCase.Until(done,what,token);
        int reads=0, callbacks=0;
        canReactivate=true;
        testCaptureTray=true;
        testCaptureSource=(rect,cancel)=>
        {
            if (++reads!=1) throw new IOException("Duplicate frame");
            var bitmap=new SKBitmap(rect.Width,rect.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(SKColors.Aquamarine);
            return Task.FromResult<SKBitmap?>(bitmap);
        };
        interceptShortcut=action=>action!=0 || ++callbacks>1;
        bindShortcut=(host,binding,press)=>chords.TryGetValue(binding,out var wire) &&
            wire.Mods==7 && wire.Codes.Win is >=124 and <=131
            ? GlobalShortcut.Bind(host,wire,press) : throw new IOException("Unexpected key");
        var blocker=new Window { ShowInTaskbar=false };
        try
        {
            var previous=new Dictionary<ShortcutBinding,GlobalShortcut>();
            using(var reserved=GlobalShortcut.Bind(blocker,key,()=>{}))
            {
                SetupShortcut(true,false);
                var menu=BuildClassicTrayMenu();
                Evidence.Check(GlobalF1.IsChecked==true && bindings.Count==logical.Count &&
                    logical.All(x=>bindings.TryGetValue(x.Key,out int action) && x.Value==action) &&
                    registered.Count==logical.Count-1 && !registered.ContainsKey(capture) && fullscreenTimer.IsEnabled &&
                    shortcutError?.Contains(capture.ToString())==true && !IsVisible,
                    "F01-01 "+mode+" Win32 conflict "+key+" mapped from "+capture+" reported; other bindings live");
                foreach(var pair in registered) previous.Add(pair.Key,pair.Value);
            }
            await Wait(()=>registered.Count==logical.Count && shortcutError==null,"two-second rebind");
            Evidence.Check(!fullscreenTimer.IsEnabled && registered.ContainsKey(capture) &&
                previous.All(x=>registered[x.Key]==x.Value),"F01-01 Win32 retry registers missing key only");
            var hwnd=TryGetPlatformHandle()?.Handle??0;
            uint vk=key.Codes.Win;
            if (hwnd==0 || !PostPrivateShortcut(hwnd,0x0312,0x5000+(int)(vk | key.Mods<<8),(int)(key.Mods|vk<<16)))
                throw new IOException("Posting to hidden test window failed");
            Window? Picker()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            await Wait(()=>Picker()!=null,"registered message delivery");
            await Task.Delay(120,token);
            Evidence.Check(reads==1 && callbacks==1 && capturing && !IsVisible,
                "F01-01 one directed WM_HOTKEY callback, one synthetic frame, no workbench");
            RegionPicker.ReleasePost(Picker()!,0x100,0x1b,1);
            await Wait(()=>!capturing && Picker()==null,"dismiss picker");
            Evidence.Check(reads==1 && callbacks==1 && !IsVisible && registered.Count==logical.Count,
                "F01-01 cancel returns hidden with registrations intact");
        }
        finally
        {
            blocker.Close();
            fullscreenTimer.Stop();
            ReleaseBindings();
            bindShortcut=GlobalShortcut.Bind;
            interceptShortcut=null;
            canReactivate=false;
            testCaptureTray=null;
            testCaptureSource=null;
        }
    }
}
#endif
