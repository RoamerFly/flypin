using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Real selector and routed events, but no desktop, pointer, text, clipboard
    // or image capture. The refresh fixture has no source or output delegate.
    internal static async Task CheckSelectionExit(IClassicDesktopStyleApplicationLifetime app)
    {
        using var frame=new SKBitmap(960,600,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        var box=new PixelRect(100,80,720,336);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var only=Environment.GetEnvironmentVariable("FLYPIN_EXIT_CASES")?.Split(',');
        foreach(var name in new[]{"idle-right","idle-esc","drag-right","drag-esc","resize-right",
            "draw-right","draw-esc","refresh","nested","menu","paths"})
        {
            if (only!=null && !only.Contains(name)) continue;
            bool bare=name.StartsWith("idle") || name.StartsWith("drag");
            int deliveries=0;
            Action? nest=null;
            using var layers=new Layers(command=>nest=command);
            var result=Select(frame,new PixelRect(0,0,960,600),revoked:stop.Token,
                initial:bare ? null : box, picked:_=>deliveries++, annotated:_=>deliveries++,
                action:_=>deliveries++,layers:layers);
            Window? Host()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            while (Host()==null && !result.IsCompleted) await Task.Delay(10,stop.Token);
            if (result.IsFaulted) await result;
            var host=Host() ?? throw new IOException(name+": missing selector");
            using var pointer=new Pointer(325,PointerType.Mouse,true);
            try
            {
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout,DispatcherPriority.Background);
                RegionPicker Current()=>host.GetVisualDescendants().OfType<RegionPicker>().Single();
                var root=Current();
                var picker=root;
                bool Editing() => host.IsVisible && !result.IsCompleted && deliveries==0 && Current()==picker;
                void KeyDownOnPicker(Key key) => picker.RaiseEvent(new KeyEventArgs { Key=key,RoutedEvent=KeyDownEvent });
                void Esc()=>KeyDownOnPicker(Key.Escape);
                Visual RootVisual() => picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Detached selector");
                Point At(int x,int y)
                {
                    var area=picker.ContentRect();
                    return picker.TranslatePoint(new Point(area.X+area.Width*x/960,area.Y+area.Height*y/600),RootVisual())!.Value;
                }
                void Down(int x,int y,bool right=false)
                {
                    var flags=right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton;
                    var kind=right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed;
                    picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,RootVisual(),At(x,y),1,new(flags,kind),0,1));
                }
                void Move(int x,int y,bool secondary=false)
                {
                    var flags=RawInputModifiers.LeftMouseButton;
                    if (secondary) flags|=RawInputModifiers.RightMouseButton;
                    picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,RootVisual(),At(x,y),2,
                        new(flags,secondary ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.Other),0));
                }
                void Up(int x,int y) => picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,RootVisual(),
                    At(x,y),3,new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                void DrawArrow()
                {
                    picker.UseTool(PinTool.Arrow);
                    Down(160,180); Move(480,180); Up(480,180);
                    if (picker.ink?.Marks.Length!=1) throw new IOException(name+": missing initial arrow");
                }
                MenuFlyout OpenInk(bool right=false)
                {
                    var b=picker.toolButtons[RegionAction.Annotate];
                    if (!right) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else b.RaiseEvent(new PointerPressedEventArgs(b,pointer,RootVisual(),
                        b.TranslatePoint(new Point(12,12),RootVisual())!.Value,1,
                        new(RawInputModifiers.RightMouseButton,PointerUpdateKind.RightButtonPressed),0,1));
                    return picker.inkMenu is { IsOpen:true } menu ? menu : throw new IOException(name+": ink menu missing");
                }
                void Choose(string text)
                {
                    var menu=OpenInk();
                    var item=menu.ItemsSource!.OfType<MenuItem>().Single(m=>m.Header as string==text);
                    if (!item.IsEnabled) throw new IOException(text+" disabled");
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    if (menu.IsOpen) menu.Hide();
                }
                switch(name)
                {
                    case "idle-right": Down(320,210,true); break;
                    case "idle-esc": Esc(); break;
                    case "drag-right":
                    case "drag-esc":
                        Down(130,150); Move(350,370);
                        Check(picker.anchor!=null && pointer.Captured==picker,"F01-19 "+name+" started with pointer capture");
                        if(name=="drag-right") Move(360,380,true); else Esc();
                        break;
                    case "resize-right":
                        Down(100,220); Move(130,220);
                        Check(picker.moving!=null && pointer.Captured==picker,"F01-19 resize in progress");
                        Down(130,220,true);
                        break;
                    case "draw-right":
                        DrawArrow();
                        Down(360,240,true);
                        Check(Editing() && picker.inkMode && picker.ink!.Marks.Length==1,
                            "F01-19 right on ordinary canvas preserves tool and mark");
                        Down(40,35,true);
                        break;
                    case "draw-esc":
                        DrawArrow();
                        picker.UseTool(PinTool.Select);
                        var original=picker.ink!.Marks;
                        Down(300,180); Move(325,240);
                        Check(pointer.Captured==picker && picker.ink.Selected==0 && picker.ink.Active,
                            "F01-19 selected arrow is being dragged");
                        Esc();
                        Check(Editing() && pointer.Captured==null && picker.inkMode && !picker.ink.Active &&
                            picker.ink.Selected<0 && picker.ink.Marks==original,
                            "F01-19 first Esc releases pointer and drag selection without moving arrow");
                        Up(325,240);
                        Esc();
                        Check(Editing() && !picker.inkMode && picker.recalled==box && picker.ink.Marks==original,
                            "F01-19 second Esc leaves tool after cancelled drag");
                        Esc();
                        break;
                    case "refresh":
                        DrawArrow();
                        var previous=picker.image;
                        using(var refresh=new FrameRefresh(host,picker,null,null,stop.Token))
                        {
                            picker.frameControls=refresh;
                            KeyDownOnPicker(Key.F5);
                            Esc();
                            Check(Editing() && host.Opacity==1 && !refresh.Busy && picker.inkMode &&
                                picker.ink!.Marks.Length==1 && picker.image==previous,
                                "F01-19 Esc returns from live view before leaving drawing");
                            KeyDownOnPicker(Key.F5);
                            Check(refresh.Busy && host.Opacity==0,"F01-19 re-enter blank refresh fixture without sampling");
                            Down(35,40,true);
                            Check(!refresh.Busy,"F01-19 secondary press on refresh cancels pending refresh");
                        }
                        break;
                    case "nested":
                        DrawArrow();
                        nest!();
                        host.UpdateLayout();
                        picker=Current();
                        if (picker.depth!=1) throw new IOException("Child did not open");
                        picker.recalled=box;
                        picker.UseTool(PinTool.Curve);
                        Down(220,130); Up(220,130);
                        Esc();
                        Check(Editing() && picker.inkMode && picker.ink is { DrawingPath:false },
                            "F01-19 child Esc drops node draft without popping child");
                        Down(42,52,true);
                        picker=root;
                        Check(Editing() && picker.inkMode && picker.ink!.Marks.Length==1 && picker.recalled==box,
                            "F01-19 child outside right restores parent tool, annotation and box");
                        Down(42,52,true);
                        break;
                    case "menu":
                        DrawArrow();
                        var menu=OpenInk(true);
                        Esc();
                        Check(Editing() && !menu.IsOpen && picker.inkMode && picker.ink!.Tool==PinTool.Arrow,
                            "F02-02 right button opens annotation menu; Escape dismisses menu alone");
                        Choose("选择标注");
                        Down(260,180); Up(260,180);
                        var selected=OpenInk();
                        Check(selected.ItemsSource!.OfType<MenuItem>().Single(m=>m.Header as string=="编辑选中样式").IsEnabled,
                            "F02-02 selected mark enables style while switching menus");
                        selected.Hide();
                        Choose("调整选区");
                        Down(100,240); Move(140,240); Up(140,240);
                        host.UpdateLayout();
                        Check(Editing() && !picker.inkMode && picker.ink!.Selected<0 &&
                            picker.recalled==new PixelRect(140,80,680,336),"F02-02 adjust selection clears mark focus and permits grip drag");
                        Choose("椭圆");
                        Down(320,245); Move(490,312); Up(490,312);
                        Check(Editing() && picker.ink!.Marks.Select(m=>m.Tool).SequenceEqual([PinTool.Arrow,PinTool.Ellipse]),
                            "F02-02 draw from menu after resizing keeps initial arrow");
                        Esc(); Esc();
                        break;
                    case "paths":
                        Choose("折线");
                        Down(210,200); Up(210,200); Down(280,260); Up(280,260);
                        Down(300,300,true);
                        var model=picker.ink!;
                        Check(Editing() && picker.inkMode && !model.DrawingPath && model.Marks.Length==1 &&
                            model.Marks[0].Points.SequenceEqual([new MarkPoint(210,200),new MarkPoint(280,260)]),
                            "F01-19 right ends polyline with existing nodes only");
                        Choose("曲线");
                        Down(210,200); Up(210,200); Down(320,260,true);
                        Check(Editing() && !model.DrawingPath && model.Marks.Length==1 && model.Tool==PinTool.Curve,
                            "F01-19 right clears a lone curve node without exiting tool");
                        Down(260,300); Up(260,300);
                        Choose("曲线");
                        Check(Editing() && picker.inkMode && !model.DrawingPath && !model.Active && model.Tool==PinTool.Curve,
                            "F02-02 reselecting menu tool resets pending gesture without toggling off");
                        Esc(); Esc();
                        break;
                }
                var answer=await result.WaitAsync(TimeSpan.FromSeconds(2));
                Check(!host.IsVisible && answer==null && deliveries==0 && pointer.Captured==null && layers.Selected==null,
                    (name=="menu" ? "F02-02 " : "F01-19 ")+name+" exits without delivery or stale pointer capture");
            }
            finally
            {
                if (host.IsVisible) stop.Cancel();
                await result.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
    }
}
