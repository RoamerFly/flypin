using Avalonia;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

// ScreenCast position and size are compositor coordinates. They are not
// PipeWire pixel coordinates and a window stream has no monitor origin.
internal readonly record struct CastMonitor(PixelRect Logical)
{
    internal static CastMonitor? Read(uint? kind,IReadOnlyDictionary<string,VariantValue> properties)
    {
        static (int,int)? Pair(VariantValue value)
        {
            if (value.Type!=VariantValueType.Struct || value.Count!=2 ||
                value.GetItem(0).Type!=VariantValueType.Int32 || value.GetItem(1).Type!=VariantValueType.Int32)
                return null;
            return (value.GetItem(0).GetInt32(),value.GetItem(1).GetInt32());
        }
        if (kind!=1 || !properties.TryGetValue("position",out var position) ||
            !properties.TryGetValue("size",out var size) ||
            Pair(position) is not (int x,int y) || Pair(size) is not (int w,int h) ||
            x is < -1000000 or > 1000000 || y is < -1000000 or > 1000000 ||
            w is < 1 or > 65536 || h is < 1 or > 65536) return null;
        return new CastMonitor(new(x,y,w,h));
    }

    internal (PixelRect Area,double Scale)? Match(IEnumerable<(PixelRect Area,double Scale)> screens)
    {
        (PixelRect Area,double Scale)? found = null;
        foreach (var (area,scale) in screens)
        {
            if (!double.IsFinite(scale) || scale<=0 ||
                Math.Abs(area.Width-Logical.Width*scale)>1 || Math.Abs(area.Height-Logical.Height*scale)>1)
                continue;
            // Some backends expose logical origins and scaled sizes. Never
            // choose among ambiguous matches on a mixed-scale desktop.
            if (area.Position!=Logical.Position &&
                (Math.Abs(area.X-Logical.X*scale)>1 || Math.Abs(area.Y-Logical.Y*scale)>1)) continue;
            if (found.HasValue) return null;
            found=(area,scale);
        }
        return found;
    }

    internal static PixelRect? Map(PixelRect area,PixelSize frame,PixelRect region)
    {
        if (frame.Width<=0 || frame.Height<=0 || area.Width<=0 || area.Height<=0 ||
            region.Width<=0 || region.Height<=0 || region.X<0 || region.Y<0 ||
            (long)region.X+region.Width>frame.Width || (long)region.Y+region.Height>frame.Height) return null;
        // A changed orientation or letterboxed stream cannot be located
        // from size alone. Allow one pixel of rounding at either edge.
        if (Math.Abs((long)frame.Width*area.Height-(long)frame.Height*area.Width)>
            (long)area.Width+area.Height+frame.Width+frame.Height) return null;
        static int Edge(int value,int length,int pixels,bool end) =>
            (int)(((long)value*length+(end ? pixels-1 : 0))/pixels);
        int left=Edge(region.X,area.Width,frame.Width,false);
        int top=Edge(region.Y,area.Height,frame.Height,false);
        return new(area.X+left,area.Y+top,Edge(region.Right,area.Width,frame.Width,true)-left,
            Edge(region.Bottom,area.Height,frame.Height,true)-top);
    }
}
