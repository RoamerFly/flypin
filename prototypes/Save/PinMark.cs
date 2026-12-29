global using PinTool = FlyPin.Core.PinTool;
global using MarkPoint = FlyPin.Core.MarkPoint;
global using PinLabel = FlyPin.Core.PinLabel;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record PinMark(PinTool Tool,uint Color,int Width,MarkPoint[] Points)
    : FlyPin.Core.AnnotationData(Tool, Color, Width, Points)
{
    internal bool Valid(PixelSize size) => IsValid(size.Width, size.Height);

    internal bool Hit(MarkPoint p,float tolerance)
    {
        if (Label!=null)
        {
            var bounds=SelectionPoints();
            return p.X>=bounds.Min(q=>q.X)-tolerance && p.X<=bounds.Max(q=>q.X)+tolerance &&
                p.Y>=bounds.Min(q=>q.Y)-tolerance && p.Y<=bounds.Max(q=>q.Y)+tolerance;
        }
        float reach = tolerance + StrokeWidth * .5f;
        if (Samples || Tool is PinTool.Spotlight or PinTool.Box or PinTool.Cover or PinTool.HighlightBox or PinTool.Ignore or PinTool.Ellipse)
        {
            var a=Points[0];
            var b=Points[^1];
            float x=Math.Abs(p.X-(a.X+b.X)/2), y=Math.Abs(p.Y-(a.Y+b.Y)/2);
            float w=Math.Abs(a.X-b.X)/2, h=Math.Abs(a.Y-b.Y)/2;
            if (x>w+reach || y>h+reach) return false;
            if (Samples || Tool is PinTool.Spotlight or PinTool.Cover or PinTool.HighlightBox) return true;
            if (Tool is PinTool.Box or PinTool.Ignore || w==0 || h==0) return x>=w-reach || y>=h-reach;
            // Testing normalized radii turns a small hit tolerance into a wide
            // band near the ends of a long ellipse. Stroke its real outline.
            using var ellipse = new SKPath();
            ellipse.AddOval(new SKRect(-w,-h,w,h));
            using var pen = new SKPaint { Style=SKPaintStyle.Stroke, StrokeWidth=2*reach };
            using var border = pen.GetFillPath(ellipse);
            return border.Contains(x,y);
        }
        if (Tool==PinTool.Curve && Points.Length>2)
        {
            using var curve=Path();
            using var stroke=new SKPaint { Style=SKPaintStyle.Stroke, StrokeWidth=2*reach,
                StrokeCap=SKStrokeCap.Round, StrokeJoin=SKStrokeJoin.Round };
            using var outline=stroke.GetFillPath(curve);
            return outline.Contains(p.X,p.Y);
        }
        for (int i=1;i<Points.Length;i++)
        {
            var a=Points[i-1];
            float dx=Points[i].X-a.X,dy=Points[i].Y-a.Y;
            float px=p.X-a.X,py=p.Y-a.Y;
            float t=Math.Clamp((px*dx+py*dy)/Math.Max(.00001f,dx*dx+dy*dy),0,1);
            px-=dx*t;
            py-=dy*t;
            if (px*px+py*py<=reach*reach) return true;
        }
        return false;
    }

    // Cardinal spline with tension 0.5. End tangents use the adjacent segment.
    internal static (Point First,Point Second) Controls(Point a,Point b,Point c,Point d) =>
        (b+(c-a)/6,c-(d-b)/6);

    private SKPath Path()
    {
        Point At(int i)=>new(Points[i].X,Points[i].Y);
        var line=new SKPath();
        line.MoveTo(Points[0].X,Points[0].Y);
        for (int i=1;i<Points.Length;i++)
        {
            if (Tool==PinTool.Curve && Points.Length>2)
            {
                var (u,v)=Controls(At(Math.Max(0,i-2)),At(i-1),At(i),At(Math.Min(Points.Length-1,i+1)));
                line.CubicTo((float)u.X,(float)u.Y,(float)v.X,(float)v.Y,Points[i].X,Points[i].Y);
            }
            else line.LineTo(Points[i].X,Points[i].Y);
        }
        return line;
    }

    internal PinMark Move(float x,float y,PixelSize size,int node=-1)
    {
        var points = MovedPoints(x, y, size.Width, size.Height, node);
        return ReferenceEquals(points, Points) ? this : this with { Points = points };
    }

    private SKRectI Bounds()
    {
        var a=Points[0];
        var b=Points[^1];
        return new SKRectI((int)Math.Min(a.X,b.X),(int)Math.Min(a.Y,b.Y),
            (int)Math.Max(a.X,b.X),(int)Math.Max(a.Y,b.Y));
    }

    private void Pixelate(SKBitmap image)
    {
        var box=Bounds();
        int step=Math.Max(2,Width);
        // Work on premultiplied BGRA directly so transparent samples replace the full block.
        var pixels=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,uint>(image.GetPixelSpan());
        int stride=image.RowBytes/4;
        for (int y=box.Top;y<box.Bottom;y+=step)
        {
            int h=Math.Min(step,box.Bottom-y);
            var row=pixels.Slice(y*stride+box.Left,box.Width);
            for (int x=0;x<box.Width;x+=step)
            {
                int w=Math.Min(step,box.Width-x);
                uint center=pixels[(y+h/2)*stride+box.Left+x+w/2];
                row.Slice(x,w).Fill(center);
            }
            for (int i=1;i<h;i++) row.CopyTo(pixels.Slice((y+i)*stride+box.Left,box.Width));
        }
        image.NotifyPixelsChanged();
    }

    private SKRectI LensSample()
    {
        var box=Bounds();
        int w=(box.Width+Factor-1)/Factor,h=(box.Height+Factor-1)/Factor;
        return SKRectI.Create(box.Left+(box.Width-w)/2,box.Top+(box.Height-h)/2,w,h);
    }

    // All lenses read the same masked background. Keep only the bounding area
    // of their source rectangles, independent of the number of overlapping lenses.
    private static SKBitmap? SnapshotLenses(SKBitmap input,PinMark[] marks,out SKRectI area)
    {
        area=default;
        foreach (var m in marks)
        {
            if (m.Tool!=PinTool.Magnify) continue;
            var box=m.Bounds();
            if (box.Width<2 || box.Height<2) continue;
            var sample=m.LensSample();
            area=area.IsEmpty ? sample : SKRectI.Union(area,sample);
        }
        if (area.IsEmpty) return null;
        var copy=new SKBitmap(area.Width,area.Height,input.ColorType,input.AlphaType);
        var source=input.GetPixelSpan();
        var target=copy.GetPixelSpan();
        for (int i=0;i<area.Height;i++)
            source.Slice((area.Top+i)*input.RowBytes+area.Left*4,area.Width*4)
                .CopyTo(target.Slice(i*copy.RowBytes,area.Width*4));
        copy.NotifyPixelsChanged();
        return copy;
    }

    internal static void Composite(SKBitmap input,PixelRect rect,PinMark[] marks)
    {
        // Sample only masked pixels, even if a cover was added after the lens.
        if (marks.Any(m=>m.Tool==PinTool.Mosaic))
        {
            using (var before=new SKCanvas(input))
                foreach (var mark in marks)
                    if (mark.Tool==PinTool.Cover) mark.Draw(before);
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Mosaic) mark.Pixelate(input);
        }
        using var ink=new SKCanvas(input);
        ink.Translate(-rect.X,-rect.Y);
        bool lens=marks.Any(m=>m.Tool==PinTool.Magnify);
        if (lens)
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Cover) mark.Draw(ink);
        using var masked=SnapshotLenses(input,marks,out var area);
        if (marks.Any(m=>m.Tool==PinTool.Spotlight))
        {
            ink.Save();
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Spotlight) ink.ClipRect(mark.Bounds(),SKClipOperation.Difference);
            ink.DrawColor(new SKColor(0,0,0,148),SKBlendMode.SrcATop);
            ink.Restore();
        }
        foreach (var mark in marks)
        {
            if (mark.Tool is PinTool.Spotlight or PinTool.Mosaic) continue;
            if (mark.Tool==PinTool.Magnify)
            {
                var box=mark.Bounds();
                if (box.Width<2 || box.Height<2) continue;
                var sample=mark.LensSample();
                int z=mark.Factor,w=sample.Width,h=sample.Height;
                int x=sample.Left-area.Left,y=sample.Top-area.Top;
                ink.Save();
                ink.ClipRect(box);
                ink.DrawBitmap(masked!,SKRect.Create(x,y,w,h),SKRect.Create(box.Left,box.Top,w*z,h*z));
                ink.Restore();
            }
            mark.Draw(ink);
        }
        // A lens over a covered area must never overwrite its solid mask.
        if (masked!=null)
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Cover) mark.Draw(ink);
    }

    // The original pens use ArrowAnchor (an equilateral triangle of side
    // 2 * width) or AdjustableArrowCap(3,4,false). The caps have a fixed
    // size in pen widths, including when both caps overlap on short lines.
    internal readonly record struct ArrowGeometry(Point From,Point To,Vector Head,Vector Side,bool Shaft);
    internal static ArrowGeometry Arrow(Point a,Point b,double width,int style)
    {
        var delta=new Vector(b.X-a.X,b.Y-a.Y);
        var length=delta.Length;
        if (length<=0) return default;
        Vector unit=delta/length;
        bool open=style==1, both=style==2;
        var head=unit*(width*(open ? 4 : Math.Sqrt(3)));
        var side=new Vector(-unit.Y,unit.X)*(width*(open ? 1.5 : 1));
        // Meet the filled triangle at the middle of its base-to-tip span.
        // The line cap is flat. Do not draw a backwards shaft on tiny arrows.
        double inset=open ? 0 : head.Length*.5;
        return new(a+unit*(both ? inset : 0),b-unit*inset,head,side,
            length>inset*(both ? 2 : 1));
    }

    internal void Draw(SKCanvas canvas)
    {
        if (Label!=null) { DrawLabel(canvas); return; }
        var start = Points[0];
        var end = Points[^1];
        var rect = new SKRect(Math.Min(start.X,end.X),Math.Min(start.Y,end.Y),
                              Math.Max(start.X,end.X),Math.Max(start.Y,end.Y));
        using var paint = new SKPaint {
            Color = new SKColor(StrokeArgb),
            Style = SKPaintStyle.Stroke, StrokeWidth = this.StrokeWidth,
            IsAntialias = Tool!=PinTool.Cover, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round
        };
        switch (Tool)
        {
            case PinTool.Pen when Points.Length==2 && start==end:
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawCircle(start.X,start.Y,StrokeWidth*.5f,paint);
                break;
            case PinTool.Magnify: canvas.DrawRect(rect,paint); break;
            case PinTool.Box:
            case PinTool.Ellipse:
                // GDI+ places integer coordinates at pixel centres. Rectangle
                // corners are mitred, unlike freehand curves and polylines.
                rect.Offset(.5f,.5f);
                paint.StrokeJoin=SKStrokeJoin.Miter;
                if (Tool==PinTool.Box) canvas.DrawRect(rect,paint);
                else canvas.DrawOval(rect,paint);
                break;
            case PinTool.Ignore:
                using (var dash = SKPathEffect.CreateDash([Width*3f, Width*1.5f], 0))
                {
                    paint.PathEffect = dash;
                    canvas.DrawRect(rect, paint);
                }
                break;
            case PinTool.HighlightBox:
            case PinTool.Cover:
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawRect(rect,paint);
                break;
            case PinTool.Arrow:
                var a=new Point(start.X+.5,start.Y+.5);
                var b=new Point(end.X+.5,end.Y+.5);
                if (a==b) return;
                var geometry=Arrow(a,b,Width,ArrowStyle);
                static SKPoint Pixel(Point p)=>new((float)p.X,(float)p.Y);
                paint.StrokeCap=SKStrokeCap.Butt;
                paint.StrokeJoin=SKStrokeJoin.Miter;
                if (geometry.Shaft) canvas.DrawLine(Pixel(geometry.From),Pixel(geometry.To),paint);
                void Head(Point tip,Vector direction)
                {
                    using var path=new SKPath();
                    path.MoveTo(Pixel(tip-direction+geometry.Side));
                    path.LineTo(Pixel(tip));
                    path.LineTo(Pixel(tip-direction-geometry.Side));
                    if (ArrowStyle!=1)
                    {
                        path.Close();
                        paint.Style=SKPaintStyle.Fill;
                    }
                    canvas.DrawPath(path,paint);
                }
                Head(b,geometry.Head);
                if (ArrowStyle==2) Head(a,-geometry.Head);
                break;
            default:
                using (var stroke=Path()) canvas.DrawPath(stroke,paint);
                break;
        }
    }
}
