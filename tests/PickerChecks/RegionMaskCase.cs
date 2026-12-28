#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// Keep production crop, masking and annotation composition. Stop before any
// desktop clipboard, archive or editor side effect.
public partial class SaveWindow
{
    internal static SKBitmap ComposeMaskFixture(SKBitmap frame, PixelRect box, CaptureShape? shape, PinMark[] marks)
    {
        using var crop = new SKBitmap();
        if (!frame.ExtractSubset(crop, SKRectI.Create(box.X, box.Y, box.Width, box.Height)))
            throw new IOException("Mask fixture outside frame");
        return RenderSelectedPixels(crop, shape, marks);
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckClassicMasks(IClassicDesktopStyleApplicationLifetime app)
    {
        if (string.IsNullOrEmpty(ClassicDesktopCheck.Root) ||
            Path.GetFullPath(Portable.Data) != Path.GetFullPath(Path.Combine(ClassicDesktopCheck.Root,"env","data")))
            throw new IOException("Detached mask fixture required");
        using var frame = new SKBitmap(960,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        var box = new PixelRect(188,146,320,200);
        frame.SetPixel(box.X+56,box.Y+64,SKColors.Orange);
        string[] labels = ["矩形 / 窗口","椭圆","自由选区","多边形","多区域 / 多窗口"];
        for (int index = 0; index < labels.Length; index++)
        {
            var type = (CaptureShapeMode)index;
            string label = labels[index];
            var actions = new List<RegionAction>();
            CaptureShape? delivered = null;
            PinMark[] marks = [];
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var task = Select(frame,new(0,0,960,640),switchScreen:_=>throw new IOException("Unexpected screen switch"),
                revoked:limit.Token,picked:s=>delivered=s,action:actions.Add,annotated:m=>marks=m);
            Window? host = null;
            try
            {
                while (host == null && !task.IsCompleted)
                {
                    await Task.Delay(15,limit.Token);
                    host = app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
                }
                if (task.IsFaulted) await task;
                var window = host ?? throw new IOException("Selector not opened");
                await Task.Delay(75,limit.Token);
                window.UpdateLayout();
                var p = window.GetVisualDescendants().OfType<RegionPicker>().Single();
                var area = p.ContentRect();
                var root = p.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing mask root");
                using var mouse = new Pointer(610+index,PointerType.Mouse,true);
                Point At(int x,int y) => p.TranslatePoint(new Point(
                    area.X+(x+box.X)*area.Width/frame.Width,area.Y+(y+box.Y)*area.Height/frame.Height),root)!.Value;
                void Down(int x,int y) => p.RaiseEvent(new PointerPressedEventArgs(p,mouse,root,At(x,y),1,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                void Move(int x,int y,bool held=true) => p.RaiseEvent(new PointerEventArgs(PointerMovedEvent,p,mouse,root,
                    At(x,y),2,new PointerPointProperties(held ? RawInputModifiers.LeftMouseButton : 0,PointerUpdateKind.Other),0));
                void Up(int x,int y) => p.RaiseEvent(new PointerReleasedEventArgs(p,mouse,root,At(x,y),3,
                    new PointerPointProperties(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                void KeyPress(Key key,KeyModifiers modifiers=0) => p.RaiseEvent(new KeyEventArgs {
                    RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=modifiers });
                void Click(int x,int y) { Down(x,y); Up(x,y); }
                void Drag(int x,int y,int a,int b) { Down(x,y); Move(a,b); Up(a,b); }

                // Abandon a real partial stroke, vertex or first block instead of
                // preloading the state. The next release cannot commit stale input.
                var digit = (Key)((int)Key.D1+index);
                KeyPress(digit);
                if (type == CaptureShapeMode.Polygon) Click(12,15);
                else if (type == CaptureShapeMode.Blocks) Drag(12,15,68,49);
                else { Down(12,15); Move(68,49); }
                bool started = p.anchor != null || p.vertices.Count != 0;
                KeyPress(Key.Tab);
                Up(68,49);
                Check(started && p.anchor == null && p.vertices.Count == 0 && mouse.Captured == null &&
                    p.recalled == null && p.shape == null && !task.IsCompleted && actions.Count == 0,
                    $"F01-10 {label} draft discarded, late release ignored");
                KeyPress(digit);
                Move(0,0,false);
                CheckHint(p,label,type);

                switch (type)
                {
                    case CaptureShapeMode.Freehand:
                        Down(0,0); Move(320,0); Move(320,80); Move(140,80); Move(140,200); Up(0,200);
                        break;
                    case CaptureShapeMode.Polygon:
                        Click(0,0); Click(320,0); KeyPress(Key.Enter);
                        Check(p.vertices.Count==2 && p.recalled==null && !task.IsCompleted,
                            "F01-11 two-point polygon stays editable, no full-screen fallback");
                        Click(0,200); KeyPress(Key.Enter);
                        break;
                    case CaptureShapeMode.Blocks:
                        Drag(120,200,0,0); Drag(320,200,218,0); KeyPress(Key.Enter);
                        break;
                    default: Drag(320,200,0,0); break;
                }
                await Task.Delay(65,limit.Token);
                window.UpdateLayout();
                Check(p.recalled == box && p.Child?.IsVisible == true && !task.IsCompleted && actions.Count==0 &&
                    (type==CaptureShapeMode.Rectangle ? p.shape == null : p.shape?.Mode==type),
                    $"F01-11 {label} exact bounds, staged toolbar before output");
                p.UseTool(PinTool.Cover);
                var ink = p.ink ?? throw new IOException("Missing selection ink");
                if (!ink.Begin(new(box.X+1,box.Y+114)) || !ink.End(new(box.Right-1,box.Y+166)))
                    throw new IOException("Cover did not cross mask");
                p.RefreshInk();
                var outline = p.shape?.Preview(new Rect(0,0,320,200));
                using var preview = p.ReadSelection(box);
                KeyPress(Key.C,OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
                var selected = await task.WaitAsync(limit.Token);
                Check(selected==box && actions.SequenceEqual([RegionAction.Copy]) && marks.Length==1 &&
                    marks[0].Tool==PinTool.Cover && delivered?.Mode==p.shape?.Mode,
                    $"F01-11 {label} copy delivers the marked crop once");
                using var output = SaveWindow.ComposeMaskFixture(frame,box,delivered,marks);
                bool Inside(int x,int y) => type switch
                {
                    CaptureShapeMode.Ellipse => Math.Pow((x+.5-160)/160,2)+Math.Pow((y+.5-100)/100,2) < 1,
                    CaptureShapeMode.Freehand => x<140 || y<80,
                    CaptureShapeMode.Polygon => (x+.5)/320+(y+.5)/200 < 1,
                    CaptureShapeMode.Blocks => x<120 || x>=218,
                    _ => true
                };
                bool matches = output.Width==320 && output.Height==200 && output.GetPixel(56,64)==SKColors.Orange &&
                    output.Pixels.SequenceEqual(preview.Pixels) && frame.GetPixel(box.X+56,box.Y+140)==SKColors.Teal;
                foreach (int y in new[] {4,40,85,140,195})
                foreach (int x in new[] {0,7,56,119,120,139,140,161,217,218,259,319})
                {
                    var pixel = output.GetPixel(x,y);
                    bool inside = Inside(x,y);
                    matches &= (outline?.FillContains(new(x+.5,y+.5)) ?? true) == inside &&
                        pixel.Alpha == (inside ? 255 : 0) &&
                        (!inside || y!=140 || x<2 || x>317 || pixel != SKColors.Teal);
                }
                Check(matches,$"F01-11 {label} preview, crop offset, opaque covered interior and transparent gaps");
            }
            finally
            {
                if (host?.IsVisible==true) host.Close();
                await task.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
    }


    private static void CheckHint(RegionPicker p,string label,CaptureShapeMode type)
    {
        // Render only the pointer hint on a transparent surface. The exact
        // advance is font-dependent, so measure the expected caption locally.
        var expected = label + (type is CaptureShapeMode.Polygon or CaptureShapeMode.Blocks
            ? "  · Enter 完成" : "") + "  ·  #008080";
        using var target = new RenderTargetBitmap(new(960,640),new Vector(96,96));
        using (var dc = target.CreateDrawingContext()) p.DrawPointerHint(dc);
        using var buffer = new MemoryStream();
        target.Save(buffer,new PngBitmapEncoderOptions());
        using var pixels = SKBitmap.Decode(buffer.ToArray());
        int y = (int)Math.Clamp(p.cursor.Y+22,0,Math.Max(0,p.Bounds.Height-34))+14;
        int width = Enumerable.Range(0,pixels.Width).Count(x=>pixels.GetPixel(x,y).Alpha>0);
        Check(p.mode == type && Modes[(int)type]==label && p.CursorColor()=="#008080" &&
            Math.Abs(width - (Caption(expected,p.InkForeground).Width+16)) <= 4,
            $"F01-10 {label} pointer hint includes swatch and appropriate Enter guidance");
    }
}
#endif
