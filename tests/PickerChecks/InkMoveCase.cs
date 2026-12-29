#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckInkMove(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || app.Windows.Any(w=>w.IsVisible))
            throw new IOException("Fresh detached picker required");
        string[] cases=["overlap","axis","duplicate","boundary"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_INK_MOVE")?.Split(',',StringSplitOptions.TrimEntries) ?? cases;
        if (routes.Except(cases).Any() || routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unknown or duplicate in-place move scenario");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var image=new RenderTargetBitmap(new PixelSize(640,384),new Vector(96,96));
        foreach (var route in routes)
        {
            var box=new PixelRect(28,34,600,350);
            var picker=new RegionPicker(image,_=>throw new IOException("Unexpected delivery")) {
                Focusable=true, picked=_=>{}, regionAction=_=>{}, primary=RegionAction.Copy, recalled=box };
            var host=new Window { Content=picker.Surface(), Width=860, Height=544, WindowDecorations=WindowDecorations.None };
            try
            {
                host.Show();
                picker.UpdateActionBar();
                await InkUndoCase.Until(()=>picker.Child?.Bounds.Width>0,route+" toolbar",timeout.Token);
                picker.InkChoices().OfType<MenuItem>().Single(i=>i.Header as string=="选择标注")
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                host.UpdateLayout();
                picker.ExerciseInkMove(host,box,route);
            }
            finally { host.Close(); picker.ReleasePreview(); }
        }
    }

    private void ExerciseInkMove(Window host,PixelRect box,string route)
    {
        if (ink is not { Tool:PinTool.Select } model || !inkMode) throw new IOException("Select tool unavailable");
        // Two overlapping pen marks, then an unrelated, higher layer. Moving
        // mark #2 must not raise it above #3, while copies go above both.
        model.Load([
            new(PinTool.Pen,0xff123456,4,[new(95,141),new(256,141)]),
            new(PinTool.Pen,0xffd84a2f,8,[new(130,141),new(300,141)]),
            new(PinTool.Cover,0xff005c43,3,[new(365,180),new(460,290)])
        ]);
        var original=model.Marks;
        var area=ContentRect();
        using var pointer=new Pointer(871,PointerType.Mouse,true);
        Point At(int x,int y)=>this.TranslatePoint(new Point(area.X+area.Width*(x+.2)/640,
            area.Y+area.Height*(y+.2)/384),host)!.Value;
        void Down(int x,int y,KeyModifiers mods=0)=>RaiseEvent(new PointerPressedEventArgs(this,pointer,host,At(x,y),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),mods,1));
        void Drag(int x,int y,KeyModifiers mods=0)=>RaiseEvent(new PointerEventArgs(PointerMovedEvent,this,pointer,
            host,At(x,y),2,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),mods));
        void Up(int x,int y,KeyModifiers mods=0)=>RaiseEvent(new PointerReleasedEventArgs(this,pointer,host,At(x,y),3,
            new(0,PointerUpdateKind.LeftButtonReleased),mods,MouseButton.Left));
        static bool Shifted(PinMark mark,int x,int y)=>mark is { Tool:PinTool.Pen, Color:0xffd84a2f, Width:8 } &&
            mark.Points is [var a,var b] && a==new MarkPoint(130+x,141+y) && b==new MarkPoint(300+x,141+y);
        void Verify(bool ok,string label)=>Check(ok && host.IsVisible && recalled==box && inkMode,
            $"F02-17 {route} {label} / selected={model.Selected} preview={model.PreviewSelection} count={model.Marks.Length}");
        switch (route)
        {
            case "overlap":
                Down(205,141,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
                Verify(pointer.Captured==this && model.Selected==1,"top overlapping stroke wins");
                Drag(250,205,KeyModifiers.Alt);
                Up(250,205,KeyModifiers.Alt);
                Verify(model.Marks.Length==3 && model.Selected==1 && Shifted(model.Marks[1],45,64) &&
                    model.Marks[0]==original[0] && model.Marks[2]==original[2] && Shifted(original[1],0,0),
                    "late Alt and command do not copy or reorder strokes");
                break;
            case "axis":
                Down(205,141);
                Drag(255,191,KeyModifiers.Shift);
                Verify(Shifted(model.Preview[1],50,0),"Shift during drag resolves equal deltas horizontally");
                Drag(255,191);
                Verify(Shifted(model.Preview[1],50,50),"releasing Shift at the same point frees preview");
                Up(255,191,KeyModifiers.Shift);
                Verify(Shifted(model.Marks[1],50,0),"Shift pressed again on release constrains final position");
                Down(255,141,KeyModifiers.Shift);
                Drag(260,210,KeyModifiers.Shift);
                Verify(Shifted(model.Preview[1],50,69),"dominant vertical movement");
                Up(260,210);
                Verify(Shifted(model.Marks[1],55,69),"Shift released on button up unlocks both axes");
                break;
            case "duplicate":
                Down(205,141,KeyModifiers.Alt);
                Drag(226,241,KeyModifiers.Shift);
                Verify(model.Preview.Length==4 && model.PreviewSelection==3 && Shifted(model.Preview[3],0,100) &&
                    model.Marks==original && model.Selected==1,"copy preview and handles follow the new stroke");
                Up(226,241,KeyModifiers.Shift);
                Verify(model.Marks.Length==4 && model.Selected==3 && Shifted(model.Marks[3],0,100) &&
                    model.Marks.Take(3).SequenceEqual(original),"Alt sampled at press appends one copy after all layers");
                Verify(model.Undo() && original==model.Marks && !model.CanUndo && model.CanRedo,
                    "one undo removes only the new copy");
                break;
            case "boundary":
                Down(205,141);
                Drag(-100,-40);
                Verify(Shifted(model.Preview[1],-130,-107),"outside cursor clips to selection before whole-stroke limits");
                pointer.Capture(null);
                Verify(!model.Active && model.Marks==original && model.Preview==original && !model.CanUndo,
                    "lost capture rolls back preview without history");
                Down(205,141);
                Drag(850,500);
                Up(850,500);
                Verify(pointer.Captured==null && Shifted(model.Marks[1],339,242) &&
                    model.InRegion(box)[1].Points[1]==new MarkPoint(611,349),
                    "release outside clamps last source pixel, preserving span and clipped control point");
                break;
        }
    }
}
#endif
