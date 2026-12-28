using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Stop at the production selector's delivery callbacks. This exercises routed
    // input on the native overlay without launching a saver or using a clipboard.
    internal static async Task CheckClassicCanvas(IClassicDesktopStyleApplicationLifetime app)
    {
        using var frame = new SKBitmap(1024,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        frame.SetPixel(640,264,SKColors.Yellow);
        var full = new PixelRect(0,0,1024,640);
        var first = new MarkPoint[] { new(300,264),new(640,264) };
        var prior = app.Windows.Where(w=>w.IsVisible).ToArray();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        foreach (var route in new[] { RegionAction.Copy,RegionAction.Save,RegionAction.Cancel })
        {
            var actions = new List<RegionAction>();
            var layers = new List<PinMark[]>();
            int accepted=0;
            var result=Select(frame,full,revoked:stop.Token,action:actions.Add,annotated:layers.Add,picked:_=>accepted++);
            Window? Host() => app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
            while (Host()==null && !result.IsCompleted) await Task.Delay(15,stop.Token);
            if (result.IsFaulted) await result;
            var host=Host() ?? throw new IOException("Missing selection host");
            using var pointer=new Pointer(121,PointerType.Mouse,true);
            try
            {
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                while (picker.Bounds.Width<=0 || picker.Bounds.Height<=0) await Task.Delay(15,stop.Token);
                var frozen=picker.image;
                var root=picker.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing canvas root");
                void Press(Key key,KeyModifiers modifiers=0) => picker.RaiseEvent(new KeyEventArgs
                    { Key=key, KeyModifiers=modifiers, RoutedEvent=KeyDownEvent });
                void Click(RegionAction action)
                {
                    var button=picker.toolButtons[action];
                    if (!button.IsEffectivelyEnabled || !button.IsVisible) throw new IOException("Unavailable "+action);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                void Drag(int x,int y,int endX,int endY,bool drawing=false)
                {
                    var area=picker.ContentRect();
                    Point Map(int a,int b) => picker.TranslatePoint(new Point(area.X+area.Width*a/full.Width,
                        area.Y+area.Height*b/full.Height),root) ?? throw new IOException("Detached canvas");
                    var a=Map(x,y);
                    var b=Map(endX,endY);
                    picker.RaiseEvent(new PointerPressedEventArgs(picker,pointer,root,a,1,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                    picker.RaiseEvent(new PointerEventArgs(PointerMovedEvent,picker,pointer,root,b,2,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                    if (drawing) Check(picker.ink is { Active:true } && picker.Child is { IsVisible:true } &&
                        !result.IsCompleted && picker.recalled==full,"F02-01 "+route+" drag preview on frozen selection");
                    picker.RaiseEvent(new PointerReleasedEventArgs(picker,pointer,root,b,3,
                        new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                    host.UpdateLayout();
                }
                Press(Key.A,KeyModifiers.Control);
                host.UpdateLayout();
                var bar=picker.Child ?? throw new IOException("Missing full-screen toolbar");
                bool InPlace(PixelRect expected) => !result.IsCompleted && host.IsVisible && picker.image==frozen &&
                    picker.recalled==expected && picker.Child==bar && bar.IsVisible && bar.Bounds.Width>0 &&
                    TopLevel.GetTopLevel(picker)==host && app.Windows.All(w=>!w.IsVisible || w==host || prior.Contains(w)) &&
                    actions.Count==0 && layers.Count==0 && accepted==0;
                Check(InPlace(full),"F01-12 "+route+" Ctrl+A leaves editable full frame and toolbar");
                Click(RegionAction.Arrow);
                Drag(300,264,640,264,true);
                var ink=picker.ink ?? throw new IOException("Missing full-frame ink");
                bool Anchored(PinMark[] marks,PixelRect box) => marks.Length==1 && marks[0].Tool==PinTool.Arrow &&
                    marks[0].Points.SequenceEqual(first.Select(p=>new MarkPoint(p.X-box.X,p.Y-box.Y)));
                Check(InPlace(full) && Anchored(ink.Marks,full),"F02-01 "+route+" first arrow hits source landmark");
                var final=full;
                if (route==RegionAction.Save)
                {
                    Drag(280,360,530,402,true);
                    Check(InPlace(full) && ink.Marks.Length==2 && ink.Marks[1].Tool==PinTool.Arrow &&
                        ink.Marks[1].Points[^1]==new MarkPoint(530,402),"F02-01 second arrow stays on same canvas");
                    Press(Key.Z,KeyModifiers.Control);
                    Check(InPlace(full) && Anchored(ink.Marks,full) && ink.CanRedo,
                        "F02-01 undo removes only second stroke and keeps toolbar");
                    Click(RegionAction.Arrow); // Return to selection mode.
                    void CheckAnchor(PixelRect box,string label)
                    {
                        bool clipped=box.X>300;
                        var local=ink.InRegion(box);
                        Check(InPlace(box) && Anchored(ink.Marks,full) && Anchored(local,box) &&
                            (local[0].Points[0].X<0)==clipped && frame.GetPixel(640,264)==SKColors.Yellow,
                            $"F02-03 {label} keeps both source endpoints ({picker.recalled}, expected {box})");
                        // Sample the actual on-screen preview in memory. The left
                        // segment disappears when clipped and must reappear intact.
                        picker.RenderInk(box,ink.Preview);
                        using var pixels=picker.inkPreview!.Lock();
                        bool InkAt(int x,int y) => Marshal.ReadByte(pixels.Address,
                            (y-box.Y)*pixels.RowBytes+4*(x-box.X)+3)!=0;
                        Check(pixels.Size==box.Size && InkAt(480,264) && !InkAt(480,300) &&
                            (clipped || InkAt(332,264)),"F02-03 "+label+" preview pixels track source");
                    }
                    Drag(1,1,121,81);
                    CheckAnchor(new(120,80,904,560),"resize");
                    Drag(520,300,480,272);
                    final=new PixelRect(80,52,904,560);
                    CheckAnchor(final,"move");
                    Drag(81,320,401,320);
                    CheckAnchor(new(400,52,584,560),"clip tail");
                    Drag(401,320,81,320);
                    CheckAnchor(final,"restore tail");
                    Press(Key.S,KeyModifiers.Control);
                }
                else if (route==RegionAction.Copy) Press(Key.Enter);
                else Click(RegionAction.Cancel);
                var chosen=await result.WaitAsync(TimeSpan.FromSeconds(2));
                if (route==RegionAction.Cancel)
                    Check(chosen==null && !host.IsVisible && actions.Count==0 && layers.Count==0 && accepted==0,
                        "F01-12 Cancel discards full-frame drawing with no delivery");
                else
                    Check(chosen==final && !host.IsVisible && actions.SequenceEqual(new[]{route}) &&
                        accepted==1 && layers.Count==1 && Anchored(layers[0],final),
                        route==RegionAction.Copy ? "F01-12 Enter delivers full drawing to Copy exactly once" :
                        "F02-03 Ctrl+S delivers restored arrow in local coordinates to Save exactly once");
            }
            finally
            {
                if (host.IsVisible) host.Close();
                await result.WaitAsync(stop.Token);
            }
        }
    }
}
