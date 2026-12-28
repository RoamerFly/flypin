using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckMouseRoutes()
    {
        void Check(bool ok,string text) => ClassicDesktopCheck.Check(ok,text);
        var screen = new PixelRect(0,0,800,480);
        var target = new PixelRect(100,76,452,218);
        var actions = new List<RegionAction>();
        var results = new List<PixelRect>();
        using var picture = new RenderTargetBitmap(screen.Size,new Vector(96,96));
        using var frame = new SKBitmap(800,480,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        var p = new RegionPicker(picture,results.Add) {
            Focusable=true, picked=_=>{}, regionAction=actions.Add, cancelSelection=()=>actions.Add(RegionAction.Cancel),
            primary=RegionAction.Copy, toolbarOnRelease=true, snapPixels=frame,
            targets=new SnapTargets([new SnapBox(-1,target)],screen,screen.Size,false)
        };
        using var pointer = new Pointer(498,PointerType.Mouse,true);
        var host = new Window { Width=800,Height=480,Content=p.Surface(),WindowDecorations=WindowDecorations.None };
        Point Pt(double x,double y)
        {
            Rect area = p.ContentRect();
            var local = new Point(area.Left+x*area.Width/800,area.Top+y*area.Height/480);
            return p.TranslatePoint(local,host) ?? throw new IOException("missing surface");
        }
        void Down(Point at,int clicks=1,bool middle=false) => p.RaiseEvent(new PointerPressedEventArgs(p,pointer,host,at,1,
            new PointerPointProperties(middle ? RawInputModifiers.MiddleMouseButton : RawInputModifiers.LeftMouseButton,
                middle ? PointerUpdateKind.MiddleButtonPressed : PointerUpdateKind.LeftButtonPressed),0,clicks));
        void Up(Point at,bool middle=false) => p.RaiseEvent(new PointerReleasedEventArgs(p,pointer,host,at,2,
            new PointerPointProperties(0,middle ? PointerUpdateKind.MiddleButtonReleased : PointerUpdateKind.LeftButtonReleased),
            0,middle ? MouseButton.Middle : MouseButton.Left));
        void Drag(double x,double y,double endX,double endY)
        {
            Down(Pt(x,y));
            Up(Pt(endX,endY));
        }
        host.Show();
        try
        {
            await Task.Delay(150);
            Drag(632,351,634,353);
            Check(p.recalled==null && results.Count==0,"F01-05 empty gap ignores tiny drag");
            Drag(788,423,789,451);
            Check(p.recalled==null && results.Count==0,"F01-05 narrow strip invalid");
            Drag(10,31,1000,670);
            Check(p.recalled is PixelRect a && a.Right==800 && a.Bottom==480 && a.X>=9 && a.Y>=30,
                $"F01-05 clip to outer bounds {p.recalled}");
            p.ResetShape(CaptureShapeMode.Rectangle);
            Drag(330,244,150,112);
            Check(p.recalled is PixelRect b && Math.Abs(b.Width-180)<=1 && Math.Abs(b.Height-132)<=1 && !results.Any(),
                $"F01-05 reverse drag stages only {p.recalled}");
            p.ResetShape(CaptureShapeMode.Rectangle);
            var center = Pt(251,160);
            Down(center);
            Up(center);
            Check(p.recalled==target && p.snapHit?.Box==target,"F01-20 single click snaps to target");
            Down(center,1,true);
            Up(center,true);
            Check(!actions.Any() && !results.Any(),"F01-20 middle click default idle");
            Down(center,2);
            Up(center);
            Check(actions.SequenceEqual([RegionAction.Copy]) && results.SequenceEqual([target]),"F01-20 snapped double click copies once");
            OcrCopyPreference.Write(Portable.Data,true);
            foreach (var (binding,destination) in new[] {
                (SelectionMouseAction.Copy,RegionAction.Copy), (SelectionMouseAction.Pin,RegionAction.Pin),
                (SelectionMouseAction.Save,RegionAction.Save), (SelectionMouseAction.Recognize,RegionAction.Ocr),
                (SelectionMouseAction.QuickSave,RegionAction.QuickSave), (SelectionMouseAction.Cancel,RegionAction.Cancel) })
            {
                p.mouseSettings = new(binding,binding);
                foreach(bool middle in new[]{true,false})
                {
                    actions.Clear();
                    results.Clear();
                    Down(center,middle ? 1 : 2,middle);
                    if (middle && actions.Count!=0) throw new IOException("Middle action ran on press");
                    Up(center,middle);
                    Check(actions.SequenceEqual([destination]) && (destination==RegionAction.Cancel ?
                        results.Count==0 : results.SequenceEqual([target])),
                        $"F01-20 {(middle ? "middle up" : "double")} delivers {destination} once");
                }
            }
            actions.Clear();
            results.Clear();
            Down(center,1,true);
            Up(Pt(660,435),true);
            Check(actions.Count==0,"F01-20 middle release outside is inert");
            p.UseTool(PinTool.Arrow);
            Down(center,2);
            Up(Pt(310,237));
            Down(center,1,true);
            Up(center,true);
            Check(actions.Count==0 && results.Count==0 && p.ink?.Marks.Length==1,"F01-20 drawing owns double and middle clicks");
        }
        finally { host.Close(); }
    }
}
