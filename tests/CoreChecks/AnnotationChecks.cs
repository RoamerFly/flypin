using System.Text.Json;
using FlyPin.Core;

internal static class AnnotationChecks
{
    // Match the editor's derived record without requiring a UI or graphics device.
    private sealed record Layer(PinTool Tool, uint Color, int Width, MarkPoint[] Points)
        : AnnotationData(Tool, Color, Width, Points);

    internal static void Run()
    {
        const string old = """
            {"Tool":15,"Color":16777215,"Width":4,"Points":[{"X":1.5,"Y":2},{"X":8,"Y":9}]}
            """;
        var curve = JsonSerializer.Deserialize<Layer>(old)!;
        if (curve.Tool != PinTool.Curve || !curve.HasNodes || curve.Factor != 2 ||
            !AnnotationData.ValidLayers([curve], 10, 10) || curve.Points[0].X != 1.5f)
            throw new InvalidOperationException("Legacy annotation decoding failed");
        var json = JsonSerializer.SerializeToElement(curve);
        if (json.GetProperty("Tool").GetInt32() != 15 || json.GetProperty("Factor").GetInt32() != 2 ||
            json.EnumerateObject().Count() != 5)
            throw new InvalidOperationException("Unexpected pin.json schema");
        var moved = curve with { Points = curve.MovedPoints(-8, 8, 10, 10, 0) };
        if (moved.Points[0] != new MarkPoint(0, 10) || moved.Points[1] != curve.Points[1] ||
            curve.Points[0] != new MarkPoint(1.5f, 2) || !ReferenceEquals(curve.MovedPoints(0, 0, 10, 10), curve.Points))
            throw new InvalidOperationException("Annotation node edit corrupted undo data");

        var label = new PinLabel("AA", 96, 5, 1, 2, 45);
        var badge = curve with { Tool = PinTool.Number, Label = label };
        var saved = JsonSerializer.Deserialize<AnnotationData>(JsonSerializer.Serialize(badge))!;
        if (saved.Label != label || !saved.IsValid(10, 10) || !saved.BlackContrast ||
            PinLabel.Sequence(27, 1) != "AA" || PinLabel.Sequence(52, 2) != "az" ||
            !label.Corners(new(10, 15), 8, 6, true).SequenceEqual([new MarkPoint(7, 11), new MarkPoint(13, 19)]))
            throw new InvalidOperationException("Label round trip, sequence or orientation mismatch");
        if ((badge with { Tool = PinTool.Watermark }).LabelOpacity != .45 ||
            (curve with { Tool = PinTool.Cover }).StrokeArgb != 0xffffffffu ||
            (curve with { Tool = PinTool.Highlight }).StrokeArgb != 0x60ffffffu ||
            (curve with { Tool = PinTool.HighlightBox }).StrokeArgb != 0x5effffffu)
            throw new InvalidOperationException("Annotation opacity changed");

        if ((badge with { Label = label with { Size = 97 } }).IsValid(10, 10) ||
            (badge with { Label = null }).IsValid(10, 10) ||
            (curve with { Tool = PinTool.Select }).IsValid(10, 10) ||
            (curve with { Tool = (PinTool)18 }).IsValid(10, 10) ||
            (curve with { Points = [new(float.NaN, 0), new(1, 1)] }).IsValid(10, 10) ||
            AnnotationData.ValidLayers([curve], 7, 10))
            throw new InvalidOperationException("Invalid annotation accepted");
    }
}
