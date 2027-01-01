#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Dedicated launcher only. Never attach the running application or use
    // native clipboard contents, physical input, OCR or a translation service.
    internal async Task VerifyPinInteraction(string output)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(output),"env","data") || pins.Count!=0)
            throw new IOException("Isolated pin detail output required");
        using var log = new StreamWriter(Path.Combine(output,"pin-detail.txt")) { AutoFlush=true };
        var errors = new List<Exception>();
        var only = Environment.GetEnvironmentVariable("FLYPIN_PIN_CASES")?.Split(',');
        var screen = Screens.Primary ?? Screens.All.First();
        var area = new PixelRect(screen.WorkingArea.X+140,screen.WorkingArea.Y+130,320,200);
        using var source = new SKBitmap(area.Width,area.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        source.Erase(new SKColor(60,110,170));
        source.SetPixel(0,0,SKColors.Transparent);
        source.SetPixel(40,45,new SKColor(200,80,40));
        source.SetPixel(70,55,new SKColor(255,255,255,128));
        foreach (var number in new[] {"03","06","07","07-rebase","08","11","12","15","17","18","23","23-dialog","24","29","38","38-default"})
        {
            if (only!=null && !only.Contains(number)) continue;
            if (number=="07-rebase" && (only==null || !OperatingSystem.IsLinux() || DesktopCapture.UsesPortal)) continue;
            void Check(bool pass,string label)
            {
                if (!pass) throw new IOException("F04-"+number+" "+label);
                log.WriteLine("PASS F04-"+number+" "+label);
            }
            try
            {
                if (number=="38-default")
                {
                    var defaults=PinSessionSettings.Load(Portable.Data);
                    Check(defaults.RestoreSession && defaults.DoubleClickCloses,
                        "clean profile restores pin sessions and double-click closes by default");
                    continue;
                }
                if (number=="29")
                {
                    string image = Path.Combine(output,"示例.png");
                    string text = Path.Combine(output,"示例.txt");
                    string folder = Directory.CreateDirectory(Path.Combine(output,"目录")).FullName;
                    File.WriteAllText(text,"text");
                    using (var encoded=source.Encode(SKEncodedImageFormat.Png,100))
                        File.WriteAllBytes(image,encoded.ToArray());
                    foreach (var (paths,hasImage,words,kind) in new (string[]?,bool,string?,string)[] {
                        ([image],true,"ignored","image"),([image,text],true,"ignored","files"),
                        ([folder],false,"ignored","files"),([text],false,"ignored","files"),
                        (null,true,"ignored","image"),(null,false,"清单\n第二行","text"),(null,false,"#147FC2","color") })
                    {
                        int count=pins.Count;
                        bool imageRead=false,textRead=false;
                        await PastePinContent(paths,()=>{
                            imageRead=true;
                            return Task.FromResult<Bitmap?>(hasImage ? CopyInkBase(source) : null);
                        },()=>{
                            textRead=true;
                            return Task.FromResult(words);
                        });
                        Check(pins.Count==count+1 && imageRead==(paths==null) && textRead==(paths==null && !hasImage)
                            && pins[^1].MatchesPinContent(kind,paths,words),kind+" "+(paths==null ? "payload" :
                                string.Join(",",paths.Select(Path.GetFileName))));
                    }
                    continue;
                }
                if (number=="03")
                {
                    SelectionDelivery? result = null;
                    var shape = new CaptureShape(CaptureShapeMode.Ellipse,area.Size,[]);
                    await UseSelection(source,area,new PixelRect(default(PixelPoint),area.Size),null,false,null,
                        shape:shape,nested:true,directAction:RegionAction.Pin,
                        marks:[new(PinTool.Arrow,0xffff0000,6,[new(20,100),new(240,100)])],deliver:s=>result=s);
                    using var delivery = result ?? throw new IOException("No irregular pin delivered");
                    await DeliverSelection(delivery);
                    Check(delivery.Original==null && delivery.Marks.Length==0,"ellipse delivered with flattened selection arrow");
                }
                else
                {
                    PinMark[] marks = number is "12" or "17" or "18" or "24"
                        ? [new(PinTool.Cover,0xff00cc22,4,[new(30,30),new(56,62)])] :
                        number=="23-dialog" ? [new(PinTool.Arrow,0xff00cc22,4,[new(35,40),new(200,40)])] : [];
                    PinSelection(source,area,marks,null);
                }
                var pin=pins.Single();
                await Task.Delay(80);
                pin.UpdateLayout();
                PinWindow? other=null;
                if (number=="15")
                {
                    PinSelection(source,area.WithX(area.X+80),[],null);
                    other=pins[^1];
                }
                await pin.CheckInteraction(number,Check,other,output);
            }
            catch (Exception error) { errors.Add(error); log.WriteLine("FAIL F04-"+number+" "+error); }
            finally
            {
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            }
        }
        if (errors.Count!=0) throw new AggregateException(errors);
    }
}

