using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Routed input on a private synthetic canvas. No real keyboard, clipboard,
// desktop capture or installed input method is used.
internal sealed class InkEditInput(Control canvas,Func<MarkPoint,Point> map) : IDisposable
{
    private readonly Pointer pointer=new(812,PointerType.Mouse,true);
    private readonly Visual root=canvas.GetPresentationSource()?.RootVisual ?? throw new IOException("No edit surface");
    private Point At(int x,int y)=>canvas.TranslatePoint(map(new(x+.2f,y+.2f)),root)!.Value;
    internal void Click(int x,int y,int count=1,bool right=false)
    {
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas,pointer,root,At(x,y),1,
            new(right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton,
                right?PointerUpdateKind.RightButtonPressed:PointerUpdateKind.LeftButtonPressed),0,count));
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas,pointer,root,At(x,y),3,
            new(0,right?PointerUpdateKind.RightButtonReleased:PointerUpdateKind.LeftButtonReleased),0,
            right?MouseButton.Right:MouseButton.Left));
    }
    internal void Hover(int x,int y)=>canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,
        canvas,pointer,root,At(x,y),2,new(0,PointerUpdateKind.Other),0));
    internal void Drag(int x,int y,int u,int v)
    {
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas,pointer,root,At(x,y),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,canvas,pointer,root,At(u,v),2,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas,pointer,root,At(u,v),3,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
    }
    internal void Keypress(Key key,KeyModifiers mods=0)=>InkUndoCase.KeyPress(canvas,key,mods);
    public void Dispose()=>((IDisposable)pointer).Dispose();
}

public partial class SaveWindow
{
    internal async Task CheckInkEdit(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate ||
            tray!=null || IsVisible) throw new IOException("Private workbench required");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=stop.Token;
        string[] all=["polyline","curve","board-path","text","board-text","badge"];
        var list=Environment.GetEnvironmentVariable("FLYPIN_INK_EDIT")?.Split(',') ?? all;
        if (list.Length==0 || list.Except(all).Any()) throw new IOException("Unknown edit case");
        using var frame=new SKBitmap(480,300,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        foreach(var name in list)
        {
            if (name=="badge") { CheckNumberPixels(); continue; }
            if (!name.StartsWith("board-",StringComparison.Ordinal))
            {
                await RegionPicker.InkEditPicker(app,frame,name,token);
                continue;
            }
            SetSource(frame.Copy());
            Show();
            try
            {
                await InkUndoCase.Until(()=>PreviewArea.Bounds.Width>100 && preview!=null,"workbench",token);
                PreviewArea.Focus();
                using var mouse=new InkEditInput(PreviewArea,BoardPosition);
                void Choose(PinTool tool)=>boardButtons[tool].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool Ready()=>!editingInk && preview!=null && pendingPreview.IsCompleted;
                Choose(name=="board-path"?PinTool.Curve:PinTool.Text);
                var ink=ActiveBoard() ?? throw new IOException("No active board");
                if (name=="board-path")
                {
                    mouse.Click(40,130);
                    mouse.Hover(162,71);
                    Check(ink.ShapeGuide is { Tool:PinTool.Curve,Points.Length:2 } && shapeOverlay!=null &&
                        gesture==null && editorMarks.Length==0,"F02-08 board shows a line after the first vertex");
                    mouse.Keypress(Key.Enter);
                    Check(!ink.DrawingPath && !ink.Active && editorMarks.Length==0,"F02-08 one point ends without a mark");
                    mouse.Click(40,130);
                    mouse.Click(162,71);
                    mouse.Click(287,149,2);
                    await InkUndoCase.Until(()=>Ready() && editorMarks.Length==1,"board line",token);
                    Check(editorMarks[0].Points.SequenceEqual([new MarkPoint(40,130),new(162,71),new(287,149)]) &&
                        editorMarks[0].Width==5,"F02-08 workbench includes a final double-click at a distinct point");
                    Choose(PinTool.Select);
                    mouse.Click(162,71);
                    Check(ink.Selected==0 && shapeOverlay!=null,"F02-08 board shows selected node handles");
                    mouse.Drag(162,71,170,89);
                    await InkUndoCase.Until(()=>Ready() && editorMarks[0].Points[1]==new MarkPoint(170,89),"move node",token);
                    Check(editorMarks[0].Points[0]==new MarkPoint(40,130) && editorMarks[0].Points[2]==new MarkPoint(287,149),
                        "F02-08 board node move preserves its neighbours");
                    await Snap(this,"board-nodes");
                }
                else
                {
                    // Style changes hit the model in the click handler, then
                    // EditBoardStyle schedules the editor composite when the
                    // modal result resumes. Await both sides of that handoff.
                    await InkTextWorkflow(app,this,mouse,ink,()=>Choose(PinTool.Select),
                        ()=>Ready() && pinEditor==null && !capturing && boardText==null &&
                            editorMarks.SequenceEqual(ink.Marks),name,token);
                    Check(editorMarks[0].Label?.Text.Replace("\r","")=="复核 V2\n已完成" &&
                        uncropped?.GetPixel(60,66)==SKColors.White,
                        $"F02-09 board retains editable multilingual text, size={editorMarks[0].Label?.EffectiveSize}, "+
                        $"source={uncropped?.GetPixel(60,66)}");
                }
            }
            finally { Hide(); }
        }
    }

