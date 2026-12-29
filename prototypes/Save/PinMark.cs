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

    private SKRectI VisibleBox(SKBitmap image)
    {
        var box=Bounds();
        var visible=new SKRectI(Math.Max(0,box.Left),Math.Max(0,box.Top),
            Math.Min(image.Width,box.Right),Math.Min(image.Height,box.Bottom));
        return visible.Width<=0 || visible.Height<=0 ? default : visible;
    }

    private void Pixelate(SKBitmap image,SKBitmap? original,SKRectI sourceArea)
    {
        var visible=VisibleBox(image);
        if (visible.IsEmpty) return;
        // The block grid belongs to the mark, not the current selection. A
        // later crop can cut a block on any side without shifting its centre.
        var box=Bounds();
        int step=Math.Clamp(Width,2,128);
        int left=box.Left+(visible.Left-box.Left)/step*step;
        int top=box.Top+(visible.Top-box.Top)/step*step;
        var pixels=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,uint>(image.GetPixelSpan());
        int stride=image.RowBytes/4;
        var input=original ?? image;
        var samples=System.Runtime.InteropServices.MemoryMarshal.Cast<byte,uint>(input.GetPixelSpan());
        int sampleStride=input.RowBytes/4;
        for (int y=top;y<visible.Bottom;y+=step)
        {
            int h=Math.Min(step,box.Bottom-y);
            int sampleY=Math.Clamp(y+h/2,visible.Top,visible.Bottom-1)-sourceArea.Top;
            int first=Math.Max(y,visible.Top);
            var row=pixels.Slice(first*stride+visible.Left,visible.Width);
            for (int x=left;x<visible.Right;x+=step)
            {
                int w=Math.Min(step,box.Right-x);
                int sampleX=Math.Clamp(x+w/2,visible.Left,visible.Right-1)-sourceArea.Left;
                uint center=samples[sampleY*sampleStride+sampleX];
                // Replace the entire premultiplied pixel. Blending a clear
                // sample over a confidential image would reveal that image.
                row[(Math.Max(x,visible.Left)-visible.Left)..(Math.Min(x+w,visible.Right)-visible.Left)].Fill(center);
            }
            for (int i=first+1;i<Math.Min(y+h,visible.Bottom);i++)
                row.CopyTo(pixels.Slice(i*stride+visible.Left,visible.Width));
        }
        image.NotifyPixelsChanged();
    }

    private SKRectI LensSample()
    {
        var box=Bounds();
        int w=(box.Width+Factor-1)/Factor,h=(box.Height+Factor-1)/Factor;
        return SKRectI.Create(box.Left+(box.Width-w)/2,box.Top+(box.Height-h)/2,w,h);
    }

    // Lenses sample the masked image; mosaics must not resample other
    // mosaics or ink. Limit each snapshot to the union of its source areas.
    private static SKBitmap? SnapshotSamples(SKBitmap input,PinMark[] marks,PinTool tool,out SKRectI area)
    {
        area=default;
        foreach (var m in marks)
        {
            if (m.Tool!=tool) continue;
            var box=m.Bounds();
            if (tool==PinTool.Magnify && (box.Width<2 || box.Height<2)) continue;
            var sample=tool==PinTool.Mosaic ? m.VisibleBox(input) : m.LensSample();
            if (sample.IsEmpty) continue;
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
        bool lens=marks.Any(m=>m.Tool==PinTool.Magnify);
        int lastMask=Array.FindLastIndex(marks,m=>m.Tool==PinTool.Mosaic);
        if (lastMask>=0 || lens)
        {
            // No sample, even one in a different block, may copy the content
            // underneath a solid cover. Reapply the cover in layer order below.
            using var before=new SKCanvas(input);
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Cover) mark.Draw(before);
        }
        // A single first mosaic can safely read its own disjoint source
        // blocks in place. Preserve source pixels when annotations precede it.
        SKRectI sourceArea=default;
        bool preserve=lastMask>=0 && (lastMask>0 || lens || marks.Any(m=>m.Tool==PinTool.Spotlight));
        using var source=preserve ? SnapshotSamples(input,marks,PinTool.Mosaic,out sourceArea) : null;
        if (lens && lastMask>=0)
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Mosaic) mark.Pixelate(input,source,sourceArea);
        using var ink=new SKCanvas(input);
        ink.Translate(-rect.X,-rect.Y);
        if (lens && lastMask>=0)
            foreach (var mark in marks)
                if (mark.Tool==PinTool.Cover) mark.Draw(ink);
        using var masked=SnapshotSamples(input,marks,PinTool.Magnify,out var area);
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
            if (mark.Tool==PinTool.Spotlight) continue;
            if (mark.Tool==PinTool.Mosaic)
            {
                ink.Flush();
                mark.Pixelate(input,source,sourceArea);
                continue;
            }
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
        // Neither a lens nor a later mosaic may overwrite a solid cover.
        if (masked!=null || lastMask>=0)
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
