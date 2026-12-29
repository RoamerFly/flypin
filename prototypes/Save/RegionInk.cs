using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

// All marks stay in original desktop pixels while the box moves or is resized.
// Published arrays are immutable snapshots shared by preview, undo and the capture result.
internal sealed class RegionInk(PixelSize size)
{
    private readonly List<PinMark[]> undo = [], redo = [];
    private readonly List<MarkPoint> stroke = [];
    internal EraseStroke? Erasing { get; private set; }
    private double eraseScale;
    private Func<MarkPoint,bool>? withinEraseArea;
    private PinMark[]? draft;
    private MarkPoint start, last;
    private int pointLimit;
    private PinTool tool = PinTool.Select;
    private bool duplicate, constrain;
    private PixelSize moveBounds;
    private int node = -1;
    private ClassicAppearance defaults = DesktopTheme.Appearance;
    private uint color = DesktopTheme.InkColor;
    private int width = DesktopTheme.BoxWidth;
    private float textSize = DesktopTheme.TextPixels;
    private readonly List<MarkPoint> nodes = [];
    internal bool DrawingPath => nodes.Count > 0;
    internal bool IsPathTool => tool is PinTool.Polyline or PinTool.Curve;

    internal void Load(PinMark[] marks)
    {
        if (!AnnotationData.ValidLayers(marks,Size.Width,Size.Height))
            throw new InvalidDataException("标注内容无效或超出原图范围。");
        var copy = Array.ConvertAll(marks, mark => mark with { Points = mark.Points.ToArray() });
        ResetGesture();
        nodes.Clear();
        undo.Clear();
        redo.Clear();
        Selected = -1;
        Marks = copy;
    }

    internal PinMark[] InRegion(PixelRect bounds, bool preview = false)
    {
        var marks = preview ? Preview : Marks;
        if (bounds.X == 0 && bounds.Y == 0) return marks;
        return Array.ConvertAll(marks, mark => mark with {
            Points = Array.ConvertAll(mark.Points, p => new MarkPoint(p.X - bounds.X,p.Y - bounds.Y))
        });
    }

    internal PixelSize Size { get; } = size;
    internal PinMark[] Marks { get; private set; } = [];
    internal PinMark[] Preview => draft ?? Marks;
    // Canvas.PaintSelection follows the preview when Alt creates a copy.
    internal int PreviewSelection => Tool == PinTool.Select && duplicate && Preview.Length > Marks.Length
        ? Preview.Length - 1 : Selected;
    internal int Selected { get; private set; } = -1;
    internal bool Active => draft != null;
    // Workbench.cs PaintGesture: a thin teal guide during drag, then
    // the configured outline or arrowhead only after the button is up.
    internal PinMark? ShapeGuide => (DrawingPath || tool is PinTool.Box or PinTool.Ellipse or PinTool.Arrow or PinTool.Mosaic or PinTool.Cover) &&
        draft != null && draft.Length > Marks.Length ? draft[^1] : null;

    internal static void DrawGuide(Avalonia.Media.DrawingContext dc, PinMark guide,
        Func<MarkPoint,Point> map, double thickness)
    {
        if (guide.HasNodes)
        {
            // The hovering point is a straight rubber band. It must never
            // change the curve interpolated through the accepted vertices.
            var points=guide.Points[..^1].Select(map).ToArray();
            DrawPendingPath(dc,points,map(guide.Points[^1]),guide.Tool==PinTool.Curve,thickness);
            return;
        }
        var pen = new Avalonia.Media.Pen(Avalonia.Media.Brushes.Teal,thickness);
        var a = map(guide.Points[0]);
        var b = map(guide.Points[^1]);
        var rect = new Rect(a,b).Normalize();
        if (guide.Tool == PinTool.Arrow) dc.DrawLine(pen,a,b);
        else if (guide.Tool == PinTool.Ellipse) dc.DrawEllipse(null,pen,rect.Center,rect.Width/2,rect.Height/2);
        else dc.DrawRectangle(null,pen,rect);
    }

