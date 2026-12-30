using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

// Pure composition checks independent of the desktop and its cursor theme.
internal static class ScrollCursorBoundary
{
    private static int Main(string[] args)
    {
        if (args is ["--hotspot"])
        {
            var bounds = new PixelRect(-9,10,30,20);
            (PixelPoint Point,bool Inside)[] edges =
            [
                (new(-9,10),true), (new(20,29),true), (new(-10,14),false), (new(4,9),false),
                (new(21,14),false), (new(0,30),false), (new(21,30),false), (new(0,29),true)
            ];
            foreach (var (point,expected) in edges)
            {
                bool inside = MacPointer.ContainsHotspot(bounds,point);
                if (inside != expected) throw new IOException($"Invalid cursor at {point}");
                Console.WriteLine($"PASS {point} expected={expected} actual={inside} PixelRect.Contains={bounds.Contains(point)}");
            }
            return 0;
        }
        if (args.Length != 0) return 2;
        foreach (bool horizontal in new[] { false, true })
        {
            PixelPoint At(int n) => horizontal ? new(n,9) : new(9,n);
            var hot = new PixelPoint(4,3);
            int offset = horizontal ? hot.X : hot.Y;
            int size = horizontal ? 9 : 7;
            using var pointer = new ScrollPointer(horizontal,finalCanvas:true);
            void Put(int n)
            {
                var cursor = new SKBitmap(9,7);
                cursor.Erase(SKColors.Blue);
                pointer.RememberSample(0,0,80,(At(n-offset),cursor),hot);
            }
            void Check(int length, int? expectedOrigin, string stage)
            {
                using var image = new SKBitmap(horizontal?length:30,horizontal?30:length);
                image.Erase(SKColors.White);
                // Call as the preview and export paths do on a stitched result.
                pointer.Draw(image,allowPartial:true);
                for (int y=0;y<image.Height;y++)
                for (int x=0;x<image.Width;x++)
                {
                    PixelPoint start = At(expectedOrigin ?? 0);
                    bool blue = expectedOrigin.HasValue && x>=start.X && x<start.X+9 && y>=start.Y && y<start.Y+7;
                    if (image.GetPixel(x,y)!=(blue ? SKColors.Blue : SKColors.White))
                        throw new IOException($"{stage} unexpected pixel ({x},{y})");
                }
                Console.WriteLine($"PASS {(horizontal?"horizontal":"vertical")} {stage}");
            }
            Put(60);
            pointer.RememberSample(0,0,60,null);
            Check(60,null,"hotspot on first removed line");
            pointer.RememberSample(0,0,80,null);
            Check(80,null,"regrowth after hotspot removed");
            Put(59);
            pointer.RememberSample(0,0,60,null);
            Check(60,null,"partly clipped, hotspot still in bounds");
            pointer.RememberSample(0,0,80,null);
            Check(80,59-offset,"regrowth with retained hotspot");
            Put(60-size+offset);
            Check(60,60-size,"last complete icon");
            Put(offset-1);
            Check(80,null,"leading edge clipped");
            pointer.RememberSample(0,1,81,null);
            Check(81,0,"prepended exactly one line");
        }
        return 0;
    }
}
