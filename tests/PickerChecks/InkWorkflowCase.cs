using Avalonia.Input;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal async Task CheckEraserGesture(CancellationToken stop)
    {
        while (!IsVisible || PictureBounds().Width <= 0) await Task.Delay(20, stop);
        void KeyPress(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
            RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = modifiers, RoutedEvent = InputElement.KeyDownEvent });
        KeyPress(Key.D8);
        if (tool != PinTool.Erase) throw new IOException("Eraser shortcut");
        var initial = marks;
        var middle = OnPin(new(135, 85));
        BeginErase(middle);
        EndErase(middle);
        if (marks.Length != 4 || marks[1] != initial[1] || marks.Contains(initial[2]))
            throw new IOException("Single click did not target just the top layer");
        KeyPress(Key.Z, KeyModifiers.Control);

        var start = OnPin(new(25, 85));
        var end = OnPin(new(295, 85));
        BeginErase(start);
        SweepErase(end);
        if (marks != initial || eraser == null || !eraser.Hits.SetEquals([0, 2, 3]))
            throw new IOException("Incorrect pending erase across a sparse drag");
        InkKey(new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent });
        if (eraser != null || marks != initial || undo.Count != 0)
            throw new IOException("Cancelled erase changed the original layers");

        BeginErase(start);
        EndErase(end);
        if (marks.Length != 2 || marks[0] != initial[1] || marks[1].Label?.Text != "1" || undo.Count != 1)
            throw new IOException("Multi-erase did not preserve hidden layers and renumber");
        KeyPress(Key.Z, KeyModifiers.Control);
        if (marks != initial || marks[4].Label?.Text != "2") throw new IOException("Undo did not restore all layers");
        KeyPress(Key.Y, KeyModifiers.Control);
        KeyPress(Key.D7);
        activeMark = 0;
        draft.Add(middle);
        CompleteMove(OnPin(new(175, 90)), KeyModifiers.Alt | KeyModifiers.Shift);
        CancelStroke();
        if (marks.Length != 3 || marks[0] != initial[1] || marks[2].Points[0] != new MarkPoint(160, 65))
            throw new IOException("Alt+Shift copy did not follow the visible axis");
        KeyPress(Key.Z, KeyModifiers.Control);
        KeyPress(Key.D3);
        NextArrowStyle();
        var arrow = InkStroke([new(40, 70), new(220, 110)]);
        CommitInk([..marks, arrow]);
        activeMark = marks.Length - 1;
        NextArrowStyle();
        if (arrow.Tool != PinTool.Arrow || arrow.ArrowStyle != 1 || marks[^1].ArrowStyle != 2)
            throw new IOException("New and selected arrow styles");
        KeyPress(Key.Z, KeyModifiers.Control);
        KeyPress(Key.Z, KeyModifiers.Control);
        KeyPress(Key.Enter, KeyModifiers.Control);
    }
}

public partial class SaveWindow
{
    internal async Task<string> CheckInkWorkflow(string directory, CancellationToken stop)
    {
        using var image = new SKBitmap(320, 180, SKColorType.Bgra8888, SKAlphaType.Premul);
        image.Erase(SKColors.White);
        static PinMark Badge(int x, int y, string number) => new(PinTool.Number, 0xff20334a, 2,
            [new(x, y), new(x, y)]) { Label = new(number, 14, 0, 0, 0, 45) };
        var lower = new PinMark(PinTool.Cover, 0xff005c43, 2, [new(120, 65), new(150, 105)]);
        PinMark[] original = [Badge(60, 85, "1"), lower, lower with { Color = 0xff702a24 },
            new(PinTool.Pen, 0xff107ac8, 2, [new(220, 45), new(220, 130)]), Badge(230, 30, "2")];
        var editor = new PinWindow(CopyInkBase(image), Report);
        var task = editor.EditForSave(this, original, new PinTransform(1, true, false, false, 0, new(10, 10, 160, 300)));
        try
        {
            await editor.CheckEraserGesture(stop);
            var result = await task.WaitAsync(stop);
            if (result is not { Length: 2 } || result[0] != lower || result[1].Label?.Text != "1" ||
                original[4].Label?.Text != "2") throw new IOException("Eraser redo or editor handoff");
        }
        finally { if (editor.IsVisible) editor.Close(); }
        return "rotated mirrored crop, topmost click, erase sweep, cancel, undo/redo, renumber, constrained copy and arrow styles";
    }
}