    internal static void DrawPendingPath(Avalonia.Media.DrawingContext dc,Point[] points,Point? hover,
        bool curve,double thickness)
    {
        if (points.Length==0) return;
        var line=new Avalonia.Media.Pen(Mint,thickness);
        if (points.Length>1)
        {
            var path=new Avalonia.Media.StreamGeometry();
            using (var ctx=path.Open())
            {
                ctx.BeginFigure(points[0],false);
                for (int i=1;i<points.Length;i++)
                {
                    if (curve && points.Length>2)
                    {
                        var (a,b)=PinMark.Controls(points[Math.Max(0,i-2)],points[i-1],points[i],
                            points[Math.Min(points.Length-1,i+1)]);
                        ctx.CubicBezierTo(a,b,points[i]);
                    }
                    else ctx.LineTo(points[i]);
                }
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null,line,path);
        }
        if (hover is { } cursor) dc.DrawLine(line,points[^1],cursor);
    }

    internal static Avalonia.Media.IBrush Mint =>
        Avalonia.Application.Current?.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark ?
            Avalonia.Media.Brush.Parse("#7CEEC0") : Avalonia.Media.Brush.Parse("#14684F");

    internal static void DrawHandles(Avalonia.Media.DrawingContext dc,Point[] points,double unit)
    {
        if (points.Length==0) return;
        var brush=Mint;
        var rect=new Rect(new Point(points.Min(p=>p.X),points.Min(p=>p.Y)),
            new Point(points.Max(p=>p.X),points.Max(p=>p.Y))).Inflate(4*unit);
        dc.DrawRectangle(null,new Avalonia.Media.Pen(brush,unit,Avalonia.Media.DashStyle.Dash),rect);
        foreach (var p in points)
            dc.DrawRectangle(brush,null,new Rect(p.X-3*unit,p.Y-3*unit,6*unit,6*unit));
    }

    internal bool CanUndo => undo.Count != 0;
    internal bool CanRedo => redo.Count != 0;

    internal PinTool Tool
    {
        get => tool;
        set
        {
            if (tool == value) return;
            ResetGesture();
            Selected = -1;
            nodes.Clear();
            tool = value;
            ReadDefaults();
        }
    }

    // Preferences can change while the workbench stays open on the same
    // tool. Apply the new style to the next stroke only, never to a selection.
    private void ReadDefaults()
    {
        defaults = DesktopTheme.Appearance;
        color = tool switch {
            PinTool.HighlightBox => 0xff55ff7f, PinTool.Cover => 0xff000000,
            PinTool.Watermark => 0xffffffff, PinTool.Ignore => 0xff4682b4, _ => DesktopTheme.InkColor
        };
        width = tool switch {
            PinTool.Pen => defaults.PenWidth, PinTool.Arrow => defaults.ArrowWidth,
            PinTool.Mosaic => defaults.MosaicSize, _ => defaults.BoxWidth
        };
        textSize = tool == PinTool.Number ? 14 : Math.Max(tool == PinTool.Watermark ? 20 : 8, defaults.TextPixels);
    }

    private void RefreshDefaults()
    {
        if (tool is not (PinTool.Select or PinTool.Erase) && !Active && !DrawingPath &&
            defaults != DesktopTheme.Appearance) ReadDefaults();
    }

    internal uint Color
    {
        get { RefreshDefaults(); return color; }
        set
        {
            color = value | 0xff000000u;
            if (Selected >= 0) Replace(Marks[Selected] with { Color = color });
        }
    }

    internal int Width
    {
        get { RefreshDefaults(); return width; }
        set
        {
            width = Math.Clamp(value, 1, 128);
            if (Selected >= 0) Replace(Marks[Selected] with { Width = width });
        }
    }

