using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

public partial class Review
{
    static void DrawRedaction(Graphics g, Bitmap source, Mark mark, Rectangle bounds, Rectangle? clip = null)
    {
        var rect = Desktop.Between(mark.A,mark.B);
        if (mark.Kind == "cover")
        {
            var fill = mark.CustomFill ? Color.FromArgb(255,Color.FromArgb(mark.ColorArgb)) : Color.Black;
            using (var brush = new SolidBrush(fill)) g.FillRectangle(brush,rect);
            return;
        }
        var visible = Rectangle.Intersect(rect, clip ?? bounds);
        if (visible.Width < 1 || visible.Height < 1) return;
        int size = Math.Max(2,Math.Min(128,mark.BlockSize));
        int top = rect.Top + (visible.Top - rect.Top) / size * size;
        int left = rect.Left + (visible.Left - rect.Left) / size * size;
        for (int y = top; y < visible.Bottom; y += size)
            for (int x = left; x < visible.Right; x += size)
            {
                var block = Rectangle.Intersect(rect,new Rectangle(x,y,size,size));
                int sampleX = Math.Max(bounds.Left,Math.Min(bounds.Right-1,block.X+block.Width/2));
                int sampleY = Math.Max(bounds.Top,Math.Min(bounds.Bottom-1,block.Y+block.Height/2));
                using (var brush = new SolidBrush(source.GetPixel(sampleX,sampleY))) g.FillRectangle(brush,block);
            }
    }

    void DrawMagnification(Graphics g, Bitmap source, Mark mark, Rectangle bounds, Region sourceMask,
                           Mark replaced, Mark preview)
    {
        var box = Desktop.Between(mark.A,mark.B);
        if (box.Width < 2 || box.Height < 2) return;
        int zoom = Math.Max(2,Math.Min(5,mark.Magnification));
        int width = (box.Width + zoom - 1) / zoom, height = (box.Height + zoom - 1) / zoom;
        var sample = new Rectangle(box.X+(box.Width-width)/2,box.Y+(box.Height-height)/2,width,height);
        var visible = Rectangle.Intersect(sample,bounds);
        if (visible.Width < 1 || visible.Height < 1) return;
        var destination = new Rectangle(box.X+(visible.X-sample.X)*zoom,box.Y+(visible.Y-sample.Y)*zoom,
            visible.Width*zoom,visible.Height*zoom);
        using (var pixels = new Bitmap(visible.Width,visible.Height,PixelFormat.Format32bppArgb))
        {
            using (var layer = Graphics.FromImage(pixels))
            {
                layer.TranslateTransform(-visible.X,-visible.Y);
                if (sourceMask != null) layer.IntersectClip(sourceMask);
                layer.DrawImageUnscaled(source,0,0);
                // Masks apply to the pixels sampled by the lens even when they sit above it in the mark list.
                foreach (var original in Info.Marks)
                {
                    var mask = original == replaced && preview != null ? preview : original;
                    if (mask.IsRedaction && Desktop.Between(mask.A,mask.B).IntersectsWith(visible))
                        DrawRedaction(layer,source,mask,bounds,visible);
                }
            }
            var state = g.Save();
            try
            {
                g.IntersectClip(box);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(pixels,destination,0,0,pixels.Width,pixels.Height,GraphicsUnit.Pixel);
            }
            finally { g.Restore(state); }
        }
        using (var pen = new Pen(Color.FromArgb(mark.ColorArgb),Math.Max(1,mark.Width))) g.DrawRectangle(pen,box);
    }
}
