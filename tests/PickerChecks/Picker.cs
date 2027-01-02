using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Render only a synthetic bitmap. No screen access, hotkeys or real profiles.
    [STAThread]
    public static int Main()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-Selection-");
        try
        {
            Portable.Data = temp.FullName;
            AppBuilder.Configure<Program>().UsePlatformDetect().SetupWithoutStarting();
            if (Environment.GetEnvironmentVariable("FLYPIN_PICKER_CASE")=="media-desktop")
            {
                using var sample = new RenderTargetBitmap(new PixelSize(640,480));
                CheckMediaDesktop(sample);
                Console.WriteLine("PASS media desktop permissions at visible seam, unmapped frame and monitor gap");
                return 0;
            }
            var prefs = new CaptureGuideSettings(GuideMode: 1, GuideThirds: true);
            prefs.Store(temp.FullName);
            var mouse = new SelectionMouseSettings(MiddleClick: SelectionMouseAction.Pin);
            mouse.Store(temp.FullName);
            if (CaptureGuideSettings.Read(temp.FullName) != prefs || SelectionMouseSettings.Read(temp.FullName) != mouse)
                throw new IOException("Selection settings changed");
            var layout = RegionToolbarSettings.Defaults;
            layout.Items[1] = layout.Items[1] with { Place = RegionButtonPlace.More };
            layout.Items[4] = layout.Items[4] with { Place = RegionButtonPlace.Hidden };
            layout.Store(temp.FullName);
            using var bitmap = new RenderTargetBitmap(new PixelSize(640, 480));
            using (var dc = bitmap.CreateDrawingContext())
                dc.FillRectangle(Brushes.DimGray, new Rect(0,0,640,480));
            var picker = new RegionPicker(bitmap, _ => {}) {
                Focusable = true, guides = prefs, hasPointer = true, cursor = new Point(170,170),
                regionAction = _ => {}, toolbar = RegionToolbarSettings.Read(temp.FullName),
                recalled = new PixelRect(100,130,320,190)
            };
            picker.Measure(new Size(640,480));
            picker.Arrange(new Rect(0,0,640,480));
            if (picker.Child is not Border { Child: SelectionButtons buttons } || buttons.Children.OfType<Button>().Count() != 16 ||
                buttons.Children[0] is not Button { Content: Avalonia.Controls.Shapes.Path })
                throw new IOException("Toolbar placement changed");
            using var output = new RenderTargetBitmap(bitmap.PixelSize);
            using (var dc = output.CreateDrawingContext()) picker.Render(dc);
            picker.SyncToolbar(layout with { TextButtons = true });
            if (picker.Child is not Border { Child: SelectionButtons labels } || labels.Children[0] is not Button { Content: "矩形" })
                throw new IOException("Missing text buttons");
            picker.Measure(new Size(640,480));
            picker.Arrange(new Rect(0,0,640,480));
            using var stack = new Layers(_ => {});
            stack.Push(picker, _ => {}, _ => {});
            stack.AcceptLayer();
            var pixels = stack.Selected ?? throw new IOException("Missing nested frame");
            if (pixels.GetPixel(176,170) == pixels.GetPixel(176,180) ||
                pixels.GetPixel(170,210) != pixels.GetPixel(187,210))
                throw new IOException("Cross cursor lost or guides leaked into snapshot");
            CheckRegionInk(bitmap);
            Console.WriteLine("PASS picker preferences, mixed toolbar, guides and nested cursor");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { temp.Delete(true); }
    }
}
