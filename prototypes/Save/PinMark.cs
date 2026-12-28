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
            return Math.Abs(MathF.Sqrt(x*x/(w*w)+y*y/(h*h))-1)*Math.Min(w,h)<=reach;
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
            case PinTool.Magnify:
            case PinTool.Box: canvas.DrawRect(rect,paint); break;
            case PinTool.Ellipse: canvas.DrawOval(rect,paint); break;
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
                float dx=end.X-start.X,dy=end.Y-start.Y;
                float length=MathF.Sqrt(dx*dx+dy*dy);
                if (length<=0) return;
                float scale=Math.Min(.55f,4f*Width/length);
                dx*=scale;
                dy*=scale;
                float tail = ArrowStyle == 2 ? .7f : 0, tip = ArrowStyle == 1 ? 0 : .7f;
                canvas.DrawLine(start.X+dx*tail,start.Y+dy*tail,end.X-dx*tip,end.Y-dy*tip,paint);
                if (ArrowStyle != 1) paint.Style=SKPaintStyle.Fill;
                void Head(float x, float y, float vx, float vy)
                {
                    using var head = new SKPath();
                    head.MoveTo(x-vx+vy*.45f,y-vy-vx*.45f);
                    head.LineTo(x,y);
                    head.LineTo(x-vx-vy*.45f,y-vy+vx*.45f);
                    if (ArrowStyle != 1) head.Close();
                    canvas.DrawPath(head,paint);
                }
                Head(end.X,end.Y,dx,dy);
                if (ArrowStyle == 2) Head(start.X,start.Y,-dx,-dy);
                break;
            default:
                using (var stroke=Path()) canvas.DrawPath(stroke,paint);
                break;
        }
    }
}
