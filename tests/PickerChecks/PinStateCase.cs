using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinState(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(ClassicDesktopCheck.Root),"env","data") || pins.Count!=0 || pinSessionStarted)
            throw new IOException("Fresh isolated pin-state profile required");
        string[] cases=["04","04-migration","09","10","10-file","13","14"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_PIN_STATE_CASES")?.Split(',',StringSplitOptions.TrimEntries) ?? cases;
        if (requested.Except(cases).Any()) throw new IOException("Unknown pin-state case");
        using var source=new SKBitmap(320,200,SKColorType.Bgra8888,SKAlphaType.Premul);
        source.Erase(new SKColor(60,110,170));
        source.SetPixel(0,0,SKColors.Red);
        source.SetPixel(319,199,SKColors.Green);
        var screen=Screens.Primary ?? Screens.All.First();
        var area=new PixelRect(screen.Bounds.X+90,screen.Bounds.Y+110,320,200);
        foreach (var id in requested.Distinct())
        {
            string folder=Directory.CreateDirectory(Path.Combine(ClassicDesktopCheck.Root,"pin-state-"+id)).FullName;
            try
            {
                var profile=PinSessionSettings.Load(folder) with { RestoreSession=false };
                if (id=="04-migration")
                {
                    File.WriteAllText(Path.Combine(folder,"settings.xml"),
                        "<Preferences><RestoreSession>true</RestoreSession><ConfirmPinClose>true</ConfirmPinClose>"+
                        "<DoubleClickPin>false</DoubleClickPin><PinOpacity>70</PinOpacity></Preferences>");
                    var legacy=PinSessionSettings.Load(folder);
                    Check(legacy==new PinSessionSettings(true,true,false,70),"F04-04 original XML preferences");
                    File.WriteAllText(Path.Combine(folder,ProfilePreferences.PinSessionFile),
                        """{"RestoreSession":false,"ConfirmPinClose":false}""");
                    profile=PinSessionSettings.Load(folder);
                    Check(profile==new PinSessionSettings(false,false,false,70),
                        "F04-04 preserve XML choices missing from earlier desktop session JSON");
                }
                if (id is "10" or "10-file" or "13") profile=profile with { PinOpacity=70 };
                ApplyPinSessionSettings(profile);
                if (id=="10-file")
                {
                    var path=Path.Combine(folder,"临时样本.txt");
                    File.WriteAllText(path,"FlyPin");
                    AddPin(new PinWindow(new[] {path},Report,_=>throw new IOException("No file action expected")));
                }
                else
                {
                    PinMark[] marks=id=="13" ? [new(PinTool.Cover,0xff00cc22,4,[new(30,30),new(56,62)])] : [];
                    PinSelection(source,area,marks,null);
                }
                if (id is "09" or "14")
                {
                    if (id=="09")
                    {
                        Check(pins[0].Opacity==1,"F04-09 fresh pin is fully opaque");
                        ApplyPinSessionSettings(profile with { PinOpacity=70 });
                    }
                    PinSelection(source,area.WithX(area.X+36),[],null);
                    PinSelection(source,area.WithX(area.X+72),[],null);
                    if (id=="14") pins[2].GroupVisible(false,2);
                }
                await Dispatcher.UIThread.InvokeAsync(()=>
                {
                    foreach (var window in pins.Where(w=>w.IsVisible)) window.UpdateLayout();
                },DispatcherPriority.Background);
                var pin=pins[0];
                if (!app.Windows.Contains(pin) || !pin.IsVisible) throw new IOException("No active fixture pin");
                void Apply(bool doubleClose,int opacity)
                {
                    var next=profile with { DoubleClickCloses=doubleClose,PinOpacity=opacity };
                    next.Store(folder);
                    var reread=PinSessionSettings.Load(folder);
                    Check(next==reread,$"F04-{id} explicit session values round trip {doubleClose}/{opacity}");
                    ApplyPinSessionSettings(reread);
                }
                pin.CheckStateInput(id,pins.ToArray(),Apply);
                if (id is "04" or "04-migration")
                {
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(!pin.IsVisible && !pins.Contains(pin),$"F04-{id} unlocked enabled double-click closes");
                }
            }
            finally
            {
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            }
        }
    }
}

