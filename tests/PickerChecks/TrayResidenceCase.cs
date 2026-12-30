#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using Evidence=FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTrayResidence(IClassicDesktopStyleApplicationLifetime app)
    {
        bool windows=OperatingSystem.IsWindows();
        if (windows) ProfileTestDesktop.Require();
        else
        {
            static string? Read(string key)=>Environment.GetEnvironmentVariable(key);
            if (Read("GITHUB_ACTIONS")!="true" || Read("RUNNER_ENVIRONMENT")!="github-hosted" ||
                Read("FLYPIN_CHECK_INCREMENT")!="tray-residence" || DesktopCapture.UsesPortal ||
                Read("GITHUB_WORKSPACE") is not { Length:>0 } workspace ||
                OperatingSystem.IsMacOS() && (Read("RID") is not ("osx-x64" or "osx-arm64") ||
                    Path.GetDirectoryName(Evidence.Root)!=Path.Combine(workspace,"artifacts","parity",Read("RID")!)))
                throw new IOException("Requires a fresh macOS runner or a private Xvfb");
            if (!OperatingSystem.IsMacOS()) RequirePinXvfb();
        }
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || bindings.Count!=0 || portalKeys!=null || testCaptureTray!=null ||
            Portable.Data!=Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected detached workbench with empty profile");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token=deadline.Token;
        Task Until(Func<bool> check,string step) => InkUndoCase.Until(check,step,token);
        void CaptionClose(Window target)
        {
            if (windows) RegionPicker.ReleasePost(target,0x112,0xf060,0);
            else Evidence.Check(true,"native close "+target.GetType().Name+" "+ScrollOwnerNative.CloseOwned(target));
        }
        var route=Environment.GetEnvironmentVariable("FLYPIN_TRAY_RESIDENCE");
        if (route is not ("dialogs" or "exit" or "optout")) throw new ArgumentException("Unrecognised close command");
        if (route=="optout") CloseToTrayPreference.Write(Portable.Data,false);
        string[] profile = Enumerable.Range(11,6).Select(n=>"Ctrl+Alt+Shift+F"+n).ToArray();
        // F12 is a reserved debugger hotkey.
        profile[1]="Ctrl+Alt+Shift+F10";
        if (!windows) profile=Enumerable.Range(1,6).Select(n=>"Ctrl+Alt+Shift+"+n).ToArray();
        var expected=ShortcutProfile.Parse(profile);
        if (route=="exit")
        {
            ShortcutProfile.Write(Portable.Data,profile);
            File.WriteAllText(Path.Combine(Portable.Data,"global-f1"),"1");
            interceptShortcut=_=>true;
            bindShortcut=(window,key,act)=>expected.ContainsKey(key) && key.Mods==7 ?
                GlobalShortcut.Bind(window,key,act) : throw new IOException("Unexpected non-test key");
            SetupShortcut(true,false);
            Evidence.Check(registered.Count==6, "F10-04 six separate test bindings, "+(windows?"Win32":OperatingSystem.IsMacOS()?"Carbon":"X11"));
        }
        canReactivate=true;
        if (windows) testCaptureTray=true;
        else
        {
            InstallTray();
            // An immediate opt-out close can race the asynchronous icon registration.
            if (OperatingSystem.IsLinux())
                await Until(()=>File.Exists(Path.Combine(Evidence.Root,"sni-ready")),"SNI registration");
            Evidence.Check(tray?.IsVisible==true && await CanReturnToTray(),"F10-04 active tray for current profile");
        }
        var menu=windows?BuildClassicTrayMenu():tray!.Menu!;
        using var pixels=new SKBitmap(272,147,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.CornflowerBlue);
        LoadSelection(pixels,null,[],null,null);
        var previous=source;
        Show();
        await Until(()=>IsVisible && Bounds.Width>0,"workbench layout");
        var pin=PinWindow.FromReview(EditorInkRenderer.Png(pixels),[],Report);
        AddPin(pin);
        await Until(()=>pin.IsVisible && pin.Bounds.Width>0,"floating image");
        bool Kept() => !closed && previous!=null && source==previous && previous.GetPixel(160,90)==SKColors.CornflowerBlue &&
            pins.Contains(pin) && pin.IsVisible;
        try
        {
            if (route=="optout")
            {
                CaptionClose(this);
                await Until(()=>closed && !pin.IsVisible,"close with tray turned off");
                Evidence.Check(source==null && !IsVisible,"F10-04 explicit opt-out closes workbench and image pin");
                return;
            }
            ShowQuestions();
            await Until(()=>questions is {IsVisible:true},"question visible");
            var chat=questions!;
            chat.Draft.Text="待追问内容";
            if (route=="dialogs")
            {
                using var another=new SKBitmap(125,81,SKColorType.Bgra8888,SKAlphaType.Premul);
                another.Erase(SKColors.SeaGreen);
                var modal=ShowImageSave(another,null);
                await Until(()=>pinEditor is {IsVisible:true,classicImageSave:true},"open dedicated save");
                var editor=pinEditor!;
                CaptionClose(editor);
                await modal.WaitAsync(token);
                Evidence.Check(editor.closed && editor.exportedPath==null && pinEditor==null && IsEnabled && Kept() &&
                    chat.IsVisible && chat.Draft.Text=="待追问内容","F10-04 save X discards only export without closing question, pin or workbench");
                CaptionClose(chat);
                await Until(()=>questions==null,"question dismissed");
                Evidence.Check(!chat.IsVisible && IsVisible && Kept(),"F10-04 question X leaves original image and floating pin editable");
                return;
            }
            CaptionClose(this);
            await Until(()=>!IsVisible,"caption close to tray");
            Evidence.Check(Kept() && chat.IsVisible && chat.Draft.Text=="待追问内容" && registered.Count==6,
                "F10-04 default X hides workbench and preserves question, pin, image, six shortcuts");
            ActivateEditor(false);
            await Until(()=>IsVisible,"open existing workbench");
            Evidence.Check(Kept() && questions==chat && chat.Draft.Text=="待追问内容","F10-04 tray return keeps edit and draft");
            var quit=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header=="退出 FlyPin");
            typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(quit,null);
            await Until(()=>closed && !pin.IsVisible && !chat.IsVisible && questions==null,"exit all windows");
            var probe=new Window { ShowInTaskbar=false };
            var acquired=new List<GlobalShortcut>();
            try
            {
                foreach(var key in expected.Keys) acquired.Add(GlobalShortcut.Bind(probe,key,()=>{}));
                Evidence.Check(source==null && registered.Count==0 && acquired.Count==6 && !fullscreenTimer.IsEnabled && (windows || tray==null),
                    "F10-04 exit menu closes workbench, pin, question, all six native registrations can be reclaimed");
            }
            finally { foreach(var binding in acquired) binding.Dispose(); probe.Close(); }
        }
        finally
        {
            canReactivate=false;
            testCaptureTray=null;
            if(!closed) { fullscreenTimer.Stop(); ReleaseBindings(); Close(); }
        }
    }
}
#endif