    internal static async Task InkTextWorkflow(IClassicDesktopStyleApplicationLifetime app,Window host,
        InkEditInput mouse,RegionInk ink,Action select,Func<bool> ready,string name,CancellationToken token)
    {
        Window? Dialog(string title)=>app.Windows.FirstOrDefault(w=>w.Title==title && w.IsVisible);
        async Task<Window> Open(string title)
        {
            await InkUndoCase.Until(()=>Dialog(title)!=null,name+" "+title,token);
            var window=Dialog(title)!;
            window.UpdateLayout();
            return window;
        }
        void ButtonClick(Window w,string label)=>w.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==label)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        TextBox Input(Window w,string id)=>w.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name==id);
        mouse.Click(64,66);
        var cancel=await Open("添加文字");
        Input(cancel,"annotationText").Text="cancelled";
        ButtonClick(cancel,"取消");
        await InkUndoCase.Until(()=>ready() && !cancel.IsVisible,name+" cancel text",token);
        Check(ink.Marks.Length==0 && host.IsVisible,"F02-09 "+name+" cancelled prompt leaves source untouched");
        mouse.Click(64,66);
        var dialog=await Open("添加文字");
        var field=Input(dialog,"annotationText");
        field.Focus();
        var request=new TextInputMethodClientRequestedEventArgs { RoutedEvent=InputElement.TextInputMethodClientRequestedEvent };
        field.RaiseEvent(request);
        var client=request.Client ?? throw new IOException("No IME client on annotation prompt");
        client.SetPreeditText("fuhe",4);
        Check(!field.AcceptsReturn && string.IsNullOrEmpty(field.Text) && ink.Marks.Length==0,
            "F02-09 "+name+" IME preedit is not the committed annotation");
        client.SetPreeditText("",0);
        field.RaiseEvent(new TextInputEventArgs { RoutedEvent=InputElement.TextInputEvent,Text="复核 V1" });
        InkUndoCase.KeyPress(field,Key.S,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
        // ShowDialog blocks the owner at the windowing backend. Its Avalonia
        // IsEnabled property describes the control tree, not native modality.
        bool extraSave=app.Windows.Any(w=>w is SaveWindow && w!=host && w.IsVisible);
        Check(field.Text=="复核 V1" && dialog.IsVisible && dialog.Owner==host && host.IsVisible &&
            !extraSave && ink.Marks.Length==0 && !ready(),
            $"F02-09 {name} IME commit and save shortcut, text={field.Text}, prompt={dialog.IsVisible}, "+
            $"owner={dialog.Owner==host}, host={host.IsVisible}, extraSave={extraSave}, count={ink.Marks.Length}");
        if (name=="text") await Snap(dialog,"text-entry");
        ButtonClick(dialog,"确定");
        await InkUndoCase.Until(()=>ready() && ink.Marks.Length==1,name+" initial text",token);
        select();
        mouse.Click(70,72,2);
        var edit=await Open("编辑标注");
        var text=Input(edit,"markText");
        Check(text.Text=="复核 V1" && text.AcceptsReturn,"F02-09 "+name+" reopen in multiline style editor");
        text.Text="复核 V2\n已完成";
        Input(edit,"markColor").Text="#187453";
        Input(edit,"markSize").Text="22";
        if (name=="text") await Snap(edit,"text-style");
        ButtonClick(edit,"应用");
        await InkUndoCase.Until(()=>ready() && ink.Marks[0].Label?.EffectiveSize==22,name+" edit text",token);
        Check(host.IsVisible && ink.Marks is [{Tool:PinTool.Text,Color:0xff187453}] &&
            ink.Marks[0].Label!.Text.Replace("\r","")=="复核 V2\n已完成",
            "F02-09 "+name+" one edited layer retains multiple lines, colour and size");
        using var blank=new SKBitmap(480,300,SKColorType.Bgra8888,SKAlphaType.Premul);
        blank.Erase(SKColors.Transparent);
        using var actual=EditorInkRenderer.Render(blank,ink.Marks);
        File.WriteAllBytes(Path.Combine(Root,name+"-output.png"),EditorInkRenderer.Png(actual));
        bool Row(int y)=>Enumerable.Range(61,181).Any(x=>actual.GetPixel(x,y).Alpha>120);
        Check(Enumerable.Range(66,24).Any(Row) && Enumerable.Range(94,35).Any(Row),
            "F02-09 "+name+" both lines export as pixels");
    }

    private static void CheckNumberPixels()
    {
        var size=new PixelSize(220,140);
        using var raw=new SKBitmap(220,140,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Transparent);
        using var bitmap=CopyInkBase(raw);
        var original=new MarkPoint(74,56);
        var reference=new Dictionary<int,SKColor[]>();
        foreach(int orientation in Enumerable.Range(0,8))
        foreach(int shape in Enumerable.Range(0,3))
        {
            var turn=new PinTransform(orientation&3,(orientation&4)!=0,false,false,0);
            var mark=new PinMark(PinTool.Number,0xffd84a2f,5,[original,original]) {
                Label=new PinLabel(PinLabel.Sequence(27,shape),18,orientation,shape,shape,100)
            };
            var restored=LegacyReview.ConvertMark(LegacyReview.WriteMark(mark),size);
            using var rendered=turn.Render(bitmap,[restored]) ?? throw new IOException("Number render");
            using var actual=CopyBitmapPixels(rendered);
            var p=turn.ViewPoint(size,original);
            int x=(int)p.X,y=(int)p.Y;
            var pixels=new List<SKColor>();
            for (int j=y-23;j<y+23;j++)
                for (int i=x-23;i<x+23;i++) pixels.Add(actual.GetPixel(i,j));
            if (orientation==0)
            {
                reference[shape]=pixels.ToArray();
                int left=Enumerable.Range(0,actual.Width).First(i=>actual.GetPixel(i,y).Alpha>=128);
                int right=Enumerable.Range(0,actual.Width).Last(i=>actual.GetPixel(i,y).Alpha>=128);
                Check(Math.Abs(left+right+1-2*x)<=2 && right-left+1>=39 && pixels.Any(c=>c==SKColors.White) &&
                    pixels.Any(c=>c==new SKColor(0xffd84a2f)) &&
                    restored.Label!.Text==new[]{"27","AA","aa"}[shape],
                    $"F02-10 shape {shape}, centered 18px number at {left}..{right}, contrasting glyph");
            }
            else Check(pixels.SequenceEqual(reference[shape]),
                $"F02-10 badge shape {shape}, orientation {orientation} returns the upright pixels at {x},{y}");
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task InkEditPicker(IClassicDesktopStyleApplicationLifetime app,SKBitmap frame,
        string name,CancellationToken token)
    {
        var area=new PixelRect(0,0,480,300);
        int dispatched=0;
        var result=Select(frame,new PixelRect(0,0,960,600),initial:area,action:_=>dispatched++,revoked:token);
        Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        await InkUndoCase.Until(()=>Selector()!=null,"no ink picker",token);
        var host=Selector()!;
        try
        {
            RegionPicker? Current()=>host.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
            await InkUndoCase.Until(()=>Current()?.Bounds.Width>100 && Current()?.Bounds.Height>100,"picker layout",token);
            var picker=Current()!;
            if (DesktopCapture.UsesPortal)
                await InkUndoCase.Until(()=>host.WindowState==WindowState.FullScreen &&
                    picker.Bounds.Size==host.ClientSize && host.Screens.All.Any(screen=>
                        Math.Abs(screen.Bounds.Width-host.ClientSize.Width*host.RenderScaling)<=1 &&
                        Math.Abs(screen.Bounds.Height-host.ClientSize.Height*host.RenderScaling)<=1),
                    "fullscreen ink surface",token);
            Point Map(MarkPoint p)
            {
                var box=picker.ContentRect();
                return new(box.X+box.Width*p.X/frame.Width,box.Y+box.Height*p.Y/frame.Height);
            }
            using var mouse=new InkEditInput(picker,Map);
            void Menu(string caption)=>picker.InkChoices().OfType<MenuItem>().Single(m=>m.Header as string==caption)
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Menu(name=="text"?"文字":name=="curve"?"曲线":"折线");
            var ink=picker.ink ?? throw new IOException("No ink model");
            bool Ready()=>dispatched==0 && !result.IsCompleted && picker.textEntry==null;
            if (name=="text")
            {
                await SaveWindow.InkTextWorkflow(app,host,mouse,ink,()=>Menu("选择标注"),Ready,name,token);
                return;
            }
            mouse.Click(60,130);
            mouse.Click(154,66);
            mouse.Click(256,180);
            mouse.Keypress(Key.Back);
            Check(ink.ShapeGuide?.Points.Length==3,name+" F02-08 backspace removes only the final vertex");
            mouse.Keypress(Key.Z,OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control);
            Check(ink.ShapeGuide?.Points.Length==2,name+" F02-08 undo removes a pending node");
            mouse.Keypress(Key.Escape);
            Check(!ink.DrawingPath && ink.Marks.Length==0 && Ready(),name+" F02-08 cancel leaves the picker open");
            foreach(var method in new[]{"double","right","enter"})
            {
                mouse.Click(60,130);
                mouse.Click(154,66);
                mouse.Click(256,180,method=="double"?2:1);
                if (method=="right") mouse.Click(286,166,right:true);
                if (method=="enter")
                {
                    mouse.Hover(301,128);
                    Check(ink.ShapeGuide?.Points.Length==4,name+" F02-08 hover separate from three committed nodes");
                    await Snap(host,name+"-guide");
                    mouse.Keypress(Key.Enter);
                }
                Check(Ready() && !ink.Active && !ink.DrawingPath && ink.Marks.Length==1 &&
                    ink.Marks[0].Points.SequenceEqual([new MarkPoint(60,130),new(154,66),new(256,180)]),
                    $"{name} F02-08 {method} finishes the original path without copying");
                if (method!="enter") ink.Clear();
            }
            Menu("选择标注");
            mouse.Drag(60,130,80,140);
            Check(ink.Marks[0].Points.SequenceEqual([new MarkPoint(80,140),new(174,76),new(276,190)]),
                name+" F02-08 drag unselected endpoint moves whole path");
            var top=new PinMark(PinTool.Cover,0xff457788,2,[new(168,70),new(183,84)]);
            ink.Load([ink.Marks[0],top]);
            ink.SelectMark(0);
            mouse.Drag(176,78,202,112);
            Check(ink.Selected==0 && ink.Marks[0].Points.SequenceEqual([new MarkPoint(80,140),new(202,112),new(276,190)]) &&
                ink.Marks[1].Points.SequenceEqual(top.Points),name+" F02-08 selected node wins over later layer");
            using var output=RenderSelection(frame,ink.Marks);
            bool Near(MarkPoint p)=>Enumerable.Range((int)p.Y-2,5).Any(y=>Enumerable.Range((int)p.X-2,5)
                .Any(x=>output.GetPixel(x,y)==new SKColor(0xffd84a2f)));
            Check(ink.Marks[0].Points.All(Near),name+" F02-08 rendered path passes all accepted control points");
            await Snap(host,name+"-selected");
        }
        finally
        {
            if (host.IsVisible) host.Close();
            await result.WaitAsync(token);
        }
    }
}
