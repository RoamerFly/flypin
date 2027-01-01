using FlyPin.Core;

internal static class ShapeChecks
{
    internal static void Run()
    {
        foreach (var text in new[] { "1:80:40", "2:4:4:0:0:2:4:4:0", "3:4:4:0:0:4:4:4:0",
            "4:80:40:0:0:40:40:20:0:50:40:70:0:80:40" })
            if (ShapeData.Decode(text).Encode() != text)
                throw new InvalidOperationException("Shape metadata changed during a round trip");

        foreach (var text in new[] { "0:80:40", "1:1:90", "1:1000001:90", "1:4:4:1:2", "2:4:4:0:0:2:2",
            "3:4:4:0:0:2:2:8:2", "4:4:4:0:0", "4:4:4:0:0:0:4", "4:4:4:1:3:3:2", "5:4:4" })
            if (ShapeData.IsValid(text)) throw new InvalidOperationException("Invalid shape accepted");

        string limit = "3:4:4" + string.Concat(Enumerable.Repeat(":0:0:4:4", ShapeData.MaxPoints / 2));
        if (ShapeData.Decode(limit).Points.Length != ShapeData.MaxPoints || ShapeData.IsValid(limit + ":3:1"))
            throw new InvalidOperationException("Shape vertex limit mismatch");
        try
        {
            new ShapeData(CaptureShapeMode.Blocks, 4, 4, [new(0, 0), new(5, 4)]).Encode();
            throw new InvalidOperationException("Out-of-bounds shape persisted");
        }
        catch (IOException) { }
    }
}
