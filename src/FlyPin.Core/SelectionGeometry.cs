namespace FlyPin.Core;

public readonly record struct PixelExtent(int Width, int Height);
public enum SelectionEdge { Left, Right, Up, Down }

public static class SelectionGeometry
{
    private static int Shift(int value, int delta, int min, int max) =>
        (int)Math.Clamp((long)value + delta, min, max);

    // A zero handle moves the selection. Other handles resize the corresponding
    // edge or corner, with the opposite edge anchored inside the original frame.
    public static PixelBox Drag(PixelBox r, PixelExtent frame, int dx, int dy, int horizontal, int vertical, PixelExtent? ratio)
    {
        if (horizontal == 0 && vertical == 0)
            return new(Shift(r.X,dx,0,frame.Width-r.Width),Shift(r.Y,dy,0,frame.Height-r.Height),r.Width,r.Height);
        int l = horizontal < 0 ? Shift(r.X,dx,0,r.Right-2) : r.X;
        int t = vertical < 0 ? Shift(r.Y,dy,0,r.Bottom-2) : r.Y;
        int right = horizontal > 0 ? Shift(r.Right,dx,r.X+2,frame.Width) : r.Right;
        int bottom = vertical > 0 ? Shift(r.Bottom,dy,r.Y+2,frame.Height) : r.Bottom;
        var candidate = new PixelBox(l,t,right-l,bottom-t);
        if (ratio is not PixelExtent size) return candidate;
        if (horizontal == 0 || vertical == 0)
            return Resize(r,candidate,frame,horizontal < 0 ? SelectionEdge.Left : horizontal > 0 ? SelectionEdge.Right :
                vertical < 0 ? SelectionEdge.Up : SelectionEdge.Down,size);
        bool byWidth = Math.Abs((double)candidate.Width/r.Width-1) >= Math.Abs((double)candidate.Height/r.Height-1);
        double maxScale = Math.Min((horizontal < 0 ? r.Right : frame.Width-r.X)/(double)size.Width,
            (vertical < 0 ? r.Bottom : frame.Height-r.Y)/(double)size.Height);
        double scale = Math.Min(maxScale,byWidth ? (double)candidate.Width/size.Width : (double)candidate.Height/size.Height);
        scale = Math.Min(maxScale,Math.Max(scale,2.0/Math.Min(size.Width,size.Height)));
        int w = (int)Math.Round(size.Width*scale), h = (int)Math.Round(size.Height*scale);
        return new(horizontal < 0 ? r.Right-w : r.X, vertical < 0 ? r.Bottom-h : r.Y,w,h);
    }

    public static PixelBox Resize(PixelBox before, PixelBox candidate, PixelExtent frame, SelectionEdge edge, PixelExtent ratio)
    {
        bool horizontal = edge is SelectionEdge.Left or SelectionEdge.Right;
        int cx = before.X + before.Width/2, cy = before.Y + before.Height/2;
        int maxW = horizontal ? (edge == SelectionEdge.Left ? before.Right : frame.Width-before.X) : 2*Math.Min(cx,frame.Width-cx);
        int maxH = !horizontal ? (edge == SelectionEdge.Up ? before.Bottom : frame.Height-before.Y) : 2*Math.Min(cy,frame.Height-cy);
        if (candidate == before) return before;
        double aspect = (double)ratio.Width/ratio.Height;
        int width = horizontal ? Math.Min(candidate.Width,(int)Math.Floor(maxH*aspect)) :
            (int)Math.Round(Math.Min(candidate.Height,Math.Floor(maxW/aspect))*aspect);
        int height = horizontal ? (int)Math.Round(width/aspect) : Math.Min(candidate.Height,(int)Math.Floor(maxW/aspect));
        if (width < 2 || height < 2 || width > maxW || height > maxH ||
            (candidate.Width > before.Width && width < before.Width) ||
            (candidate.Height > before.Height && height < before.Height)) return before;
        int x = horizontal ? (edge == SelectionEdge.Left ? before.Right-width : before.X) : cx-width/2;
        int y = !horizontal ? (edge == SelectionEdge.Up ? before.Bottom-height : before.Y) : cy-height/2;
        return new(x,y,width,height);
    }
}
