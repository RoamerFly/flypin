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
        return ratio is PixelExtent size ? WithAspectRatio(r,candidate,frame,horizontal,vertical,size) : candidate;
    }

    public static PixelBox Resize(PixelBox before, PixelBox candidate, PixelExtent frame, SelectionEdge edge, PixelExtent ratio)
    {
        int horizontal = edge == SelectionEdge.Left ? -1 : edge == SelectionEdge.Right ? 1 : 0;
        int vertical = edge == SelectionEdge.Up ? -1 : edge == SelectionEdge.Down ? 1 : 0;
        return WithAspectRatio(before,candidate,frame,horizontal,vertical,ratio);
    }

    private static PixelBox WithAspectRatio(PixelBox before, PixelBox candidate, PixelExtent frame,
        int horizontal, int vertical, PixelExtent ratio)
    {
        if (ratio.Width <= 0 || ratio.Height <= 0) return candidate;
        double aspect = (double)ratio.Width / ratio.Height;
        int cx = before.X + before.Width/2, cy = before.Y + before.Height/2;
        int availableWidth = horizontal < 0 ? before.Right : horizontal > 0 ? frame.Width - before.X :
            2 * Math.Min(cx,frame.Width-cx);
        int availableHeight = vertical < 0 ? before.Bottom : vertical > 0 ? frame.Height - before.Y :
            2 * Math.Min(cy,frame.Height-cy);

        // The classic picker takes the larger relative change at a corner. Even
        // vertical drags first round and constrain width, then derive height.
        bool useWidth = horizontal != 0 && (vertical == 0 ||
            Math.Abs((double)candidate.Width / before.Width - 1) >= Math.Abs((double)candidate.Height / before.Height - 1));
        double minWidth = Math.Ceiling(Math.Max(2,2 * aspect));
        double maxWidth = Math.Min(availableWidth,Math.Floor(availableHeight * aspect));
        if (maxWidth < minWidth) return before;
        int width = (int)Math.Clamp(Math.Round(useWidth ? candidate.Width : candidate.Height * aspect),minWidth,maxWidth);
        int height = (int)Math.Clamp(Math.Round(width / aspect),2,availableHeight);
        int x = horizontal < 0 ? before.Right - width : horizontal > 0 ? before.X : cx - width/2;
        int y = vertical < 0 ? before.Bottom - height : vertical > 0 ? before.Y : cy - height/2;
        return new(x,y,width,height);
    }
}
