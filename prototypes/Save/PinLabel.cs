using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record PinMark
{
    internal static void Renumber(PinMark[] list)
    {
        int count=0;
        for (int i=0;i<list.Length;i++)
        {
            if (list[i].Tool!=PinTool.Number) continue;
            var label=list[i].Label!;
            string text=PinLabel.Sequence(++count,label.Style);
            if (text!=label.Text) list[i]=list[i] with { Label=label with { Text=text } };
        }
    }

    private (FormattedText Text,Size Size,IBrush Fill,IBrush Ink) LayoutLabel()
    {
        var label=Label!;
        bool number=Tool==PinTool.Number;
        var color=Avalonia.Media.Color.FromUInt32(Color);
        var ink=new SolidColorBrush(color,LabelOpacity);
        IBrush contrast=BlackContrast ? new SolidColorBrush(Avalonia.Media.Color.FromRgb(27,35,33)) : Brushes.White;
        var family=number ? new FontFamily("Segoe UI, Arial, sans-serif") :
            new FontFamily("Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC");
        var face=new Typeface(family,weight:number || Tool==PinTool.Watermark ? FontWeight.Bold : FontWeight.Normal);
        var text=new FormattedText(label.Text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
            face,label.EffectiveSize,number && label.Shape!=1 ? contrast : ink);
        var size=number ? new Size(Math.Max(label.Size*2,Math.Ceiling(label.Size*(.8*label.Text.Length+.6))),label.Size*2)
            : new Size(Math.Ceiling(text.WidthIncludingTrailingWhitespace)+4,Math.Ceiling(text.Height)+4);
        if (size.Width>16384 || size.Height>16384 || size.Width*size.Height>16777216)
            throw new IOException("文字区域过大，请减小字号或拆分标注。");
        return (text,size,label.Shape==1 ? contrast : ink,ink);
    }

    internal MarkPoint[] SelectionPoints()
    {
        if (Label==null) return Points;
        var size=LayoutLabel().Size;
        return Label.Corners(Points[0], (float)size.Width, (float)size.Height, Tool == PinTool.Number);
    }

    private void DrawLabel(SKCanvas canvas)
    {
        var (text,size,fill,ink)=LayoutLabel();
        int w=(int)size.Width,h=(int)size.Height;
        // Preserve the full 1.0.1 badge diameter. An outlined badge extends
        // by half the pen width beyond its logical bounds on every side.
        int padding=Tool==PinTool.Number && Label!.Shape==1 ? (int)Math.Ceiling(h/28d) : 0;
        var dimensions=new PixelSize(w+padding*2,h+padding*2);
        using var surface=new RenderTargetBitmap(dimensions,new Vector(96,96));
        using (var dc=surface.CreateDrawingContext())
        // LCD subpixel text assumes an opaque background and corrupts transparent glyph edges.
        using (dc.PushTextOptions(new TextOptions { TextRenderingMode=TextRenderingMode.Antialias }))
        {
            if (Tool==PinTool.Number)
            {
                var box=new Rect(padding,padding,w,h);
                if (Label!.Shape==2) dc.DrawRectangle(fill,null,box,h*.2,h*.2);
                else dc.DrawEllipse(fill,Label.Shape==1 ? new Pen(ink,Math.Max(1,h/14d)) : null,
                    box.Center,box.Width/2,box.Height/2);
                dc.DrawText(text,new Point(padding+(w-text.Width)/2,padding+(h-text.Height)/2));
            }
            else dc.DrawText(text,new Point(2,2));
        }
        using var pixels=new SKBitmap(dimensions.Width,dimensions.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        using (var buffer=new LockedFramebuffer(pixels.GetPixels(),dimensions,pixels.RowBytes,
            new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul,()=>{}))
            surface.CopyPixels(buffer);
        canvas.Save();
        canvas.Translate(Points[0].X,Points[0].Y);
        canvas.RotateDegrees(-90*(Label!.Orientation&3));
        if ((Label.Orientation&4)!=0) canvas.Scale(-1,1);
        if (Tool==PinTool.Number) canvas.Translate(-w/2-padding,-h/2-padding);
        canvas.DrawBitmap(pixels,0,0);
        canvas.Restore();
    }
}