    internal float TextSize { get { RefreshDefaults(); return textSize; } }
    internal bool CanEditStyle => !Active && Selected >= 0 &&
        Marks[Selected].Tool is not (PinTool.Spotlight or PinTool.Ignore);

    private MarkPoint Clamp(MarkPoint p) => new(Math.Clamp(p.X, 0, Size.Width), Math.Clamp(p.Y, 0, Size.Height));
    // The pin editor already knows the layer index. Hit testing would select
    // the topmost overlapping mark instead of the one the user picked.
    internal void SelectMark(int index)
    {
        ResetGesture();
        nodes.Clear();
        tool = PinTool.Select;
        Selected = (uint)index < (uint)Marks.Length ? index : -1;
        if (Selected < 0) return;
        var mark = Marks[Selected];
        color = mark.Color;
        width = mark.Width;
        if (mark.Label != null) textSize = mark.Label.EffectiveSize;
    }

    internal int Hit(MarkPoint point, float tolerance = 5) =>
        Array.FindLastIndex(Marks, mark => mark.Hit(point, tolerance));

    private bool Commit(PinMark[] next, int selected = -1)
    {
        if (next == Marks || !AnnotationData.ValidLayers(next, Size.Width, Size.Height)) return false;
        PinMark.Renumber(next);
        if (undo.Count == 32) undo.RemoveAt(0);
        undo.Add(Marks);
        redo.Clear();
        Selected = selected;
        Marks = next;
        return true;
    }

    internal bool Replace(PinMark replacement)
    {
        if (Active || Selected < 0 || replacement == Marks[Selected]) return false;
        if (replacement.Label != null && !FitsLabel(replacement)) return false;
        var next = Marks.ToArray();
        next[Selected] = replacement;
        return Commit(next, Selected);
    }

    // Reject oversized labels up front, before they can break subsequent
    // renders, hit tests or exports. PinMark owns the glyph measurement limits.
    private static bool FitsLabel(PinMark mark)
    {
        if (mark.Label?.Valid(mark.Tool) != true) return false;
        try { _ = mark.SelectionPoints(); return true; }
        catch (IOException) { return false; }
    }

    internal bool AddText(MarkPoint point, string text)
    {
        if (Active) return false;
        var p = Clamp(point);
        RefreshDefaults();
        bool water = Tool == PinTool.Watermark;
        var mark = new PinMark(water ? PinTool.Watermark : PinTool.Text, color, width, [p, p])
            { Label = new PinLabel(text, 14, 0, 0, 0, water ? 45 : 100).WithSize(textSize) };
        return FitsLabel(mark) && Commit([.. Marks, mark]);
    }

    internal bool SetText(string text) =>
        Selected >= 0 && Marks[Selected] is { Tool: PinTool.Text or PinTool.Watermark, Label: { } label } mark &&
        Replace(mark with { Label = label with { Text = text } });

    internal bool AddNode(MarkPoint point)
    {
        if (!IsPathTool || Marks.Length >= 4096 || nodes.Count >= 65536 ||
            Marks.Sum(m => m.Points.Length) + nodes.Count >= 262144) return false;
        var p = Clamp(point);
        RefreshDefaults();
        if (nodes.Count == 0 || nodes[^1] != p) nodes.Add(p);
        return true;
    }

    internal void PreviewNode(MarkPoint point)
    {
        if (!DrawingPath) return;
        draft = [..Marks,new PinMark(tool, color, width, [..nodes, Clamp(point)])];
    }

    internal void PopNode()
    {
        if (DrawingPath) nodes.RemoveAt(nodes.Count-1);
        draft = null;
        if (DrawingPath) PreviewNode(nodes[^1]);
    }

    internal bool FinishPath()
    {
        if (nodes.Count < 2) { nodes.Clear(); draft=null; return false; }
        var result = Commit([.. Marks,new PinMark(tool, color, width, nodes.ToArray())]);
        nodes.Clear();
        draft = null;
        return result;
    }

