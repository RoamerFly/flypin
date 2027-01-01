using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Only compiled into the private hosted XDG test. No-argument starts come from GIO.
internal sealed class LinuxLogin : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || Env("HOME") is not { } home ||
            Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") || !Path.GetFileName(home).StartsWith("flypin-weston-") ||
            Env("XDG_RUNTIME_DIR")!=home || Env("XDG_CONFIG_HOME")!=Path.Combine(home,"config") ||
            Env("XDG_DATA_HOME")!=Path.Combine(home,"data") || PortableLaunch.Managed ||
            args is not ([] or ["enable" or "move" or "withdraw" or "empty" or "legacy" or "quick" or "pause-ui"])) return 2;
        string folder=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (Path.GetDirectoryName(folder)!=home || Path.GetFileName(folder) is not ("原 目录" or "新 目录") ||
            Environment.ProcessPath!=Path.Combine(folder,"FlyPin.Save")) return 3;
        var builder=AppBuilder.Configure<LinuxLogin>().UsePlatformDetect();
        if (Env("XDG_SESSION_TYPE")=="wayland")
        {
            if (Env("DISPLAY")!=null || Env("WAYLAND_DISPLAY")!="flypin-test") return 4;
            builder.UseWayland();
        }
        else if (Env("XDG_SESSION_TYPE")!="x11" || Env("DISPLAY")==null || Env("WAYLAND_DISPLAY")!=null) return 5;
        return builder.StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()=>Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new IOException();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async ()=>
        {
            try
            {
                DesktopTheme.Initialize(this);
                var host=new SaveWindow();
                app.MainWindow=host;
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(26));
                if (app.Args is ["pause-ui"])
                    await host.VerifyGnomePauseSettings(limit.Token);
                else if (app.Args is ["quick"])
                    await host.VerifyLinuxQuick(app,limit.Token);
                else if (app.Args is ["empty" or "legacy"])
                    await host.VerifyLinuxPrivacy(app.Args[0]=="legacy",limit.Token);
                else await host.VerifyLinuxLogin(app.Args!.SingleOrDefault() ?? "gio",limit.Token);
                app.Shutdown(0);
            }
            catch(Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task VerifyGnomePauseSettings(CancellationToken token)
    {
        if (!DesktopCapture.UsesPortal || !HasWaylandWindow || tray!=null ||
            Portable.Data!=Path.Combine(AppContext.BaseDirectory,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Private Wayland profile required");
        var xml=Path.Combine(Portable.Data,"settings.xml");
        var file=Path.Combine(Portable.Data,"pause-fullscreen");
        const string old="<Preferences><PauseFullscreen>true</PauseFullscreen></Preferences>";
        File.WriteAllText(xml,old);
        ConfigureWorkbench();
        GlobalF1.IsVisible=false;
        SetupWaylandShortcuts();
        var menu=BuildClassicTrayMenu();
        var pause=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header=="全屏时暂停快捷键");
        for(int i=0;i<80 && !pause.IsEnabled;i++) await Task.Delay(40,token);
        if (!CanPausePortal || !pause.IsChecked || !pause.IsEnabled || File.Exists(file))
            throw new IOException("Missing extension or legacy pause preference");
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var page in new[]{"系统","快捷键与动作"})
        {
            bool apply=page=="快捷键与动作";
            var view=new ClassicPreferences();
            new PreferenceEditor(this,view).Open(page);
            var result=ShowSettingsDialog(view,this);
            while (!view.IsVisible || view.ApplyButton.Bounds.Width<=0) await Task.Delay(40,token);
            view.Activate();
            await Task.Delay(220,token);
            var toggle=view.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(t=>
                AutomationProperties.GetName(t)==(apply ? "全屏应用前台时暂停快捷键" : "全屏应用前台时暂停"));
            if (IsVisible || !toggle.IsEffectivelyEnabled || toggle.IsChecked!=!apply || editTrayShortcut==null)
                throw new IOException("Incorrect initial state "+page);
            if (!apply)
            {
                editTrayShortcut(true);
                if (toggle.IsChecked!=false || pause.IsChecked || File.ReadAllText(file)!="0")
                    throw new IOException("Tray did not rebase settings");
            }
            toggle.IsChecked=true;
            Click(toggle);
            if (pause.IsChecked || File.ReadAllText(file)!="0") throw new IOException("Draft leaked");
            Click(apply ? view.ApplyButton : view.DismissButton);
            if (await result.WaitAsync(token)!=apply || pause.IsChecked!=apply || IsVisible ||
                File.ReadAllText(file)!=(apply?"1":"0") || File.ReadAllText(xml)!=old || PortalKeysActive ||
                File.Exists(Path.Combine(Portable.Data,PortalStartup)))
                throw new IOException("Settings apply/cancel "+page);
        }
        Console.WriteLine("F10-08 GNOME legacy + tray sync, both settings pages, draft, cancel, apply, no grant or workbench");
    }

    internal async Task VerifyLinuxLogin(string phase,CancellationToken token)
    {
        var entry=Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!,
            "autostart","app.flypin.desktop.login.desktop");
        static void Check(bool ok,string context)
        {
            if (!ok) throw new IOException(context+" "+LoginStartup.Read());
        }
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Show();
        bool x11=Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")=="x11";
        // GIO may launch the new process without a foreground activation token.
        while (!(x11 ? IsVisible : IsActive) || ClientSize.Width<=0) await Task.Delay(40,token);
        if (x11)
        {
            Activate();
            await Task.Delay(300,token);
        }
        foreach (bool apply in phase=="enable" ? new[]{false,true} : new[]{phase!="gio"})
        {
            var view=new ClassicPreferences();
            new PreferenceEditor(this,view).Open("系统");
            var accepted=ShowSettingsDialog(view,this);
            // Openbox can leave the owner active when reopening this modal.
            // Routed settings commands require a mounted, enabled view.
            if (x11)
            {
                while (!view.IsVisible || view.Body.Viewport.Height<=100 || view.ApplyButton.Bounds.Width<=0 ||
                    !view.ApplyButton.IsEffectivelyEnabled || !view.DismissButton.IsEffectivelyEnabled)
                    await Task.Delay(40,token);
                if (!view.IsActive) view.Activate();
                await Task.Delay(180,token);
            }
            else while (!view.IsActive || view.ApplyButton.Bounds.Width<=0) await Task.Delay(40,token);
            ToggleButton Field()=>view.Rows.GetVisualDescendants().OfType<ToggleButton>().Single(t=>
                AutomationProperties.GetName(t)=="登录后启动 FlyPin");
            if (phase=="move")
            {
                void Refresh()=>Click(view.Rows.GetVisualDescendants().OfType<Button>()
                    .Single(b=>Equals(b.Content,"重新检查")));
                void Conflict(byte[] before)
                {
                    Check(!Field().IsEffectivelyEnabled && LoginStartup.Read().Unavailable!=null,"conflicting toggle");
                    foreach (var request in new[]{false,true})
                    {
                        try { LoginStartup.Set(request); throw new InvalidOperationException("overwrote conflict"); }
                        catch(IOException) { }
                        Check(File.ReadAllBytes(entry).SequenceEqual(before),"conflict contents");
                    }
                }
                Conflict(File.ReadAllBytes(entry));
                File.Move(entry,entry+".old");
                byte[] foreign=System.Text.Encoding.UTF8.GetBytes("[Desktop Entry]\nType=Application\nName=Other\nExec=/bin/false\n");
                File.WriteAllBytes(entry,foreign);
                Refresh();
                Conflict(foreign);
                File.Delete(entry);
                File.CreateSymbolicLink(entry,entry+".old");
                Refresh();
                Conflict(File.ReadAllBytes(entry+".old"));
                Check(new FileInfo(entry).LinkTarget==entry+".old","symlink preserved");
                File.Delete(entry);
                Refresh();
            }
            bool old=phase is "withdraw" or "gio";
            var toggle=Field();
            Check(view.Heading.Text=="系统" && toggle.IsEffectivelyEnabled && toggle.IsEffectivelyVisible &&
                toggle.IsChecked==old && LoginStartup.Read()==(old,null),phase+" initial");
            toggle.IsChecked=!old;
            Click(toggle);
            Check(!accepted.IsCompleted && toggle.IsChecked!=old && LoginStartup.Read()==(old,null),phase+" draft");
            Click(apply ? view.ApplyButton : view.DismissButton);
            Check(await accepted.WaitAsync(token)==apply && LoginStartup.Read()==(apply ? !old : old,null),
                phase+" accepted="+apply);
            await Task.Delay(180,token);
        }
        if (phase=="gio") File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"gio-ready"),Environment.ProcessId.ToString());
    }
}
