using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

internal static class AccessibleCapture
{
    static int readingProvider;
    // UI Automation providers run in other processes. Limit traversal and never wait from the selector.
    internal static Rectangle ElementAt(IntPtr window, Point point)
    {
        if(Interlocked.CompareExchange(ref readingProvider,1,0)!=0) return Rectangle.Empty;
        try
        {
            var budget = Stopwatch.StartNew();
            int visited = 0;
            var root = AutomationElement.FromHandle(window);
            return Search(root,point,Desktop.Bounds(window),budget,ref visited,0);
        }
        catch (ElementNotAvailableException) { return Rectangle.Empty; }
        catch (COMException) { return Rectangle.Empty; }
        catch (InvalidOperationException) { return Rectangle.Empty; }
        catch (ArgumentException) { return Rectangle.Empty; }
        catch (UnauthorizedAccessException) { return Rectangle.Empty; }
        finally { Interlocked.Exchange(ref readingProvider,0); }
    }

    static Rectangle Search(AutomationElement element, Point point, Rectangle region, Stopwatch budget,
                            ref int visited, int depth)
    {
        var cursor = TreeWalker.ControlViewWalker;
        var best = region;
        if (depth >= 20 || budget.ElapsedMilliseconds >= 160 || visited >= 240) return best;
        for (var child=cursor.GetFirstChild(element); child!=null && visited<240 && budget.ElapsedMilliseconds<160;
             child=cursor.GetNextSibling(child))
        {
            visited++;
            var edge = child.Current.BoundingRectangle;
            if (edge.IsEmpty || !edge.Contains(point.X,point.Y) || child.Current.IsOffscreen) continue;
            var rect=Rectangle.Intersect(region,Rectangle.FromLTRB((int)Math.Floor(edge.Left),(int)Math.Floor(edge.Top),
                (int)Math.Ceiling(edge.Right),(int)Math.Ceiling(edge.Bottom)));
            if (rect.Width<2 || rect.Height<2 || !rect.Contains(point)) continue;
            var candidate=Search(child,point,rect,budget,ref visited,depth+1);
            if ((long)candidate.Width*candidate.Height<(long)best.Width*best.Height) best=candidate;
        }
        return best;
    }
}

internal partial class Selector
{
    Task<Rectangle> elementLookup;
    Rectangle elementBounds;
    IntPtr elementWindow;
    Point elementPoint;

    Rectangle ElementBounds(IntPtr window, Point point)
    {
        var native=Desktop.ElementAt(window,point);
        if (window==IntPtr.Zero) return native;
        if (elementLookup!=null && elementLookup.IsCompleted)
        {
            elementBounds=elementLookup.Status==TaskStatus.RanToCompletion ? elementLookup.Result : Rectangle.Empty;
            elementLookup=null;
        }
        bool nearby=elementWindow==window && Math.Abs(point.X-elementPoint.X)<=5 && Math.Abs(point.Y-elementPoint.Y)<=5;
        if (!nearby && elementLookup==null && !dragging)
        {
            elementPoint=point;
            elementWindow=window;
            elementBounds=Rectangle.Empty;
            elementLookup=Task.Run(()=>AccessibleCapture.ElementAt(window,point));
            elementLookup.ContinueWith(task=>{
                try { BeginInvoke((Action)(()=>{ if(!IsDisposed && elements && selected.IsEmpty) Invalidate(); })); }
                catch (InvalidOperationException) { }
            },TaskScheduler.Default);
        }
        return nearby && elementBounds.Contains(point) &&
            (long)elementBounds.Width*elementBounds.Height < (long)native.Width*native.Height ? elementBounds : native;
    }
}
