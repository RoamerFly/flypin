using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

public partial class Mark
{
    internal bool CanEditStyle { get { return Kind != "ignore" && Kind != "spotlight"; } }
    internal bool IsRedaction { get { return Kind == "cover" || Kind == "mosaic"; } }
    internal bool HasNodes { get { return Kind == "polyline" || Kind == "curve"; } }
    internal Font TextFont()
    {
        return new Font("Microsoft YaHei UI",TextSize,Kind == "watermark" ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel);
    }
    internal Mark Copy()
    {
        var copy = (Mark)MemberwiseClone();
        if (Stroke != null)
            copy.Stroke = (Point[])Stroke.Clone();
        return copy;
    }
    internal RectangleF Bounds(Graphics graphics)
    {
        if (Kind == "number")
            return new RectangleF(A.X - 14, A.Y - 14, 28, 28);
        if (Kind == "text" || Kind == "watermark")
        {
            using (var font = TextFont()) return new RectangleF(
                A, graphics.MeasureString(Text ?? "", font));
        }
        if (Kind == "curve" && Stroke != null && Stroke.Length > 2)
        {
            using (var path = new GraphicsPath())
            {
                path.AddCurve(Stroke);
                return path.GetBounds();
            }
        }
        if (Stroke != null && Stroke.Length > 0)
            return Rectangle.FromLTRB(Stroke.Min(p => p.X), Stroke.Min(p => p.Y), Stroke.Max(p => p.X),
                                      Stroke.Max(p => p.Y));
        return Desktop.Between(A, B);
    }
    internal bool Hit(Point point, float tolerance, Graphics graphics)
    {
        var rect = Bounds(graphics);
        if (Kind == "text" || Kind == "watermark" || Kind == "number" || IsRedaction || Kind == "highlight" ||
            Kind == "ignore" || Kind == "spotlight" || Kind == "magnify")
        {
            rect.Inflate(tolerance, tolerance);
            return rect.Contains(point);
        }
        using (var path = new GraphicsPath()) using (var pen = new Pen(Color.Black, Math.Max(1, Width) + 2 * tolerance))
        {
            pen.StartCap = pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            if (Kind == "arrow")
                path.AddLine(A, B);
            else if ((HasNodes || Kind == "pen") && Stroke != null && Stroke.Length > 1)
            {
                if (Kind == "curve" && Stroke.Length > 2) path.AddCurve(Stroke);
                else path.AddLines(Stroke);
            }
            else if (rect.Width <= 0 || rect.Height <= 0)
                path.AddLine(A, B);
            else if (Kind == "ellipse")
                path.AddEllipse(rect);
            else
                path.AddRectangle(rect);
            return path.IsOutlineVisible(point, pen);
        }
    }
    internal Mark Shifted(Point start, Point end, Size size, int node)
    {
        var next = Copy();
        if (node >= 0)
        {
            next.Stroke[node] = end;
            next.A = next.Stroke[0];
            next.B = next.Stroke[next.Stroke.Length - 1];
            return next;
        }
        var points = Stroke != null && Stroke.Length > 0 ? Stroke : new[] { A, B };
        int dx = Math.Max(-points.Min(p => p.X), Math.Min(size.Width - 1 - points.Max(p => p.X), end.X - start.X));
        int dy = Math.Max(-points.Min(p => p.Y), Math.Min(size.Height - 1 - points.Max(p => p.Y), end.Y - start.Y));
        next.A.Offset(dx, dy);
        next.B.Offset(dx, dy);
        if (next.Stroke != null)
            for (int i = 0; i < next.Stroke.Length; i++)
                next.Stroke[i].Offset(dx, dy);
        return next;
    }
}

public partial class Review
{
    // Each step replaces part of the ordered mark list. Bitmaps are shared across all edits.
    sealed class Edit
    {
        internal int Index;
        internal Mark[] Before, After;
    }
    readonly Stack<Edit> undo = new Stack<Edit>(), redo = new Stack<Edit>();
    internal bool CanUndo
    {
        get {
            return undo.Count != 0 || Info.Marks.Count != 0;
        }
    }
    internal bool CanRedo
    {
        get {
            return redo.Count != 0;
        }
    }
    internal event Action MarksChanged;
    void Apply(Edit step, bool forward)
    {
        var removed = forward ? step.Before : step.After;
        var added = forward ? step.After : step.Before;
        Info.Marks.RemoveRange(step.Index, removed.Length);
        Info.Marks.InsertRange(step.Index, added);
        if (Array.Exists(removed, m => m.Kind == "number") || Array.Exists(added, m => m.Kind == "number"))
        {
            int sequence = 0;
            foreach (var mark in Info.Marks)
                if (mark.Kind == "number")
                    mark.Text = (++sequence).ToString();
        }
        if(MarksChanged!=null) MarksChanged();
    }
    internal void EditMarks(int index, int count, params Mark[] marks)
    {
        var step = new Edit { Index = index, Before = Info.Marks.GetRange(index, count).ToArray(), After = marks };
        Apply(step, true);
        undo.Push(step);
        redo.Clear();
    }
    internal void MoveMark(Mark previous, Mark next, bool duplicate)
    {
        if (duplicate) EditMarks(Info.Marks.Count,0,next);
        else EditMarks(Info.Marks.IndexOf(previous),1,next);
    }
    internal bool EraseMarks(HashSet<Mark> erased)
    {
        int start = Info.Marks.FindIndex(erased.Contains);
        if (start < 0) return false;
        int count = Info.Marks.FindLastIndex(erased.Contains) - start + 1;
        var kept = Info.Marks.GetRange(start, count).FindAll(mark => !erased.Contains(mark));
        EditMarks(start, count, kept.ToArray());
        return true;
    }
    internal bool UndoMark()
    {
        if (!CanUndo)
            return false;
        // Existing documents have an ordered list but no prior session's edit history.
        var step = undo.Count != 0 ? undo.Pop()
                                   : new Edit { Index = Info.Marks.Count - 1, Before = new Mark[0],
                                                After = new[] { Info.Marks[Info.Marks.Count - 1] } };
        Apply(step, false);
        redo.Push(step);
        return true;
    }
    internal bool RedoMark()
    {
        if (redo.Count == 0)
            return false;
        var step = redo.Pop();
        Apply(step, true);
        undo.Push(step);
        return true;
    }
}
