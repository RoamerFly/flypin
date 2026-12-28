using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckClassicEdges(IClassicDesktopStyleApplicationLifetime app)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var frame = new SKBitmap(1024,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        var box = new PixelRect(200,160,400,200);
        int deliveries = 0;
        var result = Select(frame,new PixelRect(0,0,1024,640),revoked:stop.Token,initial:box,
            picked:_=>deliveries++,action:_=>deliveries++);
        Window? host;
        while ((host = app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域")) == null)
        {
            if (result.IsCompleted) throw new IOException("Missing selector " + await result);
            await Task.Delay(10,stop.Token);
        }
        try
        {
            await Task.Delay(140,stop.Token);
            host.UpdateLayout();
            var p = host.GetVisualDescendants().OfType<RegionPicker>().Single();
            var root = p.GetPresentationSource()?.RootVisual ?? throw new IOException("No picker root");
            using var pointer = new Pointer(583,PointerType.Mouse,true);
            Point Local(int x,int y)
            {
                var area = p.ContentRect();
                return new(area.X+x*area.Width/frame.Width,area.Y+y*area.Height/frame.Height);
            }
            Point At(int x,int y) => p.TranslatePoint(Local(x,y),root)!.Value;
            void Move(Point to,bool held) => p.RaiseEvent(new PointerEventArgs(PointerMovedEvent,p,pointer,root,to,2,
                new PointerPointProperties(held ? RawInputModifiers.LeftMouseButton : 0,PointerUpdateKind.Other),0));
            SKColor Sample()
            {
                var at = Local(380,245);
                using var rendered = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(p.Bounds.Width),
                    (int)Math.Ceiling(p.Bounds.Height)),new Vector(96,96));
                rendered.Render(p);
                using var encoded = new MemoryStream();
                rendered.Save(encoded,new PngBitmapEncoderOptions());
                using var decoded = SKBitmap.Decode(encoded.ToArray());
                return decoded.GetPixel((int)at.X,(int)at.Y);
            }
            p.ink = new RegionInk(p.selectionSize);
            p.ink.Load([new PinMark(PinTool.Cover,0xff000000,1,[new(360,225),new(400,265)])]);
            var marks = p.ink.Marks;
            void Drag(string label,int sx,int sy,int tx,int ty,StandardCursorType grip,PixelRect expected,bool checkInk=false)
            {
                p.recalled = box;
                host.UpdateLayout();
                Point from = At(sx,sy), to = At(tx,ty);
                Move(from,false);
                var icon = GripCursor(grip,host.RenderScaling);
                bool hover = p.Cursor == icon && p.Child?.IsVisible == true;
                p.RaiseEvent(new PointerPressedEventArgs(p,pointer,root,from,1,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                bool held = pointer.Captured == p && p.moving != null && p.Child?.IsVisible == false;
                Move(to,true);
                var during = p.recalled;
                bool dragging = during == expected && p.Cursor == icon && p.Child?.IsVisible == false && pointer.Captured == p;
                if (checkInk)
                    Check(Sample()==SKColors.White,"F01-08 ink canvas hidden while the grip is down");
                p.RaiseEvent(new PointerReleasedEventArgs(p,pointer,root,to,3,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                host.UpdateLayout();
                var bar = p.Child!;
                var bounds = p.SelectionBounds(expected);
                var area = p.ContentRect();
                double top = bounds.Bottom+10;
                if (top+bar.Bounds.Height>area.Bottom) top = bounds.Top-10-bar.Bounds.Height;
                bool released = p.moving == null && pointer.Captured == null && p.recalled == expected &&
                    bar.IsVisible && Math.Abs(bar.Bounds.Top-top)<1.1 && !result.IsCompleted && p.ink.Marks == marks;
                Check(hover && held && dragging && released,
                    $"F01-08 {label} hover={hover} held={held} drag={during} release={p.recalled} toolbar={bar.Bounds.Top:0.##}/{top:0.##}");
                if (checkInk)
                    Check(Sample()==SKColors.Black,"F01-08 original ink visible at the same screen pixel after release");
            }
            // Fixed 1.0.1 rectangles. Deliberately move along both axes for single-edge grips.
            Drag("NW",200,160,174,131,StandardCursorType.TopLeftCorner,new(174,131,426,229),true);
            Drag("NE",600,160,634,147,StandardCursorType.TopRightCorner,new(200,147,434,213));
            Drag("SW",200,360,221,387,StandardCursorType.TopRightCorner,new(221,160,379,227));
            Drag("SE",600,360,615,382,StandardCursorType.TopLeftCorner,new(200,160,415,222));
            Drag("left",200,260,-15,300,StandardCursorType.SizeWestEast,new(0,160,600,200));
            Drag("right",600,260,1050,200,StandardCursorType.SizeWestEast,new(200,160,824,200));
            Drag("top",400,160,363,-52,StandardCursorType.SizeNorthSouth,new(200,0,400,360));
            Drag("bottom",400,360,381,670,StandardCursorType.SizeNorthSouth,new(200,160,400,480));
            Drag("interior",400,260,440,280,StandardCursorType.SizeAll,new(240,180,400,200),true);
            Drag("move past frame",400,260,1150,700,StandardCursorType.SizeAll,new(624,440,400,200));
            Drag("cross opposite corner",200,160,641,390,StandardCursorType.TopLeftCorner,new(598,358,2,2));

            void Nudge(PixelRect from,Key key,KeyModifiers modifiers,PixelRect expected)
            {
                p.recalled = from;
                var e = new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=modifiers };
                p.RaiseEvent(e);
                Check(e.Handled && p.recalled==expected && p.ink.Marks==marks && !result.IsCompleted,
                    $"F01-09 {modifiers} {key} ratio={p.lockedRatio} {from} -> {p.recalled}, expected {expected}");
            }
            PixelRect nw = new(0,0,400,200), se = new(624,440,400,200), min = new(180,170,2,2);
            foreach (var key in new[]{Key.Left,Key.Up,Key.Right,Key.Down})
            {
                var edge = key is Key.Left or Key.Up ? nw : se;
                Nudge(edge,key,KeyModifiers.None,edge);
                Nudge(edge,key,KeyModifiers.Control,edge);
                Nudge(min,key,KeyModifiers.Shift,min);
            }
            p.lockedRatio = box.Size;
            Nudge(box,Key.Up,KeyModifiers.Control,new(199,159,402,201));
            Nudge(box,Key.Down,KeyModifiers.Shift,new(201,160,398,199));
            Nudge(box,Key.Left,KeyModifiers.Shift,new(201,160,399,200));
            Nudge(new(200,0,400,200),Key.Right,KeyModifiers.Control,new(200,0,400,200));
            Drag("locked right",600,260,640,251,StandardCursorType.SizeWestEast,new(200,150,440,220));
            Drag("locked SE",600,360,610,410,StandardCursorType.TopLeftCorner,new(200,160,500,250));
        }
        finally
        {
            if (host.IsVisible) host.Close();
            await result.WaitAsync(stop.Token);
        }
        Check(deliveries==0,"F01-08/09 adjustment never dispatches a capture");
    }
}