    internal bool Begin(MarkPoint point, bool copy = false, bool axis = false,
        double viewScale = 1, Func<MarkPoint,bool>? contains = null, bool pixelEndpoints = false)
    {
        if (Active || Tool is PinTool.Text or PinTool.Watermark || IsPathTool) return false;
        RefreshDefaults();
        duplicate = copy;
        constrain = axis;
        node = -1;
        if (Tool is not (PinTool.Select or PinTool.Erase))
        {
            // Preview is also sent to EditorInkRenderer. Respect ValidLayers
            // before publishing each draft, not just at pointer release.
            pointLimit = Math.Min(65536, 262144 - Marks.Sum(m => m.Points.Length));
            if (Marks.Length >= 4096 || pointLimit < 2) return false;
        }
        start = last = Clamp(point);
        int previousSelection=Selected;
        Selected = -1;
        if (Tool == PinTool.Select)
        {
            var tolerance = (float)Math.Max(1,5/(double.IsFinite(viewScale) && viewScale>0 ? viewScale : 1));
            // An already selected node wins over a later overlapping layer.
            // Grabbing an unselected path moves the entire mark.
            if (!duplicate && previousSelection>=0 && Marks[previousSelection].HasNodes)
                node = Array.FindIndex(Marks[previousSelection].Points,
                    p => Math.Abs(p.X-start.X)<=tolerance && Math.Abs(p.Y-start.Y)<=tolerance);
            Selected = node>=0 ? previousSelection : Hit(start,tolerance);
            if (Selected < 0) return false;
            var mark = Marks[Selected];
            moveBounds = Size;
            if (pixelEndpoints)
            {
                // 1.0.1 Mark.Shifted clamps the entire stroke to the last
                // pixel. Also accept earlier layers drawn across [0, Size].
                var points = mark.Points;
                moveBounds = new PixelSize(
                    points.Max(p=>p.X)-points.Min(p=>p.X) > Size.Width-1 ? Size.Width : Size.Width-1,
                    points.Max(p=>p.Y)-points.Min(p=>p.Y) > Size.Height-1 ? Size.Height : Size.Height-1);
            }
            color = mark.Color;
            width = mark.Width;
            if (mark.Label != null) textSize = mark.Label.EffectiveSize;
        }
        draft = Marks;
        if (Tool == PinTool.Erase)
        {
            eraseScale = double.IsFinite(viewScale) && viewScale > 0 ? viewScale : 1;
            withinEraseArea = contains;
            Erasing = new EraseStroke(Marks, new Point(start.X,start.Y));
            EraseTo(start);
        }
        else if (Tool is PinTool.Pen or PinTool.Highlight) stroke.Add(start);
        else if (Tool == PinTool.Number)
        {
            var label = new PinLabel(PinLabel.Sequence(1 + Marks.Count(m => m.Tool == PinTool.Number), 0),
                14, 0, 0, 0, 100);
            draft = [.. Marks, new PinMark(Tool, color, width, [start, start]) { Label = label }];
        }
        return true;
    }

