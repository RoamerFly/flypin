#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckToolbarStates(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || app.Windows.Any(w=>w.IsVisible))
            throw new IOException("Fresh detached toolbar profile required");
        string[] cases=["day","night","history","nested","masked"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_STATES")?.Split(',',StringSplitOptions.TrimEntries) ?? cases;
        if (routes.Except(cases).Any() || routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unknown or duplicate toolbar state");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=deadline.Token;
        foreach (var route in routes)
        {
            bool dark=route=="night";
            void Reject(PixelRect area)=>throw new IOException("Unexpected output");
            using var frame=new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
            using var pixels=new SKBitmap(1024,544,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(SKColors.AliceBlue);
            var box=new PixelRect(61,100,873,295);
            var root=new RegionPicker(frame,Reject) { Focusable=true, picked=_=>{}, regionAction=_=>{},
                primary=RegionAction.Copy, recalled=box, snapPixels=pixels };
            var host=new Window { Width=1024, Height=544, WindowDecorations=WindowDecorations.None,
                RequestedThemeVariant=dark ? ThemeVariant.Dark : ThemeVariant.Light, Content=root.Surface() };
            var current=root;
            void Display(RegionPicker p)
            {
                current=p;
                current.regionAction=root.regionAction;
                current.primary=root.primary;
                host.Content=p.Surface();
            }
            using var pages=new HistoryBrowser(host,root,Display,token);
            using var layers=new Layers(_=>{},null,()=>false,readPointer:(_,_)=>null);
            // Inject the capability without selecting a real screen, sampling
            // its cursor or ever calling Begin/Finish on the refresh object.
            using var refresh=new FrameRefresh(host,root,null,null,token);
            if (route=="masked")
            {
                root.frameControls=refresh;
                root.mode=CaptureShapeMode.Ellipse;
                root.shape=new CaptureShape(root.mode,box.Size,[]);
            }
            try
            {
                host.Show();
                root.UpdateActionBar();
                await InkUndoCase.Until(()=>root.Child?.Bounds.Width>0,route+" toolbar mount",token);
                if (route is "day" or "night")
                {
                    await root.CheckToolbarPointer(host,dark,token);
                    continue;
                }
                if (route=="history")
                {
                    using var entry=new SKBitmap(370,200,SKColorType.Bgra8888,SKAlphaType.Premul);
                    entry.Erase(SKColors.Gold);
                    await LegacyReview.Archive(Portable.Data,entry,null,token);
                    root.browser=pages;
                    pages.Browse(1);
                    await InkUndoCase.Until(()=>!pages.Busy,"toolbar history load",token);
                    if (!current.Browsing) throw new IOException("History missing "+current.layerWarning);
                }
                if (route=="nested")
                {
                    layers.Push(root,Reject,Display);
                    if (current.depth!=1) throw new IOException("Layer missing "+root.layerWarning);
                    current.recalled=box;
                }
                current.UpdateActionBar();
                await InkUndoCase.Until(()=>current.Child?.Bounds.Width>0,route+" action bar",token);
                host.UpdateLayout();
                bool State(RegionAction action,bool enabled)
                {
                    var button=current.toolButtons[action];
                    var icon=(Avalonia.Controls.Shapes.Path)button.Content!;
                    return button.IsEffectivelyEnabled==enabled && icon.Stroke is ISolidColorBrush stroke &&
                        stroke.Color==Color.Parse(enabled?"#152F2A":"#506B62");
                }
                Check(State(RegionAction.Scroll,false) && State(RegionAction.Record,false) &&
                    State(RegionAction.Refresh,route=="masked") && State(RegionAction.Copy,true) &&
                    AutomationProperties.GetHelpText(current.toolButtons[RegionAction.Cancel])==
                        (route=="masked"?"取消（Esc）":"返回（Esc）"),
                    "F01-21 "+route+" media, refresh and copy availability, muted strokes and exit caption");
                Check(!current.ChooseAction(RegionAction.Scroll) && !current.ChooseAction(RegionAction.Record) &&
                    (route=="masked" || !current.ChooseAction(RegionAction.Refresh)) && host.IsVisible,
                    "F01-21 "+route+" disabled commands cannot dispatch or end selection");
            }
            finally { host.Close(); }
        }
    }

    private async Task CheckToolbarPointer(Window host,bool dark,CancellationToken token)
    {
        // 1.0.1 AuroraTheme.cs and SoftButton.OnPaint: truncate each channel
        // after each blend, including the initial selected/primary tint.
        Color mint=Color.Parse(dark?"#7CEEC0":"#14684F");
        Color Blend(Color c,float amount)
        {
            byte Channel(byte from,byte to)=>(byte)(from+(to-from)*amount);
            return Color.FromRgb(Channel(c.R,mint.R),Channel(c.G,mint.G),Channel(c.B,mint.B));
        }
        UseTool(PinTool.Arrow);
        host.UpdateLayout();
        using var mouse=new Pointer(987,PointerType.Mouse,true);
        foreach (var kind in new[]{RegionAction.Pen,RegionAction.Arrow,RegionAction.Ask})
        {
            string label="F01-21 "+(dark?"night ":"day ")+kind;
            bool selected=kind!=RegionAction.Pen;
            Color tint=selected ? Blend(Color.Parse(dark?"#123436":"#FFFFFF"),.2f)
                : Color.Parse(dark?"#102E30":"#EAF4EF");
            var button=toolButtons[kind];
            var icon=(Avalonia.Controls.Shapes.Path)button.Content!;
            var presenter=button.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var fill=((Grid)presenter.GetVisualParent()!).Children.OfType<Border>().Single();
            var origin=icon.TranslatePoint(default,button)!.Value;
            var center=button.TranslatePoint(new Point(17,17),host)!.Value;
            bool Is(Color c)=>fill.Background is ISolidColorBrush brush && brush.Color==c;
            void Cross(bool enter)=>button.RaiseEvent(new PointerEventArgs(enter?PointerEnteredEvent:PointerExitedEvent,
                button,mouse,host,enter?center:new Point(2,2),1,new(),0));
            async Task Inspect(Color expected,bool pressed,string state)
            {
                await InkUndoCase.Until(()=>Is(expected),label+" "+state+" expected "+expected,token);
                host.UpdateLayout();
                Check(fill.Bounds==new Rect(1.5,pressed?2.5:1.5,31,30) && icon.TranslatePoint(default,button)==origin &&
                    button.Opacity==1,label+" "+state+" "+expected+" inset "+fill.Bounds+" fixed glyph");
            }
            Cross(true);
            await Inspect(Blend(tint,.18f),false,"hover");
            button.RaiseEvent(new PointerPressedEventArgs(button,mouse,host,center,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            if (!button.IsPressed) throw new IOException(label+" press did not reach button");
            await Inspect(Blend(tint,DesktopTheme.Animations?.09f:.18f),true,"press");
            // Leave while held. Do not release over the button: no OCR,
            // questions, clipboard or selection delivery can be triggered.
            Cross(false);
            await Inspect(selected?tint:Colors.Transparent,false,"held pointer leaves");
            mouse.Capture(null);
        }
    }
}
#endif
