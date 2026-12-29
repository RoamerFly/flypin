#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTrayHotkeys(IClassicDesktopStyleApplicationLifetime app)
    {
        string desktop = ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || capturing || tray!=null ||
            registered.Count!=0 || bindings.Count!=0 || portalKeys!=null ||
            Portable.Data!=Path.Combine(Evidence.Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected a detached fresh workbench");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token=timeout.Token;
        string? mode = Environment.GetEnvironmentVariable("FLYPIN_TRAY_HOTKEYS");
        string Data(string file) => Path.Combine(Portable.Data,file);
        Task Until(Func<bool> test,string label) => InkUndoCase.Until(test,label,token);
        if (mode=="monitor")
        {
            if (!Guid.TryParseExact(Path.GetFileName(Evidence.Root),"N",out _) ||
                File.ReadAllText(Evidence.Root+".fixture")!=desktop) throw new IOException("Expected private parent");
            var monitor = new Window { ShowInTaskbar=false, WindowDecorations=WindowDecorations.None,
                WindowState=WindowState.FullScreen, Title="独立全屏测试" };
            monitor.Show();
            try
            {
                nint handle = monitor.TryGetPlatformHandle()!.Handle;
                await Until(()=>ForegroundFullscreen.CoversMonitor(handle,false),"full monitor area");
                File.WriteAllText(Evidence.Root+".hwnd",handle.ToString());
                while (!File.Exists(Evidence.Root+".stop")) await Task.Delay(75,token);
                Evidence.Check(true,"independent private full screen closed on signal");
            }
            finally { monitor.Close(); }
            return;
        }
        if (mode is not ("sync" or "pause")) throw new ArgumentException("Unknown switch case");
        string[] profile = mode=="pause"
            ? ["Ctrl+Shift+Alt+F19","","Ctrl+Shift+Alt+F20","","",""]
            : ["Ctrl+Shift+Alt+F17","","Ctrl+Shift+Alt+F18","","",""];
        var expected = ShortcutProfile.Parse(profile);
        ShortcutProfile.Write(Portable.Data,profile);
        File.WriteAllText(Data("global-f1"),"1");
        File.WriteAllText(Data("pause-fullscreen"),"0");
        nint foreground=0;
        testFullscreenWindow=()=>foreground;
        interceptShortcut = _ => true;
        bindShortcut = (owner,key,pressed) =>
        {
            if (!expected.ContainsKey(key) || key.Mods!=7 || key.Key is not ("F17" or "F18" or "F19" or "F20"))
                throw new IOException("Refused unexpected chord");
            return GlobalShortcut.Bind(owner,key,pressed);
        };
        bool Bound() => registered.Count==2 && expected.All(x=>registered.ContainsKey(x.Key) && bindings[x.Key]==x.Value);
        static void Hit(NativeMenuItem item)
        {
            if (!item.IsEnabled) throw new IOException("Disabled: "+item.Header);
            typeof(NativeMenuItem).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic)
                .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(item,null);
        }
        try
        {
            SetupShortcut(true,false);
            var menu=BuildClassicTrayMenu();
            NativeMenuItem Item(string name) => menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header==name);
            var off=Item("禁用全局快捷键");
            var pause=Item("全屏时暂停快捷键");
            RefreshTrayShortcuts();
            Evidence.Check(Bound() && !off.IsChecked && !pause.IsChecked && !IsVisible,
                "F10-08 "+mode+" private "+string.Join("/",expected.Keys)+" bound, workbench hidden: "+Message.Text);
            if (mode=="pause")
            {
                Hit(pause);
                await Until(()=>pause.IsChecked && fullscreenTimer.IsEnabled,"enable monitor timer");
                string output=Path.Combine(Evidence.Root,Guid.NewGuid().ToString("N"));
                File.WriteAllText(output+".fixture",desktop);
                var start=new ProcessStartInfo(Environment.ProcessPath!) {
                    UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Evidence.Root };
                if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(Evidence).Assembly.Location);
                start.ArgumentList.Add(output);
                start.Environment["FLYPIN_TRAY_HOTKEYS"]="monitor";
                using var child=Process.Start(start) ?? throw new IOException("Cannot open private monitor");
                try
                {
                    while (!File.Exists(output+".hwnd") && !child.HasExited) await Task.Delay(60,token);
                    if (child.HasExited) throw new IOException(File.ReadAllText(Path.Combine(output,"error.txt")));
                    var saved=registered.Values.ToArray();
                    foreground=nint.Parse(File.ReadAllText(output+".hwnd"));
                    await Until(()=>registered.Count==0,"release while external window covers monitor");
                    using (var first=GlobalShortcut.Bind(this,expected.Keys.First(),()=>{}))
                    using (var second=GlobalShortcut.Bind(this,expected.Keys.Last(),()=>{}))
                        Evidence.Check(ShouldPause && !off.IsChecked && GlobalF1.IsChecked==true &&
                            File.ReadAllText(Data("global-f1"))=="1" && !IsVisible,
                            "F10-08 timer released both native registrations during external fullscreen without changing profile");
                    File.WriteAllText(output+".stop","1");
                    await child.WaitForExitAsync(token);
                    await Until(Bound,"restore after leaving fullscreen");
                    Evidence.Check(child.ExitCode==0 && !registered.Values.Intersect(saved).Any() && !ShouldPause &&
                        pause.IsChecked && !IsVisible && File.ReadAllText(Data("pause-fullscreen"))=="1",
                        "F10-08 destroyed fullscreen HWND, original two mappings re-registered automatically");
                }
                finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
                return;
            }
            Hit(off);
            await Until(()=>off.IsChecked && registered.Count==0,"disable via tray");
            Hit(pause);
            await Until(()=>pause.IsChecked,"pause via tray");
            Evidence.Check(!IsVisible && File.ReadAllText(Data("global-f1"))=="0" &&
                File.ReadAllText(Data("pause-fullscreen"))=="1","F10-08 both switches persisted without opening the workbench");
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task<ClassicPreferences> Open()
            {
                ShowPreferences();
                await Until(()=>editTrayShortcut!=null && app.Windows.OfType<ClassicPreferences>().Any(v=>v.IsVisible),"open preferences");
                return app.Windows.OfType<ClassicPreferences>().Single(v=>v.IsVisible);
            }
            ClassicPreferences view=await Open();
            ToggleButton Read(string label) => view.Rows.GetVisualDescendants().OfType<ToggleButton>()
                .Single(t=>AutomationProperties.GetName(t)==label);
            void Page(string page) => Click(view.Navigation.Children.OfType<Button>().Single(b=>Equals(b.Content,page)));
            const string global="启用全局快捷键", pauseLabel="全屏应用前台时暂停", other="用普通打开方式打开图片时也直接贴图";
            bool? original=Read(other).IsChecked;
            Evidence.Check(Read(global).IsChecked==false && Read(pauseLabel).IsChecked==true,"F10-08 opening system page reflects tray");
            Read(other).IsChecked=original!=true;
            Click(Read(other));
            Hit(off);
            await Until(()=>Bound() && !off.IsChecked && Read(global).IsChecked==true,"sync open system page");
            Page("快捷键与动作");
            Hit(pause);
            await Until(()=>!pause.IsChecked && Read(pauseLabel+"快捷键").IsChecked==false,"sync open shortcut page");
            await Evidence.Snap(view,"shortcut-switch");
            Page("系统");
            Evidence.Check(Read(other).IsChecked!=original && Read(global).IsChecked==true && Read(pauseLabel).IsChecked==false,
                "F10-08 tray click updates both preferences pages and keeps unrelated draft");
            Click(view.DismissButton);
            await Until(()=>!view.IsVisible && editTrayShortcut==null && CaptureDialog==null,"dismiss");
            view=await Open();
            Evidence.Check(Read(other).IsChecked==original && Read(global).IsChecked==true && Read(pauseLabel).IsChecked==false &&
                Bound() && !IsVisible && File.ReadAllText(Data("global-f1"))=="1" && File.ReadAllText(Data("pause-fullscreen"))=="0",
                "F10-08 cancel discards only draft, reopening keeps both tray edits and registrations");
            Click(view.DismissButton);
        }
        finally
        {
            fullscreenTimer.Stop();
            ReleaseBindings();
            interceptShortcut=null;
            testFullscreenWindow=null;
            bindShortcut=GlobalShortcut.Bind;
        }
    }
}
#endif
