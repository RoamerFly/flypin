using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Exercise the actual routed events. The synthetic frame and layers have
// known coordinates, and no action ever accepts a capture or publishes it.
internal static class InkUndoCase
{
    internal static PinMark[] Stack()
    {
        static PinMark Badge(int x,int y,string text) => new(PinTool.Number,0xff20334a,2,[new(x,y),new(x,y)])
            { Label=new(text,14,0,0,0,100) };
        var lower = new PinMark(PinTool.Cover,0xff005c43,2,[new(120,65),new(150,105)]);
        return [Badge(60,85,"1"),lower,lower with { Color=0xff702a24 },
            new(PinTool.Pen,0xff107ac8,2,[new(220,45),new(220,130)]),Badge(230,30,"2")];
    }

    internal static async Task Until(Func<bool> ready,string reason,CancellationToken token)
    {
        for(int i=0;i<240 && !ready();i++) await Task.Delay(15,token);
        if (!ready()) throw new IOException(reason);
    }

    internal static void KeyPress(Control target,Key key, KeyModifiers mods=0) =>
        target.RaiseEvent(new KeyEventArgs { Key=key, KeyModifiers=mods, RoutedEvent=InputElement.KeyDownEvent });

    internal static async Task Exercise(string name,Control surface,Func<MarkPoint,Point> map,
        Action<PinTool> choose,Func<PinMark[]> current,Func<EraseStroke?> sweep,Func<bool> protectedView,
        Func<bool> canRedo,Func<int> selected,Func<bool> ready,CancellationToken token)
    {
        var root = surface.GetPresentationSource()?.RootVisual ?? throw new IOException("No ink canvas");
        using var pointer = new Pointer(783,PointerType.Mouse,true);
        Point At(int x,int y) => surface.TranslatePoint(map(new(x,y)),root)!.Value;
        void Press(int x,int y) => surface.RaiseEvent(new PointerPressedEventArgs(surface,pointer,root,At(x,y),1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        void Move(int x,int y) => surface.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,
            surface,pointer,root,At(x,y),2,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        async Task Up(int x,int y)
        {
            surface.RaiseEvent(new PointerReleasedEventArgs(surface,pointer,root,At(x,y),3,
                new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            await Until(ready,name+" pointer release",token);
        }
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        async Task Send(Key key,KeyModifiers modifiers=0)
        {
            KeyPress(surface,key,modifiers);
            await Until(ready,name+" "+key,token);
        }
        bool Pair() => current() is [{Tool:PinTool.Cover,Color:0xff005c43},{Tool:PinTool.Number,Label.Text:"1"}];
        bool Original() => current().Length==5 && current()[4].Label?.Text=="2" &&
            current()[2].Color==0xff702a24 && current()[1].Color==0xff005c43;
        void Pass(bool value,string step) => Check(value,name+" "+step+
            " / marks="+current().Length+" selected="+selected());
        if (name!="pin-select")
        {
            choose(PinTool.Erase);
            Press(135,85);
            Pass(sweep()?.Hits.SetEquals([2])==true && protectedView() && pointer.Captured==surface,
                "F02-19 down marks only the top cover, keeps the original visible");
            await Up(135,85);
            Pass(current().Length==4 && current()[1].Color==0xff005c43 && current()[2].Tool==PinTool.Pen,
                "F02-19 click removes only the upper layer");
            await Send(Key.Z,command);
            Pass(Original() && canRedo(),"F02-19 restore overlap");
            Press(25,85); Move(295,85); Move(25,85);
            Pass(sweep()?.Hits.SetEquals([0,2,3])==true && protectedView() && Original(),
                "F02-19 sparse out-and-back sweep outlines three items, never punches through");
            await Send(Key.Escape);
            Pass(sweep()==null && pointer.Captured==null && Original() && canRedo(),
                "F02-19 Escape releases pointer without dropping redo");
            await Up(25,85);
            Press(25,85); Move(295,85); await Up(295,85);
            Pass(Pair() && !canRedo(),"F02-19 drag commits once, renumbers and discards the old branch");
            await Send(Key.Z,command);
            Pass(Original(),"F02-19 one undo restores numbering and every hit");
            await Send(Key.Y,command);
            Pass(Pair(),"F02-19 one redo reapplies the whole gesture");
            await Send(Key.Z,command|KeyModifiers.Shift);
            Pass(current().Length==0,"F02-20 F04-25 Shift+Z with command clears two layers");
            await Send(Key.Z,command);
            Pass(Pair() && canRedo(),"F02-20 undo clear");
            await Send(Key.Y,command);
            Pass(current().Length==0 && !canRedo(),"F02-20 F04-25 redo clear");
            await Send(Key.Z,command);
        }
        choose(PinTool.Select);
        Press(135,85); await Up(135,85);
        Pass(selected()==0,"F02-19 select visible lower cover");
        await Send(Key.Escape);
        Pass(Pair() && selected()==-1,"F02-19 first Escape deselects without leaving the canvas");
        foreach (var key in new[] { Key.Delete,Key.Back })
        {
            Press(135,85); await Up(135,85);
            await Send(key);
            Pass(current() is [{Tool:PinTool.Number,Label.Text:"1"}] && !canRedo(),"F02-19 "+key+" deletes selected layer");
            await Send(Key.Z,command);
        }
        choose(PinTool.Arrow);
        Press(80,134); Move(236,134); await Up(236,134);
        var fresh = current();
        await Send(Key.Y,command);
        Pass(fresh is [_,_,{Tool:PinTool.Arrow}] && fresh==current() && !canRedo(),
            "F02-20 a new stroke invalidates redo after undo");
    }
}

public partial class SaveWindow
{
    internal async Task CheckInkUndo(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate ||
            tray!=null || IsVisible) throw new IOException("Requires isolated profile");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=limit.Token;
        string[] all=["region","history","board","pin"];
        var cases=Environment.GetEnvironmentVariable("FLYPIN_INK_UNDO")?.Split(',') ?? all;
        if(cases.Except(all.Append("pin-select")).Any()) throw new IOException("Unknown ink undo case");
        using var frame=new SKBitmap(320,180,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        foreach(var name in cases)
        {
            var seed=InkUndoCase.Stack();
            if (name is "pin" or "pin-select")
            {
                var pin=new PinWindow(CopyInkBase(frame),Report);
                try { await pin.CheckPinInkUndo(seed,name,token); }
                finally { pin.ExitSession(false); }
            }
            else if (name=="board")
            {
                using var current=RegionPicker.RenderSelection(frame,seed);
                LoadSelection(current,frame,seed,null,null);
                Show();
                try
                {
                    await InkUndoCase.Until(()=>preview!=null && PreviewArea.Bounds.Width>100,"board preview",token);
                    PreviewArea.Focus();
                    await InkUndoCase.Exercise(name,PreviewArea,BoardPosition,
                        tool=>boardButtons[tool].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                        ()=>editorMarks,()=>board?.Erasing,
                        ()=>board?.Preview==board?.Marks && eraseOverlay!=null && gesture==null &&
                            source?.GetPixel(135,85)==new SKColor(0xff702a24),
                        ()=>board?.CanRedo==true,()=>board?.Selected??-1,
                        ()=>!editingInk && preview!=null && pendingPreview.IsCompleted,token);
                }
                finally { Hide(); }
            }
            else await RegionPicker.CheckPickerInkUndo(app,name,frame,seed,token);
        }
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckPickerInkUndo(IClassicDesktopStyleApplicationLifetime app,string name,
        SKBitmap frame,PinMark[] seed,CancellationToken token)
    {
        bool history=name=="history";
        if (history) await LegacyReview.Archive(Portable.Data,frame,null,token,seed);
        using var stack=new Layers(_=>{});
        var result=Select(frame,new PixelRect(0,0,960,540),initial:new PixelRect(0,0,320,180),
            layers:stack,action:_=>{},revoked:token);
        Window? Selector()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        await InkUndoCase.Until(()=>Selector()!=null,"no selector",token);
        var host=Selector()!;
        RegionPicker? SurfaceNow()=>host.GetVisualDescendants().OfType<RegionPicker>().FirstOrDefault();
        try
        {
            await InkUndoCase.Until(()=>SurfaceNow()?.Bounds.Width>100,"no picker surface",token);
            if(history)
            {
                InkUndoCase.KeyPress(SurfaceNow()!,Key.OemComma);
                await InkUndoCase.Until(()=>SurfaceNow() is { Browsing:true,Bounds.Width:>100 },"history page",token);
            }
            var picker=SurfaceNow()!;
            if(!history)
            {
                picker.ink=new RegionInk(picker.selectionSize);
                picker.ink.Load(seed);
            }
            var model=picker.ink!;
            Point Map(MarkPoint p)
            {
                var area=picker.ContentRect();
                return new Point(area.X+area.Width*p.X/frame.Width,area.Y+area.Height*p.Y/frame.Height);
            }
            void Choose(PinTool tool)
            {
                if (tool==PinTool.Select)
                    picker.InkChoices().OfType<MenuItem>().Single(i=>i.Header as string=="选择标注")
                        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                else picker.toolButtons[tool==PinTool.Erase?RegionAction.Erase:RegionAction.Arrow]
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await InkUndoCase.Exercise(name,picker,Map,Choose,()=>model.Marks,()=>model.Erasing,
                ()=>model.Preview==model.Marks,()=>model.CanRedo,()=>model.Selected,
                ()=>host.IsVisible && picker.recalled!=null,token);
        }
        finally
        {
            if(host.IsVisible) host.Close();
            await result.WaitAsync(token);
        }
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckPinInkUndo(PinMark[] seed,string name,CancellationToken token)
    {
        PrepareLayers(name=="pin-select"?[seed[1],seed[4]]:seed);
        Show();
        BeginAnnotation();
        await InkUndoCase.Until(()=>Editing && PictureBounds().Width>100,"pin editor",token);
        var canvas=(Grid)preview!.Parent!;
        await InkUndoCase.Exercise(name,canvas,OnPin,tool=>InkUndoCase.KeyPress(canvas,
            tool switch { PinTool.Select=>Key.D7, PinTool.Erase=>Key.D8, _=>Key.D3 }),
            ()=>marks,()=>eraser,()=>eraser?.Layers==marks,()=>redo.Count>0,()=>activeMark,
            ()=>Editing && IsVisible,token);
    }
}
