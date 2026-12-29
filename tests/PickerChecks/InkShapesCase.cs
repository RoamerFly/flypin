using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed class ShapePointer(Control canvas, Func<MarkPoint,Point> position) : IDisposable
{
    private readonly Pointer pointer = new(791, PointerType.Mouse, true);
    private readonly Visual root = canvas.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached canvas");
    private Point At(int x,int y) => canvas.TranslatePoint(position(new(x+.2f,y+.2f)),root)!.Value;
    internal void Start(int x,int y,int right,int bottom)
    {
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas,pointer,root,At(x,y),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,canvas,pointer,root,At(right,bottom),2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
    }
    internal void End(int x,int y) => canvas.RaiseEvent(new PointerReleasedEventArgs(canvas,pointer,root,
        At(x,y),3,new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
    internal void Click(int x,int y) { Start(x,y,x,y); End(x,y); }
    public void Dispose() => ((IDisposable)pointer).Dispose();
}

public partial class SaveWindow
{
    private static void CheckShapeDefaults()
    {
        var initial=DesktopTheme.Appearance;
        var settings=Path.Combine(Root,"shape-preferences");
        Directory.CreateDirectory(settings);
        try
        {
            var blank=ClassicAppearance.Read(settings);
            var low=new ClassicAppearance(InkArgb:unchecked((int)0xff097342),ArrowWidth:1,
                BoxWidth:1,PenWidth:1,MosaicSize:2,TextPixels:8);
            var high=new ClassicAppearance(InkArgb:unchecked((int)0xff384fda),ArrowWidth:48,
                BoxWidth:48,PenWidth:128,MosaicSize:128,TextPixels:96);
            foreach(var tool in new[]{PinTool.Arrow,PinTool.Box,PinTool.Ellipse,PinTool.Pen,PinTool.Mosaic,PinTool.Text})
            {
                DesktopTheme.Appearance=blank;
                var model=new RegionInk(new(320,210)) { Tool=tool };
                PinMark? first=null;
                foreach(var value in new[]{blank,low,high})
                {
                    if (value!=blank)
                    {
                        File.WriteAllBytes(Path.Combine(settings,ClassicAppearance.FileName),
                            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value));
                        DesktopTheme.Appearance=ClassicAppearance.Read(settings);
                    }
                    bool created=tool==PinTool.Text ? model.AddText(new(10,10),"A") :
                        model.Begin(new(20,20)) && model.End(new(190,160));
                    int width=tool switch {
                        PinTool.Pen=>value.PenWidth, PinTool.Mosaic=>value.MosaicSize,
                        PinTool.Arrow=>value.ArrowWidth, _=>value.BoxWidth };
                    first??=model.Marks.First();
                    var mark=model.Marks.Last();
                    Check(created && mark.Width==width && mark.Color==unchecked((uint)value.InkArgb) &&
                        (tool!=PinTool.Text || mark.Label!.EffectiveSize==value.TextPixels) &&
                        ReferenceEquals(first,model.Marks[0]) && first.Color==0xffd84a2f,
                        $"F02-04 {tool} existing layer stays unchanged, new stroke width {width} / size {value.TextPixels}");
                }
            }
            foreach(var bad in new[]{low with {ArrowWidth=0},low with {BoxWidth=0},low with {PenWidth=0},
                low with {MosaicSize=1},low with {TextPixels=7.999f},high with {ArrowWidth=49},
                high with {BoxWidth=49},high with {PenWidth=129},high with {MosaicSize=129},high with {TextPixels=96.001f}})
            {
                try { bad.Validate(); throw new IOException("Accepted out-of-range style"); }
                catch (InvalidDataException) { }
            }
            Check(true,"F02-04 old lower and upper limits enforced for all five settings");
        }
        finally { DesktopTheme.Appearance=initial; }
    }

    internal async Task CheckInkShapes(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate ||
            tray!=null || IsVisible) throw new IOException("Requires isolated profile");
        string[] all=["box","ellipse","arrow","board","prefs"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_INK_SHAPES")?.Split(',') ?? all;
        if (cases.Length==0 || cases.Except(all.Append("ellipse-crop")).Any()) throw new IOException("Unknown shape case");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=limit.Token;
        using var frame=new SKBitmap(320,210,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        foreach(var name in cases)
        {
            if (name=="prefs") { CheckShapeDefaults(); continue; }
            if (name!="board") { await RegionPicker.CheckShape(app,frame,name,token); continue; }
            SetSource(frame.Copy());
            Show();
            try
            {
                await InkUndoCase.Until(()=>preview!=null && PreviewArea.Bounds.Width>100,"board preview",token);
                using var mouse=new ShapePointer(PreviewArea,BoardPosition);
                int y=36;
                foreach (var tool in new[] { PinTool.Box,PinTool.Ellipse,PinTool.Arrow })
                {
                    boardButtons[tool].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    int last=tool==PinTool.Arrow ? y : y+36;
                    mouse.Start(240,last,80,y);
                    Check(board?.ShapeGuide?.Tool==tool && shapeOverlay!=null && gesture==null &&
                        source!.GetPixel(160,y)==SKColors.White,"board "+tool+" guide does not touch the source");
                    mouse.End(80,y);
                    await InkUndoCase.Until(()=>!editingInk && preview!=null && pendingPreview.IsCompleted,"commit "+tool,token);
                    Check(shapeOverlay==null && editorMarks[^1].Tool==tool && source!.GetPixel(160,y)==new SKColor(0xffd84a2f),
                        "board "+tool+" reverse drag commits configured colour");
                    y+=52;
                }
                await Snap(this,"shape-board");
            }
            finally { Hide(); }
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckShape(IClassicDesktopStyleApplicationLifetime app,SKBitmap frame,
        string name,CancellationToken token)
    {
        PinMark[]? delivered=null;
        var bounds=new PixelRect(0,0,frame.Width,frame.Height);
        var previous=app.Windows.ToHashSet();
        var result=Select(frame,new PixelRect(0,0,960,630),initial:bounds,action:_=>{},
            annotated:m=>delivered=m,revoked:token);
        Window? Selector()=>app.Windows.SingleOrDefault(w=>!previous.Contains(w) && w.IsVisible && w.Title=="选择截图区域");
        await InkUndoCase.Until(()=>Selector()!=null,"no shape selector",token);
        var host=Selector()!;
        try
        {
            RegionPicker? Current()=>host.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
            await InkUndoCase.Until(()=>Current()?.Bounds.Width>100,"no shape surface",token);
            var picker=Current()!;
            // Weston configures fullscreen after the first 640x480 layout.
            // The picker may reflow again while a snapshot or style window is
            // open. Map each event and each probe in the current content rect.
            var initialSize=host.ClientSize;
            if (DesktopCapture.UsesPortal)
            {
                // A Wayland presentation root can wrap the actual Window.
                // Check the native fullscreen layout, then the owning TopLevel.
                string Layout()=>$"{name} size={initialSize}->{host.ClientSize}, picker={picker.Bounds}, "+
                    $"content={picker.ContentRect()}, scale={host.RenderScaling}, state={host.WindowState}, "+
                    $"root={picker.GetPresentationSource()?.RootVisual?.GetType().Name}, "+
                    $"owner={TopLevel.GetTopLevel(picker)==host}, visible={host.IsVisible}, "+
                    $"screens={string.Join("/",host.Screens.All.Select(s=>s.Bounds))}";
                try
                {
                    await InkUndoCase.Until(()=>host.WindowState==WindowState.FullScreen &&
                        picker.Bounds.Size==host.ClientSize && host.Screens.All.Any(screen=>
                            Math.Abs(screen.Bounds.Width-host.ClientSize.Width*host.RenderScaling)<=1 &&
                            Math.Abs(screen.Bounds.Height-host.ClientSize.Height*host.RenderScaling)<=1),
                        "fullscreen picker not mapped",token);
                }
                catch (IOException error) { throw new IOException(error.Message+" / "+Layout(),error); }
                Check(host.IsVisible && TopLevel.GetTopLevel(picker)==host && picker.GetPresentationSource()!=null,Layout());
            }
            host.UpdateLayout();
            Point Map(MarkPoint p)
            {
                var area=picker.ContentRect();
                return new Point(area.X+area.Width*p.X/frame.Width,area.Y+area.Height*p.Y/frame.Height);
            }
            using var mouse=new ShapePointer(picker,Map);
            void Tool(RegionAction action)=>picker.toolButtons[action].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Menu(string caption)
            {
                var entry=picker.InkChoices().OfType<MenuItem>().Single(m=>m.Header as string==caption);
                if (!entry.IsEnabled) throw new IOException("Inactive "+caption);
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            void Choose()
            {
                if (name=="ellipse") Menu("椭圆");
                else Tool(name=="arrow"?RegionAction.Arrow:RegionAction.Box);
            }
            Choose();
            var ink=picker.ink ?? throw new IOException("Missing ink");
            static SKBitmap Clear(PixelSize size)
            {
                var page=new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
                page.Erase(SKColors.Transparent);
                return page;
            }
            using var canvas=Clear(bounds.Size);
            SKBitmap Preview()
            {
                using var stream=new MemoryStream();
                picker.RenderInk(bounds,ink.Marks).Save(stream,new PngBitmapEncoderOptions());
                return SKBitmap.Decode(stream.ToArray());
            }
            void Guide(int x,int y)
            {
                var guide=ink.ShapeGuide;
                Check(guide!=null && ink.Marks.Length==0,name+" drag leaves committed layers untouched");
                // Capture between synthetic move and release in the very same
                // dispatcher turn. Snap() waits 190ms and allows a compositor
                // pointer-enter/move from a different pointer to move the tip.
                host.UpdateLayout();
                var path=Path.Combine(Root,name+"-guide.png");
                using var rendered=new RenderTargetBitmap(new PixelSize((int)host.ClientSize.Width,
                    (int)host.ClientSize.Height),new Vector(96,96));
                rendered.Render(host);
                rendered.Save(path,new PngBitmapEncoderOptions());
                using var image=SKBitmap.Decode(path);
                var mid=picker.TranslatePoint(Map(new(x,y)),host)!.Value;
                bool found=false;
                for (int j=(int)mid.Y-4;j<=(int)mid.Y+4;j++)
                for (int i=(int)mid.X-4;i<=(int)mid.X+4;i++)
                {
                    var px=image.GetPixel(i,j);
                    if (px.Red<70 && px.Green is >100 and <180 && Math.Abs(px.Green-px.Blue)<12) found=true;
                }
                bool geometry=name!="arrow" || (guide!.Tool==PinTool.Arrow &&
                    guide.Points[0]==new MarkPoint(56,56) && guide.Points[^1]==new MarkPoint(136,56));
                Check(found && geometry,$"{name} 1.0.1 teal guide at {mid}, center={image.GetPixel((int)mid.X,(int)mid.Y)}, "+
                    $"draft={guide!.Tool} {guide.Points[0]}..{guide.Points[^1]}, cursor={picker.cursor}, "+
                    $"selection={picker.recalled}, content={picker.ContentRect()}, size={initialSize}->{host.ClientSize}, "+
                    $"state={host.WindowState}, scale={host.RenderScaling}, snapshot={image.Width}x{image.Height}");
            }
            if (name=="arrow")
            {
                // Windows 1.0.1 Review.cs DrawMarkPreview with SmoothingMode.AntiAlias,
                // Pen.Width=8, y=56 and x=56..136, measured in an in-memory GDI+ bitmap.
                // At alpha >=128, solid x=56..135, open x=56..146, double x=57..135.
                // For 56..61 solid remains x=48..60, double x=48..69. Allow 1px for AA.
                async Task Style(int index)
                {
                    Menu("编辑选中样式");
                    Window? Dialog()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="编辑标注");
                    await InkUndoCase.Until(()=>Dialog()!=null,"style dialog",token);
                    var dialog=Dialog()!;
                    dialog.UpdateLayout();
                    T Field<T>(string id) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==id);
                    var styles=Field<ComboBox>("markArrow");
                    Check(styles.ItemsSource!.Cast<string>().SequenceEqual(["实心箭头","线形箭头","双向箭头"]) &&
                        Field<TextBox>("markWidth").Text=="8" && styles.SelectedIndex==ink.Marks[ink.Selected].ArrowStyle,
                        "F02-06 style selection "+index);
                    styles.SelectedIndex=index;
                    if (index==1) await Snap(dialog,"arrow-style");
                    Field<Button>("applyMarkStyle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await InkUndoCase.Until(()=>!dialog.IsVisible && ink.Marks[ink.Selected].ArrowStyle==index,"style apply",token);
                }
                mouse.Start(56,56,136,56);
                Guide(90,56);
                mouse.End(136,56);
                mouse.Start(61,110,56,110);
                mouse.End(56,110);
                mouse.Start(255,150,165,150);
                mouse.End(165,150);
                Check(ink.Marks.Length==3 && ink.Marks.All(m=>m is { Tool:PinTool.Arrow,Width:8 }),
                    "F02-06 long, short and reverse strokes");
                Menu("选择标注");
                foreach (int style in new[]{0,1,2})
                {
                    if (style!=0)
                        foreach (var (x,y) in new[]{(95,56),(59,110),(219,150)})
                        {
                            mouse.Click(x,y);
                            await Style(style);
                        }
                    using var visible=Preview();
                    using var pixels=RenderSelection(canvas,ink.Marks);
                    bool Ink(int x,int y)=>pixels.GetPixel(x,y).Alpha>=128;
                    void Extents(int row,int first,int last)
                    {
                        var rowInk=Enumerable.Range(0,320).Where(x=>Enumerable.Range(row-18,37).Any(y=>Ink(x,y))).ToArray();
                        Check(rowInk.Length>0 && Math.Abs(rowInk[0]-first)<=1 && Math.Abs(rowInk[^1]-last)<=1 &&
                            Enumerable.Range(0,320).All(x=>visible.GetPixel(x,row).Alpha==pixels.GetPixel(x,row).Alpha),
                            $"F02-06 style {style}, row {row}, actual {rowInk.FirstOrDefault()}..{rowInk.LastOrDefault()}, expected {first}..{last}");
                    }
                    Extents(56,style==2?57:56,style==1?146:135);
                    Extents(110,style==1?46:style==2?48:57,style==1?89:69);
                    Extents(150,style==1?155:166,style==2?254:255);
                    int width=Enumerable.Range(35,43).Count(y=>Ink(93,y));
                    Check(width is >=7 and <=9 && Ink(123,62) && Ink(69,62)==(style==2) &&
                        Ink(106,69)==(style==1),"F02-06 shaft width and head placement "+style);
                }
                mouse.Click(95,56);
                await Style(0);
            }
            else
            {
                bool box=name=="box";
                var tool=box?PinTool.Box:PinTool.Ellipse;
                if (name!="ellipse-crop")
                {
                    mouse.Start(76,80,244,120);
                    Guide(160,80);
                    mouse.End(244,120);
                }
                else ink.Load([new PinMark(tool,0xffd84a2f,5,[new(76,80),new(244,120)])]);
                using var first=RenderSelection(canvas,ink.Marks);
                if (name!="ellipse-crop")
                {
                    Check(ink.Marks is [{Width:5}] && ink.Marks[0].Tool==tool && first.GetPixel(160,80).Alpha==255 &&
                        first.GetPixel(160,100).Alpha==0 && first.GetPixel(74,78).Alpha==(box?255:0) &&
                        first.GetPixel(76,100).Alpha==255,"F02-05 "+name+" corners, centre and stroke");
                    Tool(RegionAction.Undo);
                    mouse.Start(244,120,76,80);
                    mouse.End(76,80);
                    using var reverse=RenderSelection(canvas,ink.Marks);
                    Check(first.GetPixelSpan().SequenceEqual(reverse.GetPixelSpan()),"F02-05 "+name+" direction invariant");
                    Menu("选择标注");
                    mouse.Click(96,100);
                    Check(ink.Selected<0,"F02-05 "+name+" interior is not an edge");
                    mouse.Click(160,73);
                    Check(ink.Selected==0,"F02-05 "+name+" 5px hit allowance plus half-width");
                }
                else
                {
                    ink.Load([new PinMark(tool,0xffd84a2f,5,[new(244,120),new(76,80)])]);
                    ink.SelectMark(0);
                }
                var crop=new PixelRect(97,71,112,62);
                var local=ink.InRegion(crop);
                Check(local.Length==1 && local[0].Points.SequenceEqual([new MarkPoint(147,49),new MarkPoint(-21,9)]),
                    "F02-05 "+name+" preserved endpoints beyond both clip edges");
                using var background=Clear(crop.Size);
                using var part=RenderSelection(background,local);
                // A clipped Skia conic can be subdivided differently. Verify the
                // location and width of BOTH outline segments in every column,
                // retaining the alpha deltas separately from geometry.
                int diff=0,peak=0,shift=0,solid=0;
                double mass=0;
                for (int x=0;x<crop.Width;x++)
                {
                    int Ref(int y)=>first.GetPixel(x+crop.X,y+crop.Y).Alpha;
                    int Cut(int y)=>part.GetPixel(x,y).Alpha;
                    for(int y=0;y<crop.Height;y++)
                    {
                        int delta=Math.Abs(Ref(y)-Cut(y));
                        if (delta>3) diff++;
                        if (delta==255) solid++;
                        peak=Math.Max(peak,delta);
                    }
                    foreach(int from in new[]{0,crop.Height/2})
                    {
                        var range=Enumerable.Range(from,crop.Height/2).ToArray();
                        var expected=range.Where(y=>Ref(y)>=128).ToArray();
                        var actual=range.Where(y=>Cut(y)>=128).ToArray();
                        if (expected.Length==0 || actual.Length==0) throw new IOException("Missing outline at "+x);
                        shift=Math.Max(shift,Math.Max(Math.Abs(expected[0]-actual[0]),Math.Abs(expected[^1]-actual[^1])));
                        mass=Math.Max(mass,Math.Abs(range.Sum(Ref)-range.Sum(Cut))/255d);
                    }
                }
                File.WriteAllBytes(Path.Combine(Root,name+"-clip.png"),EditorInkRenderer.Png(part));
                File.WriteAllBytes(Path.Combine(Root,name+"-full.png"),EditorInkRenderer.Png(first));
                Check(shift<=(box?0:1) && mass<=(box?0:1) && solid==0 && (!box || diff==0),
                    $"F02-05 {name} clipped {crop.Width} columns x 2 segments, max shift={shift}px, coverage delta={mass:F3}px, "+
                    $"max alpha delta={peak}, delta>3={diff}, fully wrong pixels={solid}");
            }
            await Snap(host,name+"-selected");
            using var before=Preview();
            if (!picker.ChooseAction(RegionAction.Copy)) throw new IOException("Cannot return shape");
            Check(await result.WaitAsync(token)==bounds && delivered?.Length==ink.Marks.Length,name+" returned selection");
            using var output=RenderSelection(canvas,delivered!);
            Check(before.Pixels.Zip(output.Pixels).All(pair=>pair.First.Alpha==pair.Second.Alpha &&
                (pair.First.Alpha<255 || pair.First==pair.Second)),name+" preview matches committed pixels");
        }
        finally
        {
            if (host.IsVisible) host.Close();
            await result.WaitAsync(token);
        }
    }
}
