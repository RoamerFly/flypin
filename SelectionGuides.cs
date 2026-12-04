using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal partial class Selector
{
    Timer guideTimer;
    bool altHeld;
    Point guidePointer;

    bool GuidesVisible
    {
        get { return InkPreferences.GuideMode==1 || (InkPreferences.GuideMode==0 && altHeld); }
    }
    void InitializeGuides()
    {
        // A child canvas can own the mouse and keyboard while the selection is annotated.
        guideTimer=new Timer {Interval=35};
        guideTimer.Tick+=(s,e)=>{
            bool alt=ContainsFocus && (ModifierKeys & Keys.Alt)!=0;
            var mouse=Cursor.Position;
            bool changed=altHeld!=alt && InkPreferences.GuideMode==0;
            altHeld=alt;
            if(!liveView && (changed || ((GuidesVisible || magnifier) && mouse!=guidePointer)))
                Invalidate(true);
            guidePointer=mouse;
        };
        Shown+=(s,e)=>guideTimer.Start();
    }
    void PaintGuides(Graphics g,Rectangle area)
    {
        if(previous!=null || liveView || (!GuidesVisible && !magnifier)) return;
        var mouse=PointToClient(Cursor.Position);
        if(!ClientRectangle.Contains(mouse)) return;
        var monitor=Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(PointToScreen(mouse)).Bounds));
        if(GuidesVisible)
        {
            using(var line=new Pen(Color.FromArgb(213,Aurora.Mint)))
            {
                line.DashStyle=DashStyle.Dash;
                if(!area.IsEmpty)
                {
                    int right=area.Right-1,bottom=area.Bottom-1;
                    if(InkPreferences.GuideEdges)
                    {
                        foreach(int x in new[]{area.Left,right})
                        {
                            g.DrawLine(line,x,0,x,area.Top);
                            g.DrawLine(line,x,bottom,x,ClientSize.Height);
                        }
                        foreach(int y in new[]{area.Top,bottom})
                        {
                            g.DrawLine(line,0,y,area.Left,y);
                            g.DrawLine(line,right,y,ClientSize.Width,y);
                        }
                    }
                    if(InkPreferences.GuideCenter)
                    {
                        var center=Desktop.Center(area);
                        g.DrawLine(line,center.X,0,center.X,ClientSize.Height);
                        g.DrawLine(line,0,center.Y,ClientSize.Width,center.Y);
                    }
                    if(InkPreferences.GuideThirds && area.Width>=3 && area.Height>=3)
                    {
                        line.Color=Color.FromArgb(222,Color.White);
                        for(int i=1;i<=2;i++)
                        {
                            int x=area.Left+area.Width*i/3,y=area.Top+area.Height*i/3;
                            g.DrawLine(line,x,area.Top,x,bottom);
                            g.DrawLine(line,area.Left,y,right,y);
                        }
                    }
                }
                if(InkPreferences.GuideCursor)
                {
                    line.Color=Color.FromArgb(235,Color.White);
                    line.DashStyle=DashStyle.Dot;
                    g.DrawLine(line,monitor.Left,mouse.Y,monitor.Right-1,mouse.Y);
                    g.DrawLine(line,mouse.X,monitor.Top,mouse.X,monitor.Bottom-1);
                }
            }
        }
        if(magnifier || (GuidesVisible && InkPreferences.GuideMagnifier))
            PaintMagnifiedPixels(g,mouse,monitor);
    }
    void PaintMagnifiedPixels(Graphics g,Point mouse,Rectangle monitor)
    {
        int cell=InkPreferences.MagnifierZoom;
        int side=Math.Min(113,Math.Min(monitor.Width,monitor.Height));
        if(side<3) return;
        int x=mouse.X+18, y=mouse.Y-side-8;
        if(x+side>monitor.Right) x=mouse.X-side-18;
        if(y<monitor.Top) y=mouse.Y+48;
        var box=new Rectangle(Clamp(x,monitor.Left,monitor.Right-side),Clamp(y,monitor.Top,monitor.Bottom-side),side,side);
        int radius=(side+cell*2-1)/(2*cell);
        var source=Rectangle.Intersect(ClientRectangle,new Rectangle(mouse.X-radius,mouse.Y-radius,2*radius+1,2*radius+1));
        int cx=box.Left+(side-cell)/2, cy=box.Top+(side-cell)/2;
        var dest=new Rectangle(cx+(source.X-mouse.X)*cell,cy+(source.Y-mouse.Y)*cell,source.Width*cell,source.Height*cell);
        var state=g.Save();
        g.SetClip(box,CombineMode.Intersect);
        g.FillRectangle(Brushes.Black,box);
        g.InterpolationMode=InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode=PixelOffsetMode.Half;
        g.DrawImage(frame,dest,source,GraphicsUnit.Pixel);
        using(var edge=new Pen(Aurora.Mint))
        {
            g.DrawRectangle(edge,cx,cy,Math.Max(1,cell-1),Math.Max(1,cell-1));
            g.DrawRectangle(edge,box.X,box.Y,side-1,side-1);
        }
        g.Restore(state);
    }
}
