using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckToolbarContour(IClassicDesktopStyleApplicationLifetime app)
    {
        string[] all=["day","fractional"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_CONTOUR")?.Split(',') ?? all;
        if (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || app.Windows.Any(w=>w.IsVisible))
            throw new IOException("Requires isolated picker and a known contour case");

        // Same fixture and 96-DPI coordinates as ToolbarStyleCase's reference.
        // 5aa87bb CaptureInk.cs:19, SelectionRefresh.cs:105, Aurora.cs DrawGlyph.
        // old-picker.png is a comparison target only, never the source image.
        var path=Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE");
        using Bitmap sample=!string.IsNullOrEmpty(path) ? new Bitmap(path) :
            new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        (RegionAction Kind,int X,string Help,string Ink)[] cells=[
            (RegionAction.Pen,359,"画笔（再次点击可调整选区）","#152F2A"),
            (RegionAction.Refresh,798,"刷新（F5）","#506B62")];
        foreach (var id in selected)
        {
            double scale=id=="day" ? 1 : 1.25;
            var size=new PixelSize((int)(1024*scale),(int)(544*scale));
            var picker=new RegionPicker(sample,_=>throw new IOException("Unexpected contour output")) {
                Focusable=true,picked=_=>{},regionAction=_=>{},primary=RegionAction.Copy,
                recalled=new PixelRect(61,100,873,295)
            };
            var surface=picker.Surface();
            var window=new Window { RequestedThemeVariant=ThemeVariant.Light,
                Width=1024,Height=544,WindowDecorations=WindowDecorations.None };
            Control scene=window;
            if (id=="day") window.Content=surface;
            else
            {
                // At 120 dpi the offscreen target placed the toolbar at 1.25²
                // while the selection was at 1.25. Scale the whole live vector
                // tree just once. Canvas lets the scene exceed the host size.
                surface.Width=1024;
                surface.Height=544;
                scene=new Viewbox { Width=size.Width,Height=size.Height,Stretch=Stretch.Uniform,Child=surface };
                window.Content=new Canvas { Children={scene} };
            }
            window.Show();
            try
            {
                picker.UpdateActionBar();
                await Task.Delay(190);
                window.UpdateLayout();
                using var target=new RenderTargetBitmap(size,new Vector(96,96));
                target.Render(scene);
                var name="toolbar-contour-"+(int)(100*scale)+".png";
                var file=Path.Combine(Root,name);
                target.Save(file,new PngBitmapEncoderOptions());
                using var pixels=SKBitmap.Decode(file);
                foreach (var cell in cells)
                {
                    var button=picker.toolButtons[cell.Kind];
                    var middle=button.TranslatePoint(new Point(17,17),scene) ?? throw new IOException("Detached icon");
                    Check(!picker.inkMode && !picker.Dark && button.Tag is RegionAction kind && kind==cell.Kind &&
                        button.IsVisible && button.IsEnabled==(cell.Kind==RegionAction.Pen) &&
                        button.Bounds.Size==new Size(34,34) && Math.Abs(middle.X-cell.X*scale)<=.5 && Math.Abs(middle.Y-426*scale)<=.5 &&
                        AutomationProperties.GetHelpText(button)==cell.Help &&
                        button.Content is Avalonia.Controls.Shapes.Path { Stroke:ISolidColorBrush stroke } icon &&
                        stroke.Color==Color.Parse(cell.Ink) && icon.Data!=null && icon.Bounds.Size==new Size(22,22),
                        $"F01-21 {cell.Kind} {id} real button centre {middle}, button={button.Bounds}, hint and command state");
                    // Retain S45's G<202 mask and 25px cell at 1x. Keep actual
                    // screen pixels at 1.25x for independent contour comparisons.
                    int x0=(int)Math.Round((cell.X-12)*scale),x1=(int)Math.Round((cell.X+13)*scale);
                    int y0=(int)Math.Round(414*scale),y1=(int)Math.Round(439*scale);
                    int left=x1,top=y1,right=x0,bottom=y0,count=0;
                    for (int y=y0;y<y1;y++)
                    for (int x=x0;x<x1;x++)
                    {
                        if (pixels.GetPixel(x,y).Green>=202) continue;
                        left=Math.Min(left,x); right=Math.Max(right,x);
                        top=Math.Min(top,y); bottom=Math.Max(bottom,y); count++;
                    }
                    Check(left>x0 && top>y0 && right<x1-1 && bottom<y1-1 &&
                        right-left>=14*scale && bottom-top>=14*scale,
                        $"F01-21 {name} {cell.Kind} centre {cell.X*scale},{426*scale} ink={count} bounds={left},{top}..{right},{bottom}");
                }
            }
            finally { window.Close(); }
        }
    }
}