internal sealed partial class PinWindow
{
    internal bool MatchesPinContent(string kind,string[]? files,string? text)
    {
        if (kind=="files") return paths!=null && paths.SequenceEqual(files!);
        if (kind!="image") return original==text && PinColor.TryParse(original!,out _)==(kind=="color");
        if (bitmap==null) return false;
        using var pixels=SKBitmap.Decode(Png());
        return pixels.GetPixel(0,0).Alpha==0 && pixels.GetPixel(70,55).Alpha==128;
    }

    internal async Task CheckInteraction(string number,Action<bool,string> check,PinWindow? other,string output)
    {
        var view=(Border)Content!;
        var host=(Grid)view.Child!;
        using var pointer=new Pointer(101,PointerType.Mouse,true);
        void Press(Key key,KeyModifiers keys=0) =>
            RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=keys });
        void Scroll(double steps,KeyModifiers keys=0) =>
            view.RaiseEvent(new PointerWheelEventArgs(view,pointer,this,new Point(90,60),1,new(),keys,new Vector(0,steps)));
        void DragFrom(Point a,Point b,KeyModifiers keys=0,bool right=false,int clicks=1)
        {
            var actions=right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton;
            var down=new PointerPointProperties(actions,right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
            var up=new PointerPointProperties(0,right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased);
            var first=host.TranslatePoint(a,this)!.Value;
            var last=host.TranslatePoint(b,this)!.Value;
            host.RaiseEvent(new PointerPressedEventArgs(host,pointer,this,first,1,down,keys,clicks));
            host.RaiseEvent(new PointerEventArgs(PointerMovedEvent,host,pointer,this,last,2,
                new PointerPointProperties(actions,PointerUpdateKind.Other),keys));
            host.RaiseEvent(new PointerReleasedEventArgs(host,pointer,this,last,3,up,keys,right ? MouseButton.Right : MouseButton.Left));
        }
        static void Select(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        MenuItem Menu(string name) => view.ContextMenu!.Items.OfType<MenuItem>().Single(m=>m.Header as string==name);
        static MenuItem Sub(MenuItem parent,string name) => parent.Items.OfType<MenuItem>().Single(m=>m.Header as string==name);
        bool Scale(double expected) => Math.Abs(zoom*RenderScaling-expected)<.0001;
        async Task LayoutReady() { await Task.Delay(70); UpdateLayout(); }
        Point At(double x,double y)
        {
            var r=PictureBounds();
            return new Point(r.X+r.Width*x/SnapshotSize.Width,r.Y+r.Height*y/SnapshotSize.Height);
        }
        switch (number)
        {
            case "03":
            {
                using var first=SKBitmap.Decode(Png(true));
                check(marks.Length==0 && first.GetPixel(120,100).Red>230 &&
                    new[]{first.GetPixel(0,0),first.GetPixel(319,0),first.GetPixel(319,199),first.GetPixel(0,199)}
                    .All(c=>c.Alpha==0),"arrow in base pixels and four transparent corners");
                Press(Key.Space);
                ChooseTool(PinTool.Cover);
                DragFrom(At(90,50),At(125,70));
                check(marks.Length==1 && marks[0].Tool==PinTool.Cover,"later pin mark remains editable");
                Press(Key.Z,KeyModifiers.Control);
                using var after=SKBitmap.Decode(Png());
                check(marks.Length==0 && first.Pixels.SequenceEqual(after.Pixels),"undo retains masked base and arrow");
                break;
            }
            case "06":
            {
                var start=picture!.PointToScreen(default);
                check(shadowEnabled && InsetPixels(RenderScaling)==(int)Math.Round(10*RenderScaling) &&
                    GlowTint(0,InsetPixels(RenderScaling)) is Avalonia.Media.ISolidColorBrush
                    { Color:{ R:0,G:117,B:81,A:220 } },"default 10 DIP jade glow");
                Press(Key.Y);
                await LayoutReady();
                check(!shadowEnabled && (DesktopCapture.UsesPortal || view.Margin.Left==0) &&
                    (DesktopCapture.UsesPortal || start==picture!.PointToScreen(default)),
                    $"Y removes glow without moving image ({start} -> {picture!.PointToScreen(default)}, {Position}, {shadowEnabled}, inset {InsetPixels(RenderScaling)}, dpi {RenderScaling})");
                Press(Key.Y);
                await LayoutReady();
                check(shadowEnabled && view.Margin.Left==10 && shadowItem.IsChecked &&
                    (DesktopCapture.UsesPortal || start==picture!.PointToScreen(default)),
                    $"Y restores glow and menu state ({start} -> {picture!.PointToScreen(default)})");
                break;
            }
            case "07-rebase":
            {
                check(RenderScaling==1 && shadowEnabled && InsetPixels(1)==10 && Scale(1),
                    "X11 1x pin with default 10px glow");
                var start=Position;
                async Task AtTarget(PixelPoint expected,string action)
                {
                    await LayoutReady();
                    for (int i=0; i<40 && Position!=expected; i++) await Task.Delay(15);
                    await LayoutReady();
                    check(Position==expected && !positionQueued && picture!.PointToScreen(default)==
                        new PixelPoint(expected.X+InsetPixels(1),expected.Y+InsetPixels(1)),
                        $"{action} at {Position}, expected {expected}, image {picture!.PointToScreen(default)}");
                }
                // The first key is still queued. Wheel position (90,60) is
                // (80,50) inside the image, so +10% shifts its origin (-8,-5).
                Press(Key.Right);
                Scroll(1);
                Press(Key.Down);
                await AtTarget(new PixelPoint(start.X-7,start.Y-4),"queued key, wheel, down");
                check(Scale(1.1),"wheel zoom retained");

                // The previous move has now reached X11. Removing the border
                // must keep the image fixed, even for an immediate next key.
                Press(Key.Y);
                Press(Key.Right);
                await AtTarget(new PixelPoint(start.X+4,start.Y+6),"glow off, right");

                // A pen supplies local coordinates rather than polling the
                // real X11 mouse. The top-left grip preserves the far corner.
                using var penPointer=new Pointer(102,PointerType.Pen,true);
                var down=new Point(1,1);
                var end=new Point(-31,-19);
                view.RaiseEvent(new PointerPressedEventArgs(view,penPointer,this,down,1,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                view.RaiseEvent(new PointerEventArgs(PointerMovedEvent,view,penPointer,this,end,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                view.RaiseEvent(new PointerReleasedEventArgs(view,penPointer,this,end,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                Press(Key.Up);
                await AtTarget(new PixelPoint(start.X-28,start.Y-15),"top-left grip, up");
                check(Scale(1.2),"grip zoom retained");
                break;
            }
            case "07":
            {
                var origin=Position;
                async Task AwaitMove(PixelPoint target)
                {
                    if (DesktopCapture.UsesPortal) return;
                    if (OperatingSystem.IsLinux())
                        check(requestedPosition==target,
                            $"X11 combined arrow input before dispatch ({requestedPosition}, expected {target})");
                    for (int i=0; i<40 && Position!=target; i++) await Task.Delay(15);
                }
                Press(Key.Right);
                Press(Key.Down);
                var stepped=new PixelPoint(origin.X+1,origin.Y+1);
                await AwaitMove(stepped);
                check(DesktopCapture.UsesPortal || Position==stepped,$"physical one pixel arrow steps ({origin} -> {Position}, expected {stepped})");
                Press(Key.Left);
                Press(Key.Up);
                await AwaitMove(origin);
                check(Position==origin && Edge(new Point(1,1),0)==(-1,-1),"position restored and top-left grip");
                var corner = At(319,199);
                var first=host.TranslatePoint(corner,this)!.Value;
                var last=first+new Point(32/RenderScaling,20/RenderScaling);
                view.RaiseEvent(new PointerPressedEventArgs(view,pointer,this,first,1,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                view.RaiseEvent(new PointerEventArgs(PointerMovedEvent,view,pointer,this,last,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                view.RaiseEvent(new PointerReleasedEventArgs(view,pointer,this,last,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                check(Scale(1.1),$"corner drag projects onto image diagonal ({zoom*RenderScaling}, dpi {RenderScaling})");
                Press(Key.L);
                var here=Position;
                Press(Key.Left);
                check(Edge(new Point(1,1),0)==default && Position==here,"locked grip and arrows");
                Press(Key.L);
                break;
            }
            case "08":
                Scroll(1);
                check(Scale(1.1),"wheel +10 percentage points");
                Scroll(-1,KeyModifiers.Alt);
                check(Scale(1.09),"Alt wheel -1 percentage point");
                Scroll(1,KeyModifiers.Alt);
                Scroll(-1);
                check(Scale(1),"coarse and fine wheel reversible");
                Scroll(-100);
                check(Scale(.1),"10 percent floor");
                Scroll(100);
                check(Scale(8),"800 percent ceiling");
                break;
            case "11":
            {
                var full=Png(true);
                DragFrom(At(60,50),At(200,140),right:true);
                await LayoutReady();
                var crop=CurrentArea();
                check(crop.Width==140 && crop.Height==90 && cropMenu!.IsChecked,"right drag crops and checks menu");
                DragFrom(At(40,30),At(60,40),KeyModifiers.Shift);
                check(CurrentArea().X==crop.X-20 && CurrentArea().Y==crop.Y-10,"Shift drag pans");
                Scroll(1,KeyModifiers.Shift);
                check(CurrentArea().Y==crop.Y-28 && Scale(1),"Shift wheel pans by one fifth of view");
                Press(Key.R);
                await LayoutReady();
                check(effects.Crop==null && Png().SequenceEqual(full),"R restores unmodified image");
                DragFrom(At(120,80),At(120,80),KeyModifiers.Shift,clicks:2);
                await LayoutReady();
                check(CurrentArea() is { Width:160,Height:100 } && IsVisible,"Shift double click opens 160 by 100 thumbnail");
                Press(Key.L);
                var current=Position;
                Press(Key.R);
                check(Position==current && effects.Crop==null,"locked thumbnail restores without moving");
                break;
            }
            case "12":
            {
                foreach (var key in new[]{Key.D0,Key.NumPad0})
                {
                    SKColor Mark(int x,int y)
                    {
                        using var pixels=SKBitmap.Decode(Png());
                        return pixels.GetPixel(x,y);
                    }
                    var green=new SKColor(0,204,34);
                    Press(key+1);
                    check(SnapshotSize==new PixelSize(200,320) && Mark(154,40)==green,key+" right rotation with mark");
                    Press(key+2);
                    check(Mark(40,45)==green && effects.Rotation==0,key+" left rotation");
                    Press(key+3);
                    check(Mark(279,45)==green,key+" horizontal flip");
                    Press(key+4);
                    check(Mark(279,154)==green,key+" vertical flip");
                    Press(key+5);
                    var gray=Mark(100,100);
                    check(gray.Red==gray.Green && gray.Red==gray.Blue && Math.Abs(gray.Red-102)<2 &&
                        Sub(Menu("图像处理"),"黑白").IsChecked,key+" greyscale");
                    Press(key+6);
                    check(Math.Abs(gray.Red+Mark(100,100).Red-255)<=1 &&
                        Sub(Menu("图像处理"),"反色").IsChecked,key+" inverse");
                    Press(key+7);
                    check(Math.Abs(Mark(100,100).Red+gray.Red-281)<=1,key+" brighten");
                    Press(key+8);
                    check(Math.Abs(Mark(100,100).Red+gray.Red-255)<=1,key+" darken");
                    Press(key);
                }
                break;
            }
            case "15":
            {
                if (other==null) throw new IOException("Second pin required");
                var position=Position;
                ChangeOpacity(.74);
                Select(Sub(Menu("更多操作"),"鼠标穿透"));
                exitHover?.Stop();
                other.ChangeOpacity(.35);
                other.PassThrough();
                other.exitHover?.Stop();
                check(!IsHitTestVisible && !other.IsHitTestVisible && Opacity==.5 && other.Opacity==.35,
                    "pass through opacity clipped to at most 50 percent");
                if (!DesktopCapture.UsesPortal)
                {
                    UpdateExitBar(Position+new PixelPoint(18,15));
                    var button=exitBar!.GetVisualDescendants().OfType<Button>().First(b=>b.Content as string=="退出鼠标穿透");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(IsHitTestVisible && Position==position && Opacity==.74 && !other.IsHitTestVisible && exitBar==null,
                        "edge button restores only this pin at previous opacity and position");
                    PassThrough();
                    exitHover?.Stop();
                }
                foreach (var pin in new[] { this,other }) pin.ExitPassThrough();
                check(IsHitTestVisible && other.IsHitTestVisible && Opacity==.74 && other.Opacity==.35,
                    "batch restore keeps each opacity");
                break;
            }
            case "17":
            case "18":
            {
                var copies = new List<byte[]>();
                var requests = new List<(byte[] Data,int? Language)>();
                byte[]? ocr=null;
                photo=new((_,png)=>{ copies.Add(png); return Task.CompletedTask; },
                    (_,png)=>ocr=png,(_,png,id)=>{ requests.Add((png,id)); return Task.CompletedTask; });
                Press(Key.D1);
                if (number=="17")
                {
                    Press(Key.C,KeyModifiers.Shift);
                    Press(Key.Q,KeyModifiers.Control);
                    var languages=Menu("翻译为").Items.OfType<MenuItem>().ToArray();
                    Select(languages[1]);
                    Press(Key.Q,KeyModifiers.Control);
                    check(ocr!=null && ocr.SequenceEqual(Png()),"Shift+C routes current view to recognition");
                    check(requests.Count==3 && requests[0].Language==null && requests[1].Language==1 &&
                        requests[2].Language==null && requests.All(r=>r.Data.SequenceEqual(ocr!)),
                        "Ctrl+Q default, once-only language, default again");
                }
                else
                {
                    Press(Key.C,KeyModifiers.Control);
                    Select(Sub(Menu("图像处理"),"复制原图"));
                    check(copies.Count==2,"current and original image commands");
                    using var shown=SKBitmap.Decode(copies[0]);
                    using var untouched=SKBitmap.Decode(copies[1]);
                    check(shown.Width==200 && shown.GetPixel(154,40)==new SKColor(0,204,34) &&
                        shown.GetPixel(199,0).Alpha==0,"view copy includes transformed mark and alpha");
                    check(untouched.Width==320 && untouched.GetPixel(40,45)==new SKColor(200,80,40) &&
                        untouched.GetPixel(70,55).Alpha==128,"original is unmarked, preserves semitransparent pixels");
                    File.WriteAllBytes(Path.Combine(output,"copy-view.png"),copies[0]);
                    File.WriteAllBytes(Path.Combine(output,"copy-original.png"),copies[1]);
                }
                break;
            }
            case "23":
            {
                Press(Key.Space);
                await LayoutReady();
                var controls=palette!.Child!.GetVisualDescendants().OfType<Control>().ToArray();
                ComboBox Choice(string title) => controls.OfType<ComboBox>().Single(c=>c.Name==title);
                NumericUpDown SizeField(string title) => controls.OfType<NumericUpDown>()
                    .Single(c=>AutomationProperties.GetName(c)==title);
                ClickPinTool(PinTool.Arrow);
                SizeField("线宽").Value=17;
                Choice("箭头样式").SelectedIndex=2;
                ClickPinTool(PinTool.Pen);
                SizeField("线宽").Value=11;
                ClickPinTool(PinTool.Arrow);
                check(thickness==17 && arrowStyle==2 && SizeField("线宽").Value==17,"custom arrow style survives pen switch");
                DragFrom(At(45,45),At(170,45));
                ClickPinTool(PinTool.Select);
                DragFrom(At(105,45),At(105,45));
                SizeField("线宽").Value=13;
                check(marks.Single().Width==13 && marks.Single().ArrowStyle==2,"selected arrow accepts non-preset width");
                Press(Key.Z,KeyModifiers.Control);
                check(marks.Single().Width==17,"undo one style change");
                Press(Key.N);
                Choice("编号").SelectedIndex=1;
                Choice("外形").SelectedIndex=2;
                SizeField("大小").Value=23;
                DragFrom(At(115,115),At(115,115));
                check(marks[^1].Label is { Text:"A",Size:23,Shape:2 },"number sequence, square shape and size");
                Press(Key.W);
                SizeField("不透明度 %").Value=37;
                check(NewLabel("test",0).Opacity==37,"watermark exact 37 percent");
                break;
            }
            case "23-dialog":
            {
                Press(Key.Space);
                await LayoutReady();
                DragFrom(At(105,40),At(105,40));
                var actions=palette!.Child!.GetVisualDescendants().OfType<Button>().ToArray();
                void Open(string name) => actions.Single(b=>AutomationProperties.GetName(b)==name)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Open("样式");
                await LayoutReady();
                var style=OwnedWindows.SingleOrDefault(w=>w.Title=="编辑标注") ??
                    throw new IOException($"Style dialog missing. Selection {activeMark} {tool} {Editing}, owned {string.Join(",", OwnedWindows.Select(w=>w.Title))}, host {SessionOwner?.Message.Text}");
                var fields=style.GetVisualDescendants().OfType<TextBox>().ToArray();
                fields.Single(t=>t.Name=="markWidth").Text="21";
                fields.Single(t=>t.Name=="markColor").Text="#D8A432";
                style.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="applyMarkStyle")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await LayoutReady();
                check(marks[0] is { Width:21,Color:0xffd8a432 } && activeMark==0 && thickness==21,
                    "style dialog atomically applies width and color to selected mark");
                Open("自定义颜色");
                await LayoutReady();
                var color=OwnedWindows.Single(w=>w.Title=="自定义颜色");
                color.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="pinColor").Text="#5837AE";
                color.GetVisualDescendants().OfType<Button>().Single(b=>b.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await LayoutReady();
                check(marks[0] is { Width:21,Color:0xff5837ae },"custom RGB field preserves width");
                Press(Key.Z,KeyModifiers.Control);
                Press(Key.Z,KeyModifiers.Control);
                check(marks[0] is { Width:4,Color:0xff00cc22 },"two edits undo in two steps");
                break;
            }
            case "24":
            {
                Press(Key.Space);
                await LayoutReady();
                var before=marks.Single();
                DragFrom(At(40,45),At(115,72),KeyModifiers.Alt|KeyModifiers.Shift);
                check(marks.Length==2 && marks[0]==before && marks[1].Points[0]==new MarkPoint(105,30),
                    "Alt+Shift creates horizontal duplicate");
                Press(Key.Z,KeyModifiers.Control);
                check(marks.Single()==before,"undo removes only copy");
                DragFrom(At(40,45),At(55,280),KeyModifiers.Alt|KeyModifiers.Shift);
                check(marks.Length==2 && marks[0]==before && marks[1].Points[0].X==30 &&
                    marks[1].Points[^1].Y<=200 && marks[1].Points[^1].Y>150,"out-of-bounds vertical copy remains inside");
                break;
            }
            case "38":
            {
                check(!persisted && !ephemeral,"isolated fixture begins without session management");
                ConfigureSession(true);
                check(automatic && persisted && temporary.IsVisible && File.Exists(FileName(".png")),"session auto store");
                Select(temporary);
                ConfigureSession(false);
                ConfigureSession(true);
                check(ephemeral && !persisted && !temporary.IsVisible,"temporary opt-out survives global switch");
                Select(keep);
                ConfigureSession(false);
                check(!ephemeral && persisted && !automatic && File.Exists(FileName(".json")),"explicit individual retention");
                PinOutput? target=null;
                ExportPin=(_,kind)=>target=kind;
                Press(Key.S,KeyModifiers.Control);
                check(target==PinOutput.View && persisted && !automatic,"Ctrl+S exports without changing retention");
                break;
            }
        }
    }
}
#endif
