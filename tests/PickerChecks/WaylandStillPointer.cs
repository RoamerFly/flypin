using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// A test-only entry point. No hooks into capture, input or delivery.
internal sealed class WaylandStillPointer : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsLinux() || args is not ["still" or "cancel" or "unsupported" or "refresh" or "closed" or "revealed"] ||
            Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("HOME") is not { } home || Path.GetDirectoryName(home)!=Env("RUNNER_TEMP") ||
            !Path.GetFileName(home).StartsWith("flypin-still-") || home!=Env("XDG_RUNTIME_DIR") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(home,"FlyPin") ||
            Environment.CurrentDirectory!=Path.Combine(home,"FlyPin") || Directory.Exists("env/data") ||
            Env("WAYLAND_DISPLAY")!="still-pointer" || Env("DISPLAY")!=null || !DesktopCapture.UsesPortal) return 2;
        return AppBuilder.Configure<WaylandStillPointer>().UsePlatformDetect().UseWayland()
            .StartWithClassicDesktopLifetime(args);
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
                (RegionToolbarSettings.Defaults with { IncludeCursor=true }).Store(Portable.Data);
                var owner=new SaveWindow();
                app.MainWindow=owner;
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await owner.CheckStillPointer(app.Args![0],timeout.Token);
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }
}

public partial class SaveWindow
{
    internal async Task CheckStillPointer(string mode,CancellationToken timeout)
    {
        if (!HasWaylandWindow || Screens.All is not [var monitor] || monitor.Bounds!=new PixelRect(0,0,1600,1000) ||
            monitor.Scaling!=1 || source!=null || WindowSharing.IsChecked==true) throw new IOException("Expected one 1x output");
        int opened=0;
        bool released=false;
        RegionPicker? picker=null;
        using var observer=Window.WindowOpenedEvent.AddClassHandler<Window>((window,_)=>
        {
            if ((window.Content as RegionPicker ?? (window.Content as Grid)?.Children.OfType<RegionPicker>().FirstOrDefault())
                is not { } view) return;
            opened++;
            released=File.Exists("session-closed");
            picker=view;
            view.ObserveStill(window);
        },RoutingStrategies.Direct | RoutingStrategies.Bubble);
        var completed=new List<RegionAction>();
        await Capture(cancel:timeout,completed:completed.Add).WaitAsync(timeout);
        if (!RegionToolbarSettings.Read(Portable.Data).IncludeCursor)
            throw new IOException("The saved cursor preference changed");
        if (mode is "cancel" or "closed")
        {
            if (opened!=0 || source!=null || completed.Count!=0 || capturing || Message.Text?.Contains("超时")==true)
                throw new IOException("A cancelled request opened the picker or changed the editor");
            return;
        }
        if (opened!=1 || released!=(mode!="unsupported") || picker==null || completed is not [RegionAction.Edit] ||
            source is not { Width:680,Height:360 } || capturing)
            throw new IOException($"Wrong picker delivery {opened}, closed at open={released}, action={string.Join(',',completed)}");
        picker.CheckStillInput(mode);
        Folder.Text=Environment.CurrentDirectory;
        Stem.Text="still";
        Format.SelectedIndex=0;
        await pendingPreview.WaitAsync(timeout);
        WriteImage();
    }
}

internal sealed partial class RegionPicker
{
    private int stillKeys,stillOpens,stillEdits,stillRefresh;
    private bool stillMoved;
    internal void ObserveStill(Window host)
    {
        if (host.PlatformImpl?.GetType().Assembly.GetName().Name!="Avalonia.Wayland")
            throw new IOException("Expected native Wayland");
        host.Deactivated+=(_,_)=>
        {
            if (stillRefresh==1) File.WriteAllText("inactive",host.Opacity==0 ? "hidden" : "visible");
        };
        host.Activated+=(_,_)=>
        {
            if (stillRefresh==1 && File.Exists("inactive")) File.WriteAllText("active","resumed");
        };
        host.PropertyChanged+=(_,e)=>
        {
            if (e.Property!=OpacityProperty || stillRefresh!=1) return;
            if (host.Opacity==0) File.WriteAllText("live","F5");
            if (host.Opacity==1) File.WriteAllText("frozen",
                $"{host.IsActive} {frameControls?.IncludesCursor} {File.Exists("session-closed-2")} {recalled}");
        };
        host.AddHandler(KeyDownEvent,(_,e)=>
        {
            if (e.Key==Key.F5 && !File.Exists("live")) stillRefresh++;
            if (e.Key!=Key.OemTilde) return;
            int count=++stillKeys;
            Dispatcher.UIThread.Post(()=>File.WriteAllText("grave-"+count,(frameControls?.IncludesCursor==true).ToString()));
        },RoutingStrategies.Tunnel,true);
        host.AddHandler(PointerMovedEvent,(_,e)=>
        {
            var at=e.GetPosition(this);
            if (Math.Abs(at.X-1120)<2 && Math.Abs(at.Y-570)<2) stillMoved=true;
        },RoutingStrategies.Tunnel,true);
        bool ready=false,selected=false;
        LayoutUpdated+=(_,_)=>
        {
            if (host.ClientSize!=new Size(1600,1000) || host.RenderScaling!=1 || selectionSize!=new PixelSize(1600,1000)) return;
            if (!ready)
            {
                ready=true;
                File.WriteAllText("picker",(frameControls?.IncludesCursor==true).ToString());
            }
            if (selected || recalled is not { } box || !CanChooseAction || moreButton is not { Bounds.Width:>0 } more ||
                moreMenu==null || !toolButtons.TryGetValue(RegionAction.Edit,out var edit) || edit.Bounds.Width<=0) return;
            selected=true;
            edit.AddHandler(Button.ClickEvent,(_,_)=>stillEdits++,RoutingStrategies.Bubble,true);
            moreMenu.Opened+=(_,_)=>
            {
                stillOpens++;
                var option=moreMenu.ItemsSource?.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()=="在截图中显示鼠标指针");
                File.WriteAllText("menu-"+stillOpens,option==null ? "absent" : $"{option.IsChecked} {option.IsEnabled} {option.IsVisible}");
            };
            moreMenu.Closed+=(_,_)=>File.WriteAllText("dismissed-"+stillOpens,"ok");
            string Center(Button button)
            {
                var point=button.TranslatePoint(new(button.Bounds.Width/2,button.Bounds.Height/2),host)!.Value;
                return $"{Math.Round(point.X)} {Math.Round(point.Y)}";
            }
            File.WriteAllText("buttons",$"{box.X} {box.Y} {box.Width} {box.Height} {Center(more)} {Center(edit)}");
        };
    }
    internal void CheckStillInput(string mode)
    {
        if (!stillMoved || stillKeys!=(mode=="unsupported"?1:2) || stillOpens!=(mode=="revealed"?2:1) || stillEdits!=1 ||
            stillRefresh!=(mode is "refresh" or "revealed"?1:0))
            throw new IOException($"Unexpected physical inputs {stillMoved} {stillKeys}/{stillOpens}/{stillEdits}");
    }
}
