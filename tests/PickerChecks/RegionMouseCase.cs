using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckClassicLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        void Check(bool value,string name) => ClassicDesktopCheck.Check(value,"F01-23 "+name);
        var data = Portable.Data;
        var path = Path.Combine(data,"settings.xml");
        var legacy = "<Preferences><CaptureTextButtons>true</CaptureTextButtons><CaptureCursor>true</CaptureCursor>" +
            "<CaptureToolbarLayout>actionPin,ink-pen:menu,actionAsk:hide</CaptureToolbarLayout></Preferences>";
        File.WriteAllText(path,legacy);
        var stored = RegionToolbarSettings.Read(data);
        using var sample = new RenderTargetBitmap(new PixelSize(900,520),new Vector(96,96));
        var selected = new PixelRect(51,89,713,219);
        var p = new RegionPicker(sample,_=>throw new IOException("editing layout dispatched output")) {
            Focusable=true, picked=_=>{},regionAction=_=>{},primary=RegionAction.Copy,toolbar=stored,recalled=selected
        };
        var owner = new Window { Content=p.Surface(), Width=900,Height=520,WindowDecorations=WindowDecorations.None };
        owner.Show();
        static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        MenuItem Item(string label) => p.moreMenu!.ItemsSource!.OfType<MenuItem>().Single(m=>m.Header as string==label);
        void Choose(string label) => Item(label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        async Task<Window> Customize()
        {
            Choose("自定义工具栏…");
            await Task.Delay(230);
            return app.Windows.Single(w=>w.Title=="自定义截图工具栏" && w.IsVisible);
        }
        static ListBox List(Window dialog) => dialog.GetVisualDescendants().OfType<ListBox>().Single(b=>b.Name=="actions");
        static Button ButtonFor(Window dialog,string text) =>
            dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==text);
        async Task Accept(Window dialog,string label="确定")
        {
            Click(ButtonFor(dialog,label));
            await Task.Delay(100);
            if (dialog.IsVisible) throw new IOException("layout did not close");
        }
        try
        {
            await Task.Delay(100);
            Check(p.toolbar.TextButtons && p.toolbar.IncludeCursor && p.toolbar.Items[0].Action==RegionAction.Pin &&
                p.toolbar.Items[1].Place==RegionButtonPlace.More && p.toolbar.Items[2].Place==RegionButtonPlace.Hidden,
                "legacy layout and mouse flag on first open");
            Choose("图标模式");
            Check(!p.toolbar.TextButtons && RegionToolbarSettings.Read(data).IncludeCursor,"icon mode keeps cursor");
            Choose("文本按钮模式");
            var edit = await Customize();
            var list = List(edit);
            var placement = edit.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Name=="placement");
            await ClassicDesktopCheck.Snap(edit,"layout");
            Check(list.ItemCount==19 && list.SelectedIndex==0 && !ButtonFor(edit,"上移").IsEnabled &&
                Math.Abs(list.Bounds.Width-305)<1 && Math.Abs(edit.ClientSize.Width-540)<1 &&
                Math.Abs(edit.ClientSize.Height-414)<1,"classic 19 actions in 540x414 editor");
            using var pointer = new Pointer(475,PointerType.Mouse,true);
            // Avalonia 12 interprets pointer coordinates in the presentation root.
            // On Wayland the decorated client Window can start below that root.
            var root = list.GetPresentationSource()?.RootVisual ?? throw new IOException("No layout editor root");
            var first = (ListBoxItem)list.Items[0]!;
            var fourth = (ListBoxItem)list.Items[3]!;
            var a = first.TranslatePoint(new Point(63,14),root)!.Value;
            var b = fourth.TranslatePoint(new Point(71,16),root)!.Value;
            first.RaiseEvent(new PointerPressedEventArgs(first,pointer,root,a,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
            var captured = pointer.Captured?.GetType().Name;
            var move = new PointerEventArgs(PointerMovedEvent,list,pointer,root,b,2,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0);
            var hit = move.GetPosition(fourth);
            list.RaiseEvent(move);
            int whileHeld = list.SelectedIndex;
            list.RaiseEvent(new PointerReleasedEventArgs(list,pointer,root,b,3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            Check(whileHeld==3 && list.SelectedIndex==3 && placement.SelectedIndex==0,
                $"drag first row to fourth before release (held {whileHeld}, index {list.SelectedIndex}, mode {placement.SelectedIndex}, {a} to {b}, fourth hit {hit}, row {first.Bounds.Height}, captured {captured})");
            Click(ButtonFor(edit,"上移"));
            Check(list.SelectedIndex==2,"up follows selected action");
            Click(ButtonFor(edit,"下移"));
            placement.SelectedIndex=2;
            await Accept(edit);
            var after=RegionToolbarSettings.Read(data);
            Check(after.TextButtons && after.IncludeCursor && after.Items[3].Action==RegionAction.Pin &&
                after.Items[3].Place==RegionButtonPlace.Hidden && p.recalled==selected &&
                !p.toolButtons.ContainsKey(RegionAction.Pin),"save order and visibility without closing selection");
            edit = await Customize();
            list=List(edit);
            placement=edit.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Name=="placement");
            list.SelectedIndex=3;
            Check(placement.SelectedIndex==2,"reopened state");
            Click(ButtonFor(edit,"恢复默认"));
            await Accept(edit,"取消");
            Check(RegionToolbarSettings.Read(data).Encode()==after.Encode(),"cancel discards changes");
            p.ApplyToolbar(after with { Items=after.Items.Select(i=>i with {Place=RegionButtonPlace.Hidden}).ToArray() });
            Check(p.moreButton!=null && p.toolButtons.Count==0 && p.Child?.IsVisible==true,"all hidden still has more");
            edit=await Customize();
            Click(ButtonFor(edit,"恢复默认"));
            await Accept(edit);
            var restored=RegionToolbarSettings.Read(data);
            Check(restored.Items.SequenceEqual(RegionToolbarSettings.Defaults.Items) && restored.IncludeCursor &&
                restored.TextButtons && p.recalled==selected && File.ReadAllText(path)==legacy,
                "reset affects layout only and does not touch imported preferences");
        }
        finally { owner.Close(); }
    }

    internal static async Task CheckSelectionBorder(IClassicDesktopStyleApplicationLifetime app)
    {
        void Check(bool ok,string text) => ClassicDesktopCheck.Check(ok,text);
        var size = new PixelSize(640,360);
        using var page = new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        page.Erase(SKColors.White);
        using var bytes = page.Encode(SKEncodedImageFormat.Png,100);
        using var source = new Bitmap(bytes.AsStream());
        var box = new PixelRect(68,72,464,184);
        var p = new RegionPicker(source,_=>throw new IOException("unexpected delivery")) { Focusable=true,
            regionAction=_=>{}, mode=CaptureShapeMode.Ellipse,shape=new(CaptureShapeMode.Ellipse,box.Size,[]),recalled=box,origin=new(-640,40) };
        var owner=new Window { Width=size.Width,Height=size.Height,Content=p.Surface(),WindowDecorations=WindowDecorations.None };
        owner.Show();
        try
        {
            foreach(bool dark in new[]{false,true})
            {
                owner.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
                await Task.Delay(140);
                int scale = dark ? 2 : 1;
                using var shot=new RenderTargetBitmap(new PixelSize(size.Width*scale,size.Height*scale),new Vector(96*scale,96*scale));
                shot.Render(owner);
                var file=Path.Combine(ClassicDesktopCheck.Root,dark?"dark.png":"light.png");
                shot.Save(file,new PngBitmapEncoderOptions());
                using var image=SKBitmap.Decode(file);
                SKColor At(int x,int y) => image.GetPixel(x*scale,y*scale);
                bool Near(SKColor got,SKColor expected) =>
                    Math.Abs(got.Red-expected.Red)+Math.Abs(got.Green-expected.Green)+Math.Abs(got.Blue-expected.Blue)<12;
                var accent=dark?new SKColor(124,238,192):new SKColor(20,104,79);
                var grip=dark?new SKColor(239,250,242):new SKColor(21,47,42);
                Check(At(300,152)==SKColors.White && At(73,77)==At(32,144) && At(32,144)!=SKColors.White,
                    $"F01-07 {scale}x oval clips to visible pixels while corners remain shaded");
                Check(Near(At(104,72),accent),$"F01-07 {scale}x rectangular frame crosses masked corner {At(104,72)}");
                var handles=from x in new[]{68,300,532} from y in new[]{72,164,256} where x!=300 || y!=164 select At(x,y);
                Check(handles.All(c=>Near(c,grip)),$"F01-07 {scale}x eight handles against each theme");
                Check(At(112,58)!=At(32,144),$"F01-07 {scale}x badge occupies row above selection");
            }
            var settings=RegionToolbarSettings.Defaults;
            var opened=SaveWindow.ShowToolbarSettings(owner,initial:settings);
            await Task.Delay(160);
            var dialog=app.Windows.Single(w=>w.Title=="自定义截图工具栏");
            var list=dialog.GetVisualDescendants().OfType<ListBox>().Single(l=>l.Name=="actions");
            list.SelectedIndex=5;
            await ClassicDesktopCheck.Snap(dialog,"custom-order");
            var selected=(ListBoxItem)list.Items[5]!;
            Check(selected.GetVisualDescendants().OfType<Border>().Any(b=>b.IsVisible && b.Background is Avalonia.Media.ISolidColorBrush),
                "F01-23 active row has themed fill");
            dialog.Close(false);
            await opened;
        }
        finally { owner.Close(); }
    }

    internal static async Task CheckMouseRoutes(bool snapCenterOnly=false)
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
            if (snapCenterOnly)
            {
                p.targets = new SnapTargets([new SnapBox(-1,screen),new SnapBox(0,target)],screen,screen.Size,true);
                var last = new PixelPoint(target.Right-1,target.Bottom-1);
                var at = Pt(last.X-1,last.Y);
                p.RaiseEvent(new PointerEventArgs(PointerMovedEvent,p,pointer,host,at,0,
                    new PointerPointProperties(0,PointerUpdateKind.Other),0));
                p.NudgeCursor(Key.D);
                Check(p.SamplePoint(p.ContentRect(),screen.Size)==last && p.hover==target,
                    $"F01-14 last pixel {last} stays inside hovered control {p.hover}");
                Down(at);
                Up(at);
                Check(p.recalled==target && p.snapHit?.Point==last && p.snapHit?.Box==target,
                    $"F01-06 stationary click retains nudged control and source pixel {p.snapHit}");
                return;
            }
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
