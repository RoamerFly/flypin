using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal partial class Canvas
{
    internal Mark Selected { get; private set; }
    internal event Action SelectionChanged;
    internal event Action<Mark, Mark> Moved;
    Mark preview;
    int node = -1;
    bool moving;
    internal void SelectMark(Mark mark)
    {
        Selected = mark;
        if (SelectionChanged != null)
            SelectionChanged();
        Invalidate();
    }
    internal void ResetGesture()
    {
        moving = drag = false;
        preview = null;
        stroke.Clear();
        Capture = false;
        SelectMark(null);
    }
    float HitRadius
    {
        get {
            return captureSurface ? 5f : Math.Max(1f, 5f * Model.Before.Width / Math.Max(1, area.Width));
        }
    }
    int HitNode(Point p)
    {
        if (Selected == null || Selected.Kind != "polyline" || Selected.Stroke == null)
            return -1;
        for (int i = 0; i < Selected.Stroke.Length; i++)
        {
            var v = Selected.Stroke[i];
            if (Math.Abs(v.X - p.X) <= HitRadius && Math.Abs(v.Y - p.Y) <= HitRadius)
                return i;
        }
        return -1;
    }
    void BeginMove(Point p)
    {
        node = HitNode(p);
        if (node < 0)
        {
            using (var g = CreateGraphics()) SelectMark(Model.Info.Marks.FindLast(m => m.Hit(p, HitRadius, g)));
        }
        if (Selected == null)
            return;
        moving = Capture = true;
    }
    void EndMove(Point p)
    {
        var previous = Selected;
        var changed = previous.Shifted(first, p, Model.Before.Size, node);
        moving = false;
        preview = null;
        Capture = false;
        if (p != first && Moved != null)
        {
            Moved(previous, changed);
            SelectMark(Model.Info.Marks.Contains(changed) ? changed : null);
        }
        Invalidate();
    }
    void FinishLine()
    {
        if (stroke.Count >= 2 && Added != null)
            Added(
                new Mark { Kind = "polyline", A = stroke[0], B = stroke[stroke.Count - 1], Stroke = stroke.ToArray() });
        stroke.Clear();
        Invalidate();
    }
    internal bool DraftKey(Keys keys)
    {
        if (keys == Keys.Escape && (Selected != null || stroke.Count > 0 || drag))
        {
            ResetGesture();
            return true;
        }
        if (Tool != "polyline" || stroke.Count == 0)
            return false;
        if (keys == Keys.Enter)
            FinishLine();
        else if (keys == Keys.Back || keys == (Keys.Control | Keys.Z))
            stroke.RemoveAt(stroke.Count - 1);
        else
            return false;
        Invalidate();
        return true;
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && (drag || moving))
        {
            drag = moving = false;
            preview = null;
            stroke.Clear();
            Invalidate();
        }
    }
    void PaintSelection(Graphics g, float zoom)
    {
        if (Tool == "polyline" && stroke.Count > 0)
        {
            using (var pen = new Pen(Aurora.Mint, 2 / zoom))
            {
                if (stroke.Count > 1)
                    g.DrawLines(pen, stroke.ToArray());
                g.DrawLine(pen, stroke[stroke.Count - 1], last);
            }
        }
        if (Selected == null)
            return;
        var mark = preview ?? Selected;
        var bounds = mark.Bounds(g);
        bounds.Inflate(4 / zoom, 4 / zoom);
        using (var pen = new Pen(Aurora.Mint, 1 / zoom) { DashStyle = DashStyle.Dash })
            g.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        if (mark.Kind == "polyline" && mark.Stroke != null)
            using (var fill = new SolidBrush(Aurora.Mint)) foreach (var p in mark.Stroke)
                g.FillRectangle(fill, p.X - 3 / zoom, p.Y - 3 / zoom, 6 / zoom, 6 / zoom);
    }
}