internal sealed partial class PinWindow
{
    internal void CheckStateInput(string id,PinWindow[] group,Action<bool,int> apply)
    {
        var view=(Border)Content!;
        var body=view.Child!;
        using var pointer=new Pointer(618,PointerType.Mouse,true);
        void Verify(bool ok,string step)=>Check(ok,$"F04-{id} {step}");
        void KeyPress(Key key)=>RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=key });
        void Wheel(double ticks,KeyModifiers modifiers=0)=>body.RaiseEvent(
            new PointerWheelEventArgs(body,pointer,this,new Point(60,45),1,new(),modifiers,new Vector(0,ticks)));
        void Left(int count,KeyModifiers modifiers=0)=>body.RaiseEvent(
            new PointerPressedEventArgs(body,pointer,this,new Point(55,45),2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),modifiers,count));
        void Middle()=>body.RaiseEvent(new PointerReleasedEventArgs(body,pointer,this,new Point(60,45),3,
            new(0,PointerUpdateKind.MiddleButtonReleased),0,MouseButton.Middle));
        bool View(double size,double alpha)=>Math.Abs(zoom*RenderScaling-size)<1e-6 &&
            Math.Abs(normalOpacity-alpha)<1e-6 && Math.Abs(Opacity-alpha)<1e-6;
        switch (id)
        {
            case "04":
                KeyPress(Key.L);
                Left(2);
                Verify(IsVisible && lockItem.IsChecked && !close.IsEnabled,"lock blocks default double-click close");
                KeyPress(Key.L);
                Left(2);
                break;
            case "04-migration":
                Left(2);
                Verify(IsVisible && View(1,.7),"migrated double-click and opacity apply at creation");
                apply(true,100);
                Verify(IsVisible && View(1,1),"explicit modern choices override XML");
                apply(false,100);
                Left(2);
                Verify(IsVisible,"disabled preference protects existing pin");
                apply(true,100);
                Left(2);
                break;
            case "09":
                Verify(group.All(w=>w.ViewOpacity(.7)),"changed global default affects existing and two later pins");
                Wheel(-1,KeyModifiers.Control);
                Verify(View(1,.65) && group.Skip(1).All(w=>w.ViewOpacity(.7)),"Ctrl wheel adjusts one pin by five points");
                apply(false,70);
                Verify(View(1,.65),"unrelated preferences do not overwrite a local adjustment");
                Wheel(-25,KeyModifiers.Control);
                Verify(View(1,.1),"individual floor is ten percent");
                Wheel(25,KeyModifiers.Control);
                Verify(View(1,1),"individual ceiling is fully opaque");
                KeyPress(Key.D0);
                Verify(group.All(w=>w.ViewOpacity(.7)),"local reset uses the global default");
                apply(false,20);
                Verify(group.All(w=>w.ViewOpacity(.2)),"global lower bound applies to every pin");
                break;
            case "10":
                Wheel(-4);
                Wheel(-4,KeyModifiers.Control);
                Verify(View(.6,.5),"input fixture at sixty percent scale and half opacity");
                var before=(Width,Height,zoom,normalOpacity);
                Middle();
                Verify(View(1,1) && originalView!=null,"middle release shows original physical size at full opacity");
                Middle();
                Verify(before==(Width,Height,zoom,normalOpacity) && originalView==null,"second release restores exact prior size and opacity");
                KeyPress(Key.L);
                Middle();
                Verify(View(.6,.5) && originalView==null && !toggleView.IsEnabled,"lock also disables original view command");
                KeyPress(Key.L);
                Verify(toggleView.IsEnabled && effectsMenu!.Items.Contains(toggleView),"command re-enabled after unlocking");
                toggleView.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Verify(View(1,1),"image menu shares the original-view toggle");
                KeyPress(Key.D0);
                Verify(View(1,.7),"zero resets opacity but leaves scale untouched");
                Middle();
                Verify(View(.6,.5),"zero preserves the middle-button return point");
                Middle();
                Wheel(-1,KeyModifiers.Control);
                Middle();
                Middle();
                Verify(View(1,.95),"manual opacity gesture starts a fresh toggle pair");
                break;
            case "10-file":
                Wheel(-2,KeyModifiers.Control);
                var card=(Width,Height,zoom,Opacity);
                Middle();
                Verify(card==(Width,Height,zoom,Opacity) && originalView==null,"file card ignores middle release");
                Left(2,KeyModifiers.Shift);
                Verify(IsVisible,"Shift double-click does not close file cards");
                break;
            case "13":
                var marked=Png();
                Wheel(-2);
                KeyPress(Key.D1);
                KeyPress(Key.D6);
                KeyPress(Key.D7);
                KeyPress(Key.R);
                Wheel(-3,KeyModifiers.Control);
                Verify(effects is { Rotation:1,Inverse:true,Brightness:1,Crop:not null } && View(.8,.55),
                    "thumbnail, rotation, inverse, brightness and local opacity all active");
                KeyPress(Key.D0);
                Verify(effects==default && !cropMenu!.IsChecked && View(.8,.7) && SnapshotSize==new PixelSize(320,200) &&
                    marks.Length==1 && Png().SequenceEqual(marked),"zero resets processing and crop, keeps zoom and visible annotation");
                KeyPress(Key.D5);
                Wheel(-4,KeyModifiers.Control);
                KeyPress(Key.NumPad0);
                Verify(effects==default && View(.8,.7) && Png().SequenceEqual(marked),"numeric keypad zero uses identical reset");
                break;
            case "14":
                KeyPress(Key.L);
                var origin=Position;
                Left(1);
                body.RaiseEvent(new PointerEventArgs(PointerMovedEvent,body,pointer,this,new Point(100,77),4,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                body.RaiseEvent(new PointerReleasedEventArgs(body,pointer,this,new Point(100,77),5,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                KeyPress(Key.Escape);
                Verify(Position==origin && IsVisible && locked && pointer.Captured==null,"lock blocks drag and Escape");
                KeyPress(Key.V);
                Verify(solo.IsChecked && IsVisible && !group[1].IsVisible && !group[1].GroupHidden &&
                    !group[2].IsVisible && group[2].GroupHidden,"solo on a locked image does not modify group visibility");
                KeyPress(Key.V);
                Verify(!solo.IsChecked && group[1].IsVisible && !group[2].IsVisible && locked,"solo restores only previous visible peer");
                group[1].GroupVisible(false,1);
                KeyPress(Key.V);
                Verify(solo.IsChecked && IsVisible,"sole visible pin can still enter solo mode");
                KeyPress(Key.V);
                Verify(!solo.IsChecked && group.Skip(1).All(p=>p.GroupHidden && !p.IsVisible),"leaving solo does not reveal hidden pins");
                break;
        }
    }

    private bool ViewOpacity(double expected)=>Math.Abs(Opacity-expected)<1e-6 && Math.Abs(normalOpacity-expected)<1e-6;
}
