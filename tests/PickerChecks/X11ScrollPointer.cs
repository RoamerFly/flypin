using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

// Read placement and visible dimensions only. The GTK peer supplies all
// input and independently decodes the real clipboard, including the cursor.
public partial class SaveWindow
{
    static SaveWindow()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("FLYPIN_XVFB")!="1" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!=null) return;
        if (Environment.GetEnvironmentVariable("FLYPIN_PIN_OFFSET")=="1")
            Window.WindowOpenedEvent.AddClassHandler<Window>((w,_) =>
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"opened.txt"),w.GetType().Name+"\n"),
                Avalonia.Interactivity.RoutingStrategies.Direct|Avalonia.Interactivity.RoutingStrategies.Bubble);
        if (Environment.GetEnvironmentVariable("FLYPIN_PIN_MOVE")=="1")
            Window.WindowOpenedEvent.AddClassHandler<PinWindow>((pin,_)=>pin.ObserveMoves(),
                Avalonia.Interactivity.RoutingStrategies.Direct|Avalonia.Interactivity.RoutingStrategies.Bubble);
        string? last=null;
        void Note(string text)
        {
            if (text==last) return;
            last=text;
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"scroll-state.txt"),text+"\n");
        }
        static PixelPoint Center(Control c)=>c.PointToScreen(new(c.Bounds.Width/2,c.Bounds.Height/2));
        DispatcherTimer.Run(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
                app.MainWindow is not SaveWindow owner || owner.shortcut==null || owner.tray is not { IsVisible:true })
                return true;
            if (app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="FlyPin 滚动截图") is { } bar)
            {
                var controls=bar.GetVisualDescendants().OfType<Control>().ToArray();
                if (controls.OfType<TextBlock>().FirstOrDefault(t=>t.Name=="dimensions") is { Bounds.Width:>0 } size &&
                    controls.OfType<Button>().FirstOrDefault(b=>b.Name=="copyLong") is
                        { IsEffectivelyVisible:true,IsEffectivelyEnabled:true,Bounds.Width:>0 } copy)
                {
                    var label=Center(size);
                    var button=Center(copy);
                    if (Environment.GetEnvironmentVariable("FLYPIN_X11_EDGES")=="1")
                    {
                        static string Box(Window w)
                        {
                            var origin=w.PointToScreen(default);
                            var extent=PixelSize.FromSize(w.ClientSize,w.RenderScaling);
                            return $"{origin.X} {origin.Y} {extent.Width} {extent.Height}";
                        }
                        var grip=Center(controls.OfType<TextBlock>().Single(t=>t.Text=="⠿"));
                        var preview=app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="长图预览");
                        var panels=preview==null ? "none" : Box(preview);
                        Note($"edge {size.Text?.Replace(" ","")} {grip.X} {grip.Y} {button.X} {button.Y} "+
                            $"{Box(bar)} {panels}");
                        return true;
                    }
                    if (Environment.GetEnvironmentVariable("FLYPIN_X11_AUTO")=="1")
                    {
                        var toggle=controls.OfType<CheckBox>().Single(b=>b.Name=="auto");
                        var axis=controls.OfType<ComboBox>().Single(b=>b.Name=="direction");
                        var at=Center(toggle);
                        var feedback=Avalonia.Automation.AutomationProperties.GetHelpText(size);
                        Note($"long {size.Text?.Replace(" ","")} {at.X} {at.Y} {button.X} {button.Y} "+
                            $"{toggle.IsChecked} {toggle.IsEffectivelyEnabled} {axis.SelectedIndex} {feedback}");
                        return true;
                    }
                    Note($"long {size.Text?.Replace(" ","")} {label.X} {label.Y} {button.X} {button.Y} {bar.IsActive}");
                }
            }
            else if (app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域") is { } window)
            {
                var picker=window.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
                if (picker is { Bounds.Width:>0 })
                {
                    if (Environment.GetEnvironmentVariable("FLYPIN_SEAM") is "left" or "right")
                        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"screens.txt"),
                            window.Screens.All.OrderBy(s=>s.Bounds.X).Select(s=>
                                FormattableString.Invariant($"{s.Bounds.X} {s.Bounds.Y} {s.Bounds.Width} {s.Bounds.Height} {s.Scaling}"))
                            .Append($"host {window.PointToScreen(default)} {window.ClientSize} scale={window.RenderScaling}"));
                    Note(picker.ScrollInputState());
                }
            }
            else if (owner.scrollController!=null && Environment.GetEnvironmentVariable("FLYPIN_X11_EDGES")=="1")
                Note("capture-hidden");
            else Note("resident");
            return !owner.closed;
        },TimeSpan.FromMilliseconds(45));
    }
}

internal sealed partial class RegionPicker
{
    internal string ScrollInputState() => CanChooseAction && !anchor.HasValue && recalled is { } box
        ? $"toolbar {box.X} {box.Y} {box.Width} {box.Height}"
        : Environment.GetEnvironmentVariable("FLYPIN_SNAP_TRACE")=="1" && hover is { } h
        ? $"hover {h.X} {h.Y} {h.Width} {h.Height} {hoverMode} {targets?.SnapQueryState}" : "picker";
}

internal sealed partial class SnapTargets
{
    internal string SnapQueryState => $"pending={pendingRoot} timeout={timedOutRoot} native={controls.Values.Sum(c=>c.Count)}";
}

internal sealed partial class PinWindow
{
    internal void ObserveMoves()
    {
        void Log(string s)=>File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"moves.txt"),s+"\n");
        PositionChanged+=(_,e)=>Log($"pos {e.Point} client={ClientSize} wh={Width}x{Height}");
        SizeChanged+=(_,e)=>Log($"size {e.NewSize} pos={Position} zoom={zoom}");
        AddHandler(PointerMovedEvent,(_,e)=>{
            if(resizing!=null) Log($"move {e.GetPosition(this)} at {Position}");
        },Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
        AddHandler(KeyDownEvent,(_,e)=>Log($"key {e.Key} {e.KeyModifiers} handled={e.Handled} lock={locked} target={requestedPosition}"),
            Avalonia.Interactivity.RoutingStrategies.Tunnel,true);
    }
}