    // The 1.0.1 canvas tracks pending hits on the original image. In
    // particular a covered area must remain covered until the mouse is up.
    private void EraseTo(MarkPoint point)
    {
        if (Erasing is not { } sweep) return;
        float dx = point.X - last.X, dy = point.Y - last.Y;
        int steps = (int)Math.Clamp(Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy))*eraseScale/4), 1, 8192);
        float tolerance = (float)Math.Max(1.6,EraseStroke.Radius/eraseScale);
        for (int i = 1; i <= steps; i++)
        {
            var sample = new MarkPoint(last.X + dx * i / steps, last.Y + dy * i / steps);
            if (sample.X >= 0 && sample.X < Size.Width && sample.Y >= 0 && sample.Y < Size.Height &&
                withinEraseArea?.Invoke(sample) != false) sweep.Track(sample,tolerance);
        }
        sweep.Cursor = new Point(point.X,point.Y);
    }

    internal bool Move(MarkPoint point, bool? axis = null)
    {
        if (!Active) return false;
        var p = Erasing != null ? point : Clamp(point);
        // Alt is latched on press. Shift is sampled again on every move and
        // release, including when only the modifier changed at the last point.
        bool nextAxis = Tool == PinTool.Select ? axis ?? constrain : constrain;
        if (p == last && nextAxis == constrain) return false;
        constrain = nextAxis;
        var previous = draft;
        if (Tool == PinTool.Erase) { EraseTo(p); last = p; return true; }
        else if (Tool == PinTool.Select)
        {
            var mark = Marks[Selected];
            var origin = node>=0 ? mark.Points[node] : start;
            float dx = p.X-origin.X, dy = p.Y-origin.Y;
            if (constrain && node < 0)
            {
                if (Math.Abs(dx) >= Math.Abs(dy)) dy = 0;
                else dx = 0;
            }
            var moved = p == start ? mark : mark.Move(dx, dy, moveBounds, node);
            if (duplicate && p != start)
                draft = [..Marks,moved == mark ? mark with { Points = mark.Points.ToArray() } : moved];
            else if (moved == mark) draft = Marks;
            else { draft = Marks.ToArray(); draft[Selected] = moved; }
        }
        else if (Tool != PinTool.Number)
        {
            MarkPoint[] points;
            if (Tool is PinTool.Pen or PinTool.Highlight)
            {
                if (stroke.Count < pointLimit) stroke.Add(p);
                else stroke[^1] = p;
                points = stroke.ToArray();
            }
            else
            {
                int min = Tool == PinTool.Magnify ? 2 : 1;
                bool area = Tool is not (PinTool.Arrow or PinTool.Polyline or PinTool.Box or PinTool.Ellipse);
                if (p == start || area && (Math.Abs((int)p.X - (int)start.X) < min ||
                                           Math.Abs((int)p.Y - (int)start.Y) < min))
                {
                    draft = Marks;
                    last = p;
                    return previous != draft;
                }
                points = [start, p];
            }
            var next = new PinMark(Tool, color, width, points);
            draft = [.. Marks, next];
        }
        last = p;
        return draft != previous;
    }

    internal bool End(MarkPoint point, bool? axis = null)
    {
        if (!Active) return false;
        Move(point,axis);
        var next = Preview;
        if (Erasing is { Hits.Count: > 0 } sweep)
            next = Marks.Where((_,i) => !sweep.Hits.Contains(i)).ToArray();
        if (Tool is PinTool.Pen or PinTool.Highlight && stroke.Count == 1)
            next = [.. Marks, new PinMark(Tool, color, width, [start, start])];
        int selection = PreviewSelection;
        ResetGesture();
        return Commit(next,selection);
    }

    private void ResetGesture()
    {
        draft = null;
        stroke.Clear();
        Erasing = null;
        withinEraseArea = null;
    }

    internal bool Cancel()
    {
        if (DrawingPath) { nodes.Clear(); ResetGesture(); }
        else if (Active) ResetGesture();
        else if (Selected >= 0) Selected = -1;
        else return false;
        return true;
    }

    internal bool Delete() => !Active && Selected >= 0 && Commit(Marks.Where((_, i) => i != Selected).ToArray());
    internal bool Nudge(int dx, int dy) => Selected >= 0 && Replace(Marks[Selected].Move(dx, dy, Size));
    internal bool Clear() => !Active && Marks.Length > 0 && Commit([]);
    internal bool Undo() => History(undo, redo);
    internal bool Redo() => History(redo, undo);

    private bool History(List<PinMark[]> from, List<PinMark[]> to)
    {
        if (Active || from.Count == 0) return false;
        to.Add(Marks);
        Marks = from[^1];
        from.RemoveAt(from.Count - 1);
        Selected = -1;
        return true;
    }
}
