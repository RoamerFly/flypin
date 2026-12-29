using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckToolbarDock(IClassicDesktopStyleApplicationLifetime app)
    {
        using var frame = new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        var picker = new RegionPicker(frame,_=>throw new IOException("exercising toolbar must not dispatch output"))
            { Focusable=true,picked=_=>{},regionAction=_=>{},primary=RegionAction.Copy };
        var window = new Window { Content=picker.Surface(),Width=1024,Height=544,WindowDecorations=WindowDecorations.None };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(23));
        window.Show();
        try
        {
            await InkUndoCase.Until(()=>Math.Abs(picker.Bounds.Width-1024)<.1 &&
                Math.Abs(picker.Bounds.Height-544)<.1,"F01-22 selector at 1024x544",stop.Token);
            PixelRect[] wide=[new(0,0,1024,544)];
            PixelRect[] dual=[new(0,0,420,544),new(420,0,604,544)];
            // Fixed expected bounds from 1.0.1 SelectionToolbar.PlaceToolbar.
            // The single-display run in X5 checked wrapping and the normal case.
            (string name, PixelRect[] monitors,PixelRect box,Rect expected)[] cases=[
                ("northwest",wide,new(0,0,66,77),new(0,87,669,41)),
                ("northeast",wide,new(950,0,74,130),new(355,140,669,41)),
                ("southwest",wide,new(0,454,75,90),new(0,403,669,41)),
                ("southeast",wide,new(960,436,64,108),new(355,385,669,41)),
                ("full",wide,new(0,0,1024,544),new(355,500,669,41)),
                ("thin",wide,new(244,491,602,2),new(177,503,669,41)),
                ("spill",wide,new(244,492,602,2),new(177,441,669,41)),
                ("west",dual,new(300,410,200,100),new(10,322,410,78)),
                ("east",dual,new(350,100,160,80),new(420,190,554,78)),
                ("seam",dual,new(320,120,200,39),new(420,169,554,78)),
                ("portrait",[new(0,0,222,544),new(222,0,802,544)],new(160,0,50,544),new(16,389,194,152)),
                ("gap",[new(0,0,420,544),new(420,200,604,344)],new(389,100,302,105),new(420,215,554,78))
            ];
            var subset=Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_DOCK")?.Split(',') ?? cases.Select(x=>x.name).ToArray();
            if (subset.Length==0 || subset.Except(cases.Select(x=>x.name)).Any())
                throw new IOException("Unknown monitor layout");
            foreach(var (name,monitors,box,expected) in cases.Where(x=>subset.Contains(x.name)))
            {
                picker.monitorAreas=monitors;
                picker.combinedDisplay=monitors.Length>1;
                picker.recalled=box;
                window.UpdateLayout();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,
                    Avalonia.Threading.DispatcherPriority.Background);
                var bar=(Border)picker.Child!;
                Check(bar.Bounds==expected,"F01-22 "+name+" actual="+bar.Bounds+" expected="+expected);
                // Weston can parent a Window under a separate presentation
                // root. Hit test the composited surface in root coordinates.
                var root = picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached toolbar");
                if (root is not IInputElement input) throw new IOException("No input root: "+root.GetType());
                Visual? Target(Point at) => input.InputHitTest(picker.TranslatePoint(at,root)!.Value) as Visual;
                Button? Hit(Point at) => Target(at)?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault();
                var buttons=((SelectionButtons)bar.Child!).Children.OfType<Button>().ToArray();
                // A completed layout does not mean the compositor has
                // presented this location yet. Wait for its first live cell,
                // then check every original corner, center and gap.
                var origin=buttons[0].TranslatePoint(new Point(17,17),picker)!.Value;
                for(int delay=0; delay<130 && Hit(origin)!=buttons[0]; delay++) await Task.Delay(20,stop.Token);
                foreach(var button in buttons)
                {
                    var p=button.TranslatePoint(default,picker)!.Value;
                    foreach(var point in new[]{new Point(1,1),new Point(17,17),new Point(33,33)})
                    {
                        var at=new Point(p.X+point.X,p.Y+point.Y);
                        var hit=Hit(at);
                        if (hit!=button && (hit!=null || button.IsEnabled))
                            throw new IOException($"F01-22 {name} {button.Tag} miss at {at}, got {hit?.Tag} root={root.GetType().Name} active={window.IsActive} target={Target(at)} center={Target(new Point(p.X+17,p.Y+17))} surface={picker.Bounds} at={button.Bounds}");
                    }
                    if (Hit(new Point(p.X+35,p.Y+17))!=null) throw new IOException("Gap hit "+name+" "+button.Tag);
                }
                Check(buttons.Length==18,"F01-22 "+name+" reachable cells, interiors and inter-button gaps");
                if (name is "portrait" or "gap") await Snap(window,"toolbar-"+name);
            }
        }
        finally {window.Close();}
    }
}
