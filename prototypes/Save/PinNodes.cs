using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private readonly List<MarkPoint> vertices=[];
    private int movingVertex=-1;
    private bool NodeTool=>tool is PinTool.Curve or PinTool.Polyline;

    private Point OnPin(MarkPoint p)
    {
        var pos=effects.ViewPoint(bitmap!.PixelSize,p);
        var size=SnapshotSize;
        var area=PictureBounds();
        return new Point(area.X+pos.X*area.Width/size.Width,area.Y+pos.Y*area.Height/size.Height);
    }

    private void FinishNodes()
    {
        var points=vertices.ToArray();
        vertices.Clear();
        preview!.InvalidateVisual();
        if (points.Length>=2) CommitInk([..marks,new PinMark(tool,inkColor,thickness,points)]);
    }

    private bool HandleNodeKey(KeyEventArgs e,bool command)
    {
        if (vertices.Count==0) return false;
        if (e.Key==Key.Enter) FinishNodes();
        else if (e.Key==Key.Escape) CancelStroke();
        else if (e.Key==Key.Back || (command && e.Key==Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            vertices.RemoveAt(vertices.Count-1);
            preview!.InvalidateVisual();
        }
        else return false;
        return true;
    }

    private bool NodePress(PointerPressedEventArgs e,Visual host)
    {
        var point=e.GetCurrentPoint(host);
        suppressContext=false;
        if (!NodeTool) return false;
        if (point.Properties.IsRightButtonPressed)
        {
            suppressContext=true;
            FinishNodes();
            return true;
        }
        if (!point.Properties.IsLeftButtonPressed) return false;
        var vertex=Original(point.Position);
        if (vertices.Count<65536 && (vertices.Count==0 || vertices[^1]!=vertex)) vertices.Add(vertex);
        if (e.ClickCount>=2) FinishNodes();
        else preview!.InvalidateVisual();
        return true;
    }

    private int FindVertex(Point click,KeyModifiers modifiers)
    {
        if (tool!=PinTool.Select || activeMark<0 || !marks[activeMark].HasNodes ||
            (modifiers & CopyModifiers)!=0) return -1;
        return Array.FindIndex(marks[activeMark].Points,p=>{
            var location=OnPin(p);
            return Math.Abs(location.X-click.X)<=5 && Math.Abs(location.Y-click.Y)<=5;
        });
    }

    private void DrawNodes(DrawingContext dc,IEnumerable<MarkPoint> points,bool curve,bool pending)
    {
        var pts=points.Select(OnPin).ToArray();
        using var clip=dc.PushClip(PictureBounds());
        if (pending)
        {
            RegionInk.DrawPendingPath(dc,pts,hover,curve,2/RenderScaling);
            return;
        }
        var pen=new Pen(new SolidColorBrush(Color.FromUInt32(inkColor)),thickness*zoom);
        var path=new StreamGeometry();
        using (var ctx=path.Open())
        {
            ctx.BeginFigure(pts[0],false);
            for (int i=1;i<pts.Length;i++)
            {
                if (curve && pts.Length>2)
                {
                    var (u,v)=PinMark.Controls(pts[Math.Max(0,i-2)],pts[i-1],pts[i],pts[Math.Min(pts.Length-1,i+1)]);
                    ctx.CubicBezierTo(u,v,pts[i]);
                }
                else ctx.LineTo(pts[i]);
            }
            ctx.EndFigure(false);
        }
        dc.DrawGeometry(null,pen,path);
        RegionInk.DrawHandles(dc,pts,1/RenderScaling);
    }
}
