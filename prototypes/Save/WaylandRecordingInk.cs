using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        board.AddHandler(PointerPressedEvent, CanvasPress, RoutingStrategies.Tunnel);
        board.KeyDown += CanvasCommand;
        board.KeyUp += (_, e) => activeCues.Remove(e.Key);
        board.LostFocus += (_, _) => activeCues.Clear();
        Deactivated += (_, _) => activeCues.Clear();
        sharedTools = new RecordingInlineInk(this);
        sharedTools.Panel.Width = 414;
        AddCues();
        cues.VerticalAlignment = VerticalAlignment.Center;
        Closed += (_,_) => sharedTools.Dispose();
        return new WrapPanel { Children = { sharedTools.Panel, cues } };
    }

    // A window grant gives no input access to the shared app. Observe only
    // routed interactions on our own live drawing board, never its toolbar.
    private readonly HashSet<Key> activeCues = [];
    private bool boardCues;

    internal void SetBoardCues(bool enabled)
    {
        if (sharedTools == null) return;
        boardCues = board.Focusable = enabled;
        activeCues.Clear();
    }

    private void CanvasPress(object? sender, PointerPressedEventArgs e)
    {
        if (!boardCues || nextClick.HasValue || !IsActive || !IsVisible) return;
        var press = e.GetCurrentPoint(board);
        var kind = press.Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed)) return;
        var p = press.Position;
        if (!(p.X >= 0 && p.Y >= 0 && p.X < size.Width && p.Y < size.Height)) return;
        board.Focus(NavigationMethod.Pointer);
        AutoCue(new PixelPoint((int)p.X, (int)p.Y), kind == PointerUpdateKind.RightButtonPressed, null);
    }

    private void CanvasCommand(object? sender, KeyEventArgs e)
    {
        if (!boardCues || !board.IsFocused || !IsActive || !IsVisible || nextClick.HasValue) return;
        if (RecordingShortcutCues.BoardLabel(e.Key, e.KeyModifiers) is { } label && activeCues.Add(e.Key))
            AutoCue(null, false, label);
    }

    private void AutoCue(PixelPoint? at, bool right, string? command)
    {
        // The manual insertion path resets the current tool and cancels
        // strokes. Automatic hints must leave the drawing gesture intact.
        try { insertCue?.Invoke(at, right, command); }
        catch (Exception error)
        {
            SetBoardCues(false);
            status.Text = "自动提示已停用。" + error.Message;
            ToolTip.SetTip(status, status.Text);
        }
    }

    internal void SelectBoardBrush(PinTool mode,uint argb,int width)
    {
        tool = mode;
        SetBrushStyle(argb,width);
        SelectClick(null);
    }
}
