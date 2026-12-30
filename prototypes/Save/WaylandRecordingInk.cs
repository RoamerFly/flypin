using Avalonia.Controls;
using Avalonia.Layout;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard
{
    private RecordingInlineInk? sharedTools;
    internal bool InsertingCue => nextClick.HasValue;

    // A Portal stream does not grant the position or stacking order of a
    // foreign surface. Keep the ink in recording pixels on the live preview.
    // The controller hides this board on Close, retaining its marks and undo.
    private Control WaylandBoardTools()
    {
        ClassicCaptureFields.Apply(this);
        sharedTools = new RecordingInlineInk(this);
        sharedTools.Panel.Width = 414;
        AddCues();
        cues.VerticalAlignment = VerticalAlignment.Center;
        Closed += (_,_) => sharedTools.Dispose();
        return new WrapPanel { Children = { sharedTools.Panel, cues } };
    }

    internal void SelectBoardBrush(PinTool mode,uint argb,int width)
    {
        tool = mode;
        SetBrushStyle(argb,width);
        SelectClick(null);
    }
}
