using FlyPin.Core;

internal static class GeometryChecks
{
    internal static void Run()
    {
        PixelBox[] screens = [new(0, 40, 400, 220), new(-400, 0, 400, 220)];
        if (PixelBox.Bounds(screens) != new PixelBox(-400, 0, 800, 260) ||
            !new PixelBox(-80, 60, 160, 80).CoveredBy(screens) ||
            new PixelBox(-80, 39, 160, 80).CoveredBy(screens) ||
            new PixelBox(-80, 141, 160, 80).CoveredBy(screens))
            throw new IOException("Misplaced selection in staggered desktop");

        var retina = new PixelTransform(-400, 0, 400, 220, 800, 440);
        if (retina.X(-250) != 300 || retina.Y(60) != 120 ||
            retina.Snap(new(-410, 5, 70, 100), new(10, 0, 300, 200)) != new PixelBox(10, 10, 110, 190))
            throw new IOException("Retina origin or parent clipping");
        var map = new PixelTransform(0.25, 30, 640, 360, 1000, 675);
        var left = map.Drag(333, 390, -50, 0);
        var right = map.Drag(333, 30, double.MaxValue, 800);
        if (left.Right != right.X || left.Width + right.Width != 1000 ||
            left.Height != 675 || right.Height != 675 ||
            !PixelTransform.SampleIndices(3, 5).SequenceEqual([0, 0, 1, 2, 2]))
            throw new IOException("Rounding at shared edges or sampling");

        var area = new PixelBox(80, 80, 160, 80);
        var frame = new PixelExtent(320, 240);
        var ratio = new PixelExtent(160, 80);
        if (SelectionGeometry.Drag(area, frame, 700, 400, 1, 1, ratio) != new PixelBox(80,80,240,120) ||
            SelectionGeometry.Drag(area, frame, -600, -600, -1, -1, ratio) != new PixelBox(0,40,240,120) ||
            SelectionGeometry.Drag(area, frame, 60, 0, 1, 0, ratio) != new PixelBox(80,65,220,110) ||
            SelectionGeometry.Drag(area, frame, int.MaxValue, int.MinValue, 0, 0, null) != new PixelBox(160,0,160,80))
            throw new IOException("Aspect ratio, opposite anchor or drag limits");
    }
}
