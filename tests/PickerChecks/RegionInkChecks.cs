using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private static void CheckMediaDesktop(RenderTargetBitmap frame)
    {
        static void Check(bool ok, string step)
        {
            if (!ok) throw new IOException("Selection ink: " + step);
        }

        var first = new PixelRect(-1920,-180,1920,1080);
        var second = new PixelRect(0,0,2560,1440);
        var desktop = DesktopCapture.Combined([first,second]);
        Check(PickerDisplay(second,desktop,true,desktop.Size) == desktop &&
            PickerDisplay(second,desktop,false,second.Size) == second, "virtual desktop and single-screen geometry");
        var unionRect = new Rect(0,0,desktop.Width/1.5,desktop.Height/1.5);
        Check(ToPixels(unionRect,desktop.Size,new Point(0,0),unionRect.BottomRight) ==
            new PixelRect(0,0,4480,1620), "DPI virtual desktop physical bounds");
        PixelRect[] monitors = [new(0,0,1920,1080),new(1920,180,2560,1440)];
        Check(BestMonitor(monitors,new PixelRect(1800,300,380,200)) == monitors[1], "cross-monitor center");
        var multi = new RegionPicker(frame,_ => {},desktop.Size) { combinedDisplay = true,
            monitorAreas = monitors, regionAction = _ => {}, recalled = new PixelRect(100,140,1000,480) };
        Check(multi.CanStartMedia,"single physical display within virtual desktop");
        multi.recalled = new PixelRect(1800,300,380,200);
        Check(!multi.CanStartMedia && !multi.CanStartScroll,"unmapped desktop refuses both media routes");
        multi.physicalBounds=desktop;
        Check(!multi.CanStartMedia && multi.CanStartScroll==(!OperatingSystem.IsMacOS() && !DesktopCapture.UsesPortal),
            "only direct Windows and X11 scrolling permits a fully covered seam");
        multi.recalled = new PixelRect(1800,120,380,200);
        Check(!multi.CanStartScroll,"a gap in the virtual desktop must not enter long capture");
    }

    internal static void CheckRegionInk(RenderTargetBitmap frame)
    {
        CheckMediaDesktop(frame);
        static void Check(bool ok, string step)
        {
            if (!ok) throw new IOException("Selection ink: " + step);
        }
        // Reverse drag in a letterboxed view at 150%. The ink layer must be
        // sized in image pixels and must not include the desktop offset.
        var region = ToPixels(new Rect(12, 20, 320, 200), new PixelSize(480, 300),
            new Point(172, 120), new Point(44, 40));
        Check(region == new PixelRect(48, 30, 192, 120), "scaled region");
        var ink = new RegionInk(region.Size) { Tool = PinTool.Box };
        Check(ink.Begin(new(-3, -5)) && ink.End(new(222, 121)) &&
            ink.Marks[0].Points.SequenceEqual(new MarkPoint[] { new(0, 0), new(192, 120) }), "clamped edges");
        Check(ink.Undo() && ink.Marks.Length == 0, "remove edge fixture");

        ink.Tool = PinTool.Arrow;
        ink.Width = 4;
        Check(ink.Begin(new(12, 16)) && ink.Move(new(176, 16)) &&
            ink.Marks.Length == 0 && ink.Preview.Length == 1, "draft isolation");
        Check(ink.End(new(176, 16)) && !ink.CanRedo && !ink.Active, "commit replaces redo branch");
        var original = ink.Marks;
        ink.Tool = PinTool.Select;
        Check(ink.Begin(new(32, 16)) && ink.End(new(36, 24)) && ink.Selected == 0, "drag arrow");
        Check(ink.Marks[0].Points[0] == new MarkPoint(16, 24) &&
            original[0].Points[0] == new MarkPoint(12, 16), "immutable history");
        ink.Color = 0xffe32412;
        ink.Width = 6;
        Check(ink.Nudge(999, 0) && ink.Marks[0].Points[^1].X == 192 &&
            ink.Marks[0].Points[0].X == 28 && ink.Undo(), "bounded movement without stretching");

        ink.Tool = PinTool.Mosaic;
        ink.Width = 12;
        Check(ink.Begin(new(12, 40)) && ink.End(new(47, 73)), "mosaic");
        Check(ink.AddText(new(72, 50), "v1") && !ink.AddText(new(72, 50), "   "), "add text");
        ink.Tool = PinTool.Select;
        Check(ink.Begin(new(73, 51)), "select text");
        ink.End(new(73, 51));
        Check(ink.SetText("v2") && ink.Undo() && ink.Marks[^1].Label?.Text == "v1" &&
            ink.Redo() && ink.Marks[^1].Label?.Text == "v2", "edit and restore text");
        Check(ink.Begin(new(73, 51)) && ink.End(new(77, 55)) &&
            ink.Marks[^1].Points[0] == new MarkPoint(76, 54), "move text");
        Check(ink.Delete() && ink.Marks.Length == 2 && ink.Undo(), "restore deleted label");

        using var pixels = new SKBitmap(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        pixels.Erase(SKColors.White);
        pixels.SetPixel(18, 46, SKColors.Blue);
        using var rendered = EditorInkRenderer.Render(pixels, ink.Marks);
        Check(rendered.GetPixel(40, 24) == new SKColor(227, 36, 18) &&
            rendered.GetPixel(40, 16) == SKColors.White && rendered.GetPixel(162, 29) != SKColors.White,
            "recolored arrow shaft and head at moved coordinates");
        Check(rendered.GetPixel(12, 40) == SKColors.Blue && rendered.GetPixel(23, 51) == SKColors.Blue &&
            rendered.GetPixel(24, 51) == SKColors.White && pixels.GetPixel(12, 40) == SKColors.White &&
            pixels.GetPixel(40, 24) == SKColors.White, "mosaic sample, boundary and unmodified original");
        Check(Enumerable.Range(54, 60).Any(y =>
            Enumerable.Range(76, 110).Any(x => rendered.GetPixel(x, y) != SKColors.White)), "visible label");

        ink.Tool = PinTool.Cover;
        Check(ink.Begin(new(20, 12)) && ink.End(new(70, 34)), "overlapping cover");
        ink.Tool = PinTool.Erase;
        Check(ink.Begin(new(32, 24)) && ink.Preview.Length == 3 && ink.Cancel() && ink.Marks.Length == 4,
            "cancel erase");
        Check(ink.Begin(new(32, 24)) && ink.End(new(48, 24)) && ink.Marks.Length == 3 &&
            ink.Marks[0].Tool == PinTool.Arrow && ink.Undo() && ink.Marks.Length == 4,
            "single erase gesture keeps underlying layer");
        MarkPoint[] points = [new(65,60),new(90,30),new(120,60)];
        foreach (var tool in new[] { PinTool.Curve, PinTool.Polyline })
        {
            ink.Tool = tool;
            foreach (var pt in points) Check(ink.AddNode(pt), "add node");
            ink.PreviewNode(new(150,36));
            Check(ink.Preview[^1].Points.Length == 4 && ink.FinishPath() &&
                ink.Marks[^1].Points.SequenceEqual(points), "finish multi-point path without ghost");
            ink.Tool = PinTool.Select;
            Check(ink.Begin(points[1]),"select path before dragging a node");
            ink.End(points[1]);
            Check(ink.Begin(points[1]) && ink.End(new(92,38)) &&
                ink.Marks[^1].Points[1] == new MarkPoint(92,38) && ink.Marks[^1].Points[0] == points[0],
                "edit one node only");
        }
        var shifted = ink.InRegion(new PixelRect(27,16,128,96));
        Check(!shifted[0].Valid(new PixelSize(128,96)) && shifted[0].Points[0] == new MarkPoint(-11,8),
            "desktop anchored vectors");
        using var cropped = new SKBitmap(128,96,SKColorType.Bgra8888,SKAlphaType.Premul);
        cropped.Erase(SKColors.White);
        using var clipped = RenderSelection(cropped, shifted);
        Check(clipped.GetPixel(66,8) == new SKColor(227,36,18) && cropped.GetPixel(66,8) == SKColors.White,
            "clipped marks keep geometry and do not change source pixels");
        ink.Begin(new(50,55));
        ink.Load(original);
        Check(!ink.Active && !ink.DrawingPath && ink.Selected < 0 && !ink.CanUndo && !ink.CanRedo &&
            ink.Marks.Length == original.Length && ink.Marks[0].Points != original[0].Points, "fresh workbench state");
        var actions = new List<RegionAction>();
        PixelRect? result = null;
        var picker = new RegionPicker(frame,r => result = r)
        {
            Focusable = true, primary = RegionAction.Copy, regionAction = actions.Add,
            toolbarOnRelease = true, recalled = region
        };
        picker.Measure(new Size(640,480));
        picker.Arrange(new Rect(0,0,640,480));
        Check(picker.Child is { IsVisible: true } && result == null && picker.KeepSelection(KeyModifiers.None) &&
            !picker.KeepSelection(KeyModifiers.Shift), "default selection and Shift");
        Check(picker.ChooseAction(RegionAction.Arrow) && picker.inkMode && result == null &&
            actions.Count == 0 && picker.ink?.Tool == PinTool.Arrow, "arrow stays on selection");
        var active = picker.ink!;
        Check(active.Begin(new(56,60)) && active.End(new(192,60)), "draw on source");
        Check(picker.ChooseAction(RegionAction.Undo) && active.Marks.Length == 0 && active.Redo(),
            "toolbar undo and redo");
        picker.recalled = new PixelRect(60,50,150,100);
        Check(active.InRegion(picker.recalled.Value)[0].Points[0] == new MarkPoint(-4,10), "selection moved under ink");
        using var preview = new RenderTargetBitmap(frame.PixelSize);
        using (var dc = preview.CreateDrawingContext()) picker.Render(dc);
        active.Tool = PinTool.Mosaic;
        Check(active.Begin(new(52,53)) && active.End(new(190,100)), "draw mosaic on source");
        using (var dc = preview.CreateDrawingContext()) picker.Render(dc);
        picker.ReleasePreview();
        picker.snapPixels = cropped;
        picker.hasPointer = true;
        picker.cursor = new Point(22,22);
        Check(picker.CursorColor() == "#FFFFFF" && picker.CursorColor(true) == "rgb(255, 255, 255)", "source color sampling");
        bool Press(Key key, KeyModifiers mods) => picker.HandleActionKey(new KeyEventArgs {
            RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = mods });
        Check(Press(Key.Enter,KeyModifiers.None) && actions[^1] == RegionAction.Copy &&
            result == picker.recalled, "Enter copies");
        picker.primary = RegionAction.Ask;
        Check(Press(Key.Enter,KeyModifiers.None) && actions[^1] == RegionAction.Ask, "Enter sends to question draft");
        Check(Press(Key.S,KeyModifiers.Control) && actions[^1] == RegionAction.Save, "Ctrl+S opens Save");
        Check(Press(Key.P,KeyModifiers.Control) && actions[^1] == RegionAction.Print, "Ctrl+P prints");
        Check(Press(Key.S,KeyModifiers.Control | KeyModifiers.Shift) &&
            actions[^1] == RegionAction.QuickSave, "Ctrl+Shift+S quick save");
        picker.recalled = null;
        Check(!Press(Key.Enter,KeyModifiers.None) && picker.ink == null, "empty Enter ignored");
        Console.WriteLine("PASS selection ink, scaled bounds, editing, undo/redo and composite pixels");
    }
}
