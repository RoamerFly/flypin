#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckPinBusy(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || pinSessionStarted || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh detached pin-busy profile required");
        string[] cases=["ink","drag","dialog","live"];
        var requested=Environment.GetEnvironmentVariable("FLYPIN_PIN_BUSY")?.Split(',',StringSplitOptions.TrimEntries) ?? cases;
        if (requested.Except(cases).Any()) throw new IOException("Unknown pin-busy case");
        pinSession=new PinSessionSettings(false,false);
        using var sample=new SKBitmap(320,180,SKColorType.Bgra8888,SKAlphaType.Premul);
        sample.Erase(SKColors.CadetBlue);
        var pixels=EditorInkRenderer.Png(sample);
        foreach (var id in requested.Distinct())
        {
            try
            {
                var selected=PinWindow.FromReview(pixels,[],Report);
                var other=PinWindow.FromReview(pixels,[],Report);
                var peer=id=="live" ? PinWindow.FromWindow(sample,new PixelRect(0,0,320,180),Report)
                    : PinWindow.FromReview(pixels,[],Report);
                AddPin(selected);
                AddPin(other); // An eligible peer must not disappear before a later veto.
                AddPin(peer);
                await UntilText(()=>pins.All(p=>p.IsVisible && p.Bounds.Width>0),"pin-busy layout "+id);
                await peer.CheckBusyPeer(id,selected,other);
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
    internal async Task CheckBusyPeer(string id,PinWindow selected,PinWindow other)
    {
        void Verify(bool ok,string step)=>Check(ok,"F04-14 "+id+" "+step);
        void Refuse(string step,bool menu=false)
        {
            if (menu)
            {
                selected.solo.IsChecked=true; // MenuItem toggles before Click.
                selected.solo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            else selected.TransformPress(Key.V);
            Verify(IsVisible && other.IsVisible && selected.IsVisible && !selected.solo.IsChecked &&
                !SessionOwner!.IsSoloPin(selected) && !GroupHidden && !other.GroupHidden,step);
        }
        if (id=="live")
        {
            Refuse("pending source is not hidden or cancelled");
            Verify(waitingForLive && !IsLive,"pending session unchanged");
            await using var cast=new BusyCast();
            var follow=Follow(cast,new PixelRect(0,0,320,180),new PixelSize(320,180));
            try
            {
                Refuse("shared peer prevents partial solo",true);
                Verify(IsLive && !follow.IsCompleted && stopLive.IsVisible,"stream is still visible and stoppable");
            }
            finally { StopLive(); await follow.WaitAsync(TimeSpan.FromSeconds(2)); }
            return;
        }
        if (id=="dialog")
        {
            RequestDiscard();
            Window? Confirm()=>OwnedWindows.SingleOrDefault(w=>w.IsVisible && w.Title=="销毁贴图");
            await UntilText(()=>Confirm()!=null,"owned discard confirmation");
            var prompt=Confirm()!;
            try
            {
                Refuse("pending confirmation prevents partial solo",true);
                Verify(prompt.Owner==this && prompt.IsVisible && confirmingDiscard,"confirmation remains attached");
                Press(prompt.GetVisualDescendants().OfType<Button>().Single(b=>b.IsCancel));
                await UntilText(()=>!confirmingDiscard,"discard cancelled");
                Verify(IsVisible && !prompt.IsVisible && !exiting,"cancel leaves editing available");
            }
            finally { if (prompt.IsVisible) prompt.Close(false); }
            return;
        }

        using var pointer=new Pointer(853,PointerType.Mouse,true);
        var host=(Grid)((Border)Content!).Child!;
        UpdateLayout();
        Point At(double x,double y)
        {
            var area=PictureBounds();
            return host.TranslatePoint(new Point(area.X+area.Width*x,area.Y+area.Height*y),this)!.Value;
        }
        void Start(Point point,bool right=false)=>host.RaiseEvent(new PointerPressedEventArgs(host,pointer,this,point,1,
            new(right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton,
                right?PointerUpdateKind.RightButtonPressed:PointerUpdateKind.LeftButtonPressed),0,1));
        void Move(Point point,bool right=false)=>host.RaiseEvent(new PointerEventArgs(PointerMovedEvent,host,pointer,this,point,2,
            new(right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
        void End(Point point,bool right=false)=>host.RaiseEvent(new PointerReleasedEventArgs(host,pointer,this,point,3,
            new(0,right?PointerUpdateKind.RightButtonReleased:PointerUpdateKind.LeftButtonReleased),0,
            right?MouseButton.Right:MouseButton.Left));
        var a=At(.16,.19);
        var b=At(.78,.72);
        TransformPress(Key.Space);
        await UntilText(()=>palette?.IsOpen==true && palette.Child?.IsVisible==true,"pin-busy palette");
        if (id=="drag")
        {
            ChooseTool(PinTool.Box);
            Start(a);
            Move(b);
            Refuse("held pen prevents partial solo");
            Verify(pointer.Captured==host && pen==pointer && draft.Count==2 && Editing,"pen keeps capture and draft");
            End(b);
            Verify(marks.Length==1 && marks[0].Tool==PinTool.Box && pen==null,"pending stroke commits once");
            TransformPress(Key.Space);
            Start(a,true);
            Move(b,true);
            Refuse("held crop prevents partial solo",true);
            Verify(pointer.Captured==host && cropping?.Pointer==pointer && selection!.IsVisible,"crop keeps capture and outline");
            End(b,true);
            Verify(cropping==null && effects.Crop!=null && marks.Length==1,"pending crop commits without losing ink");
            return;
        }

        ChooseTool(PinTool.Polyline);
        Start(a); End(a); Start(b); End(b);
        var points=vertices.ToArray();
        var bar=palette!;
        var panel=bar.Child;
        bar.HorizontalOffset=-18;
        bar.VerticalOffset=13;
        Verify(points.Length==2 && !CanHideForSolo && CanSuspendForSolo,"open draft is suspendable only for temporary solo");
        selected.TransformPress(Key.Space);
        await UntilText(()=>selected.Editing,"selected pin editing");
        selected.TransformPress(Key.V);
        Verify(selected.Editing && selected.solo.IsChecked && !IsVisible && !bar.IsOpen && !other.IsVisible && !GroupHidden,
            "editing pin can isolate without leaving peer palette behind");
        selected.TransformPress(Key.V);
        await UntilText(()=>IsVisible && bar.IsOpen && bar.Child?.IsVisible==true,"resumed peer palette");
        Verify(selected.Editing && !selected.solo.IsChecked && panel==bar.Child &&
            bar.HorizontalOffset==-18 && bar.VerticalOffset==13 && tool==PinTool.Polyline && points.SequenceEqual(vertices),
            "same palette, offset, tool and uncommitted vertices survive");
        TransformPress(Key.Enter);
        Verify(marks.Length==1 && marks[0].Tool==PinTool.Polyline && undo.Count==1,
            "resumed draft finishes as a single undoable mark");
        selected.TransformPress(Key.V);
        selected.ExitSession(false);
        await UntilText(()=>IsVisible && Editing,"solo owner closed");
        TransformPress(Key.Z,KeyModifiers.Control);
        Verify(undo.Count==0 && redo.Count==1 && marks.Length==0 && bar.Child==panel,
            "closing solo owner restores editor and undo history");
    }

    private sealed class BusyCast : ILiveWindow
    {
        public CancellationToken Revoked => CancellationToken.None;
        public Task<SKBitmap?> Read(bool first,CancellationToken cancel)=>Task.FromResult<SKBitmap?>(null);
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
#endif
