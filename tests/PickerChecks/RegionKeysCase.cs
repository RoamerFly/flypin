using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Run through DesktopCase.targets on an isolated desktop. No global input,
// clipboard, user preferences, or actual desktop pixels are needed.
#if !CLASSIC_NATIVE
public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory,CancellationToken stop)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            !OperatingSystem.IsWindows()) throw new IOException("Requires private Windows desktop");
        Hide();
        await RegionPicker.CheckRestoredKeys(desktop,stop);
        return "F01-08/09/10/11/12/16/17/18/24/37 F02-03/08/20 · M, cursor clip, F5 cancel, shape drafts, 12 nudges, mark anchors, hidden menus";
    }
}

#endif

internal sealed partial class RegionPicker
{
    [DllImport("user32",ExactSpelling=true)] private static extern nint LoadCursorW(nint instance,nint id);

    internal static async Task CheckRestoredKeys(IClassicDesktopStyleApplicationLifetime desktop,CancellationToken stop)
    {
        static void Check(bool ok,string message)
        {
            if (!ok) throw new IOException(message);
        }
        using var frame = new SKBitmap(1024,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        var screen = new PixelRect(0,0,1024,640);
        if (OperatingSystem.IsWindows())
        {
            var cross = LoadCursorW(0,32515);
            var position = new PixelPoint(1,1);
            var clipped = DesktopCapture.ComposePointer(screen,frame,cross,position,true) ?? throw new IOException("missing cursor edge");
            using var part = clipped.Item2;
            Check(clipped.Item1 == default && part.Pixels.Any(p => p != SKColors.Teal) &&
                DesktopCapture.ComposePointer(screen,frame,cross,position,false) == null &&
                frame.GetPixel(1,1) == SKColors.Teal,"cursor clipped incorrectly or changed source");
        }
        using var move = DrawGripCursor(StandardCursorType.SizeAll,32);
        using var nw = DrawGripCursor(StandardCursorType.TopLeftCorner,32);
        using var ne = DrawGripCursor(StandardCursorType.TopRightCorner,32);
        Check(move.GetPixel(16,16).Alpha == 255 && move.GetPixel(16,6).Alpha > 0 &&
              move.GetPixel(6,16).Alpha > 0 && move.GetPixel(0,0).Alpha == 0 &&
              nw.GetPixel(10,10).Alpha > 0 && ne.GetPixel(10,10).Alpha == 0,"cursor geometry");
        var bounds = new Rect(100,100,200,100);
        for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
                Check(HitGrip(new Point(200+100*x,150+50*y),bounds) == (x,y),"grip mismatch");

        var result = Select(frame,screen,picked:_=>{},action:_=>{},desktop:screen,revoked:stop,
            refreshed:bitmap=>bitmap.Dispose());
        Window? Host() => desktop.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
        while (Host() == null && !result.IsCompleted) await Task.Delay(10,stop);
        var host = Host() ?? throw new IOException("picker did not open");
        void Press(Key key,KeyModifiers mods=KeyModifiers.None) =>
            (host.GetVisualDescendants().OfType<RegionPicker>().Single()).RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = mods, RoutedEvent = KeyDownEvent });
        try
        {
            await Task.Delay(90,stop);
            var picker = host.GetVisualDescendants().OfType<RegionPicker>().Single();
            if (!DesktopCapture.UsesPortal)
            {
                var refresh = picker.frameControls ?? throw new IOException("missing frame controls");
                bool initial = RegionToolbarSettings.Read(Portable.Data).IncludeCursor;
                Press(Key.OemTilde);
                Check(refresh.IncludesCursor != initial && RegionToolbarSettings.Read(Portable.Data).IncludeCursor == initial,
                    "pointer toggle changed future captures");
                Press(Key.OemTilde);
                Check(refresh.IncludesCursor == initial,"pointer toggle did not restore");
                Press(Key.F5);
                Check(refresh.Busy && host.Opacity == 0,"refresh did not hide selector");
                Press(Key.Escape);
                Check(!refresh.Busy && host.Opacity == 1 && !result.IsCompleted,"could not interrupt live preview");
            }
            else Check(picker.frameControls==null, "Portal cannot refresh a prior grant");
            Press(Key.M);
            Check(picker.magnify,"M before selection");
            var area = picker.ContentRect();
            picker.cursor = new(area.X+area.Width*.49,area.Y+area.Height*.5);
            picker.monitorAreas = [new(0,0,512,640),new(512,0,512,640)];
            picker.recalled = new(700,120,120,110);
            var monitor = picker.MonitorBounds(area,byPointer:true);
            var lens = picker.LensBounds(monitor);
            Check(monitor.Right <= area.Center.X+.01 && lens.Width == 113 && monitor.Contains(lens.TopLeft) &&
                  lens.Right <= monitor.Right && lens.Bottom <= monitor.Bottom,"lens crossed monitor");
            Press(Key.M);
            Check(!picker.magnify,"M after selection");
            picker.monitorAreas = [];
            picker.recalled = null;
            for (int i = 1; i <= 5; i++)
            {
                Press(Key.Tab);
                Check(picker.mode == (CaptureShapeMode)(i%5) && picker.anchor == null && picker.vertices.Count == 0,"Tab mode " + i);
                if (i == 2)
                {
                    picker.anchor = new(20,20);
                    picker.vertices.Add(new(20,20));
                }
            }
            Press(Key.D5);
            picker.vertices.AddRange([new(30,30),new(60,80),new(140,100),new(160,140)]);
            Press(Key.Back);
            Check(picker.vertices.Count == 2,"multi-region backspace");
            Press(Key.A,KeyModifiers.Control);
            Check(picker.mode == CaptureShapeMode.Rectangle && picker.vertices.Count == 0 && picker.recalled == screen,
                "Ctrl+A left partial shape");
            picker.ResetShape(CaptureShapeMode.Rectangle);
            Press(Key.D4);
            picker.vertices.AddRange([new(100,100),new(400,100),new(400,300),new(250,150)]);
            Press(Key.Back);
            Check(picker.vertices.Count == 3,"polygon backspace");
            Press(Key.Enter);
            Check(picker.recalled == new PixelRect(100,100,300,200) && picker.shape != null && !result.IsCompleted,
                "polygon Enter skipped toolbar");
            using var crop = new SKBitmap(300,200);
            crop.Erase(SKColors.Teal);
            using var mask = picker.shape!.Apply(crop);
            Check(mask.GetPixel(290,10).Alpha == 255 && mask.GetPixel(10,190).Alpha == 0,"polygon alpha");

            picker.ResetShape(CaptureShapeMode.Rectangle);
            var box = new PixelRect(120,120,300,200);
            picker.recalled = box;
            picker.UseTool(PinTool.Arrow);
            var ink = picker.ink ?? throw new IOException("missing canvas");
            Check(ink.Begin(new(150,150)) && ink.End(new(250,250)),"arrow");
            picker.UseTool(PinTool.Select);
            Check(ink.Begin(new(200,200)),"select arrow");
            ink.End(new(200,200));
            Check(ink.Selected == 0,"selected arrow");
            var marks = ink.Marks;
            foreach (var (key,dx,dy) in new[] { (Key.Left,-1,0),(Key.Right,1,0),(Key.Up,0,-1),(Key.Down,0,1) })
            {
                foreach (var modifiers in new[] { KeyModifiers.None,KeyModifiers.Control,KeyModifiers.Shift })
                {
                    picker.recalled = box;
                    Press(key,modifiers);
                    int k = modifiers == KeyModifiers.Control ? 1 : -1;
                    var expected = modifiers == KeyModifiers.None ? new PixelRect(120+dx,120+dy,300,200) :
                        new PixelRect(120+Math.Min(dx,0)*k,120+Math.Min(dy,0)*k,300+Math.Abs(dx)*k,200+Math.Abs(dy)*k);
                    Check(picker.recalled == expected && ink.Marks == marks,"selection nudge " + key + " " + modifiers);
                }
            }
            picker.UseTool(PinTool.Polyline);
            ink.AddNode(new(180,180));
            ink.AddNode(new(240,195));
            ink.PreviewNode(new(250,205));
            Press(Key.M);
            Check(picker.magnify && ink.DrawingPath,"M swallowed by pending stroke");
            Press(Key.Z,KeyModifiers.Control);
            Check(ink.DrawingPath,"undo lost whole path");
            Press(Key.Back);
            Check(!ink.DrawingPath && ink.Marks == marks,"draft undo affected committed marks");
            picker.UseTool(null);
            await Task.Delay(60,stop);
            Check(picker.Child?.IsVisible == true,"toolbar absent");
            Press(Key.Space);
            foreach (bool hidden in new[] { true,false })
            {
                Check(picker.Child!.IsVisible != hidden,"Space");
                if (hidden) Press(Key.F10,KeyModifiers.Shift);
                else Press(Key.Apps);
                await Task.Delay(80,stop);
                Check(picker.moreMenu?.IsOpen == true && picker.Child.IsVisible != hidden,"menu ownership");
                Press(Key.Escape);
                await Task.Delay(60,stop);
                Check(picker.moreMenu?.IsOpen == false && picker.Child.IsVisible != hidden &&
                    !result.IsCompleted && ink.Marks == marks,"Esc closed selector or changed state");
                if (hidden) Press(Key.Space);
            }
        }
        finally
        {
            if (host.IsVisible) host.Close();
            await result.WaitAsync(stop);
        }
    }
}
