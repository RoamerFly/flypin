using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace FlyPin.Desktop;

internal readonly record struct PinCrop(int X, int Y, int Width, int Height)
{
    public bool Fits(PixelSize size) => X>=0 && Y>=0 && Width>0 && Height>0 &&
        Width<=size.Width-X && Height<=size.Height-Y;
}

internal readonly record struct PinTransform(int Rotation, bool Mirror, bool Gray, bool Inverse, int Brightness,
    PinCrop? Crop = null)
{
    public PixelSize Oriented(PixelSize raw) => Rotation%2==0 ? raw : new PixelSize(raw.Height,raw.Width);

    public PinTransform Apply(int action, PixelSize raw)
    {
        var next = Change(action);
        var size = Oriented(raw);
        if (Crop is not { } c || action==0) return next;
        var transformed = action switch
        {
            1 => new PinCrop(size.Height-c.Y-c.Height,c.X,c.Height,c.Width),
            2 => new PinCrop(c.Y,size.Width-c.X-c.Width,c.Height,c.Width),
            3 => c with { X = size.Width-c.X-c.Width },
            4 => c with { Y = size.Height-c.Y-c.Height },
            _ => c
        };
        return next with { Crop = transformed };
    }

    private PinTransform Change(int action) => action switch
    {
        0 => default,
        1 or 2 => this with { Rotation = (Rotation+((action==1) != Mirror ? 1 : 3))%4 },
        3 => this with { Mirror = !Mirror },
        4 => this with { Mirror = !Mirror, Rotation = (Rotation+2)%4 },
        5 => this with { Gray = !Gray },
        6 => this with { Inverse = !Inverse },
        7 => this with { Brightness = Math.Min(10,Brightness+1) },
        8 => this with { Brightness = Math.Max(-10,Brightness-1) },
        _ => this
    };

    // Invert the view transform to avoid copying an entire screenshot on every pan.
    private PixelRect SourceRect(PinCrop c,PixelSize raw)
    {
        int x = Mirror ? Oriented(raw).Width-c.X-c.Width : c.X;
        return Rotation switch
        {
            1 => new PixelRect(c.Y,raw.Height-x-c.Width,c.Height,c.Width),
            2 => new PixelRect(raw.Width-x-c.Width,raw.Height-c.Y-c.Height,c.Width,c.Height),
            3 => new PixelRect(raw.Width-c.Y-c.Height,x,c.Height,c.Width),
            _ => new PixelRect(x,c.Y,c.Width,c.Height)
        };
    }

    private SKColorFilter? Filter()
    {
        if (!Gray && !Inverse && Brightness==0) return null;
        float sign = Inverse ? -1 : 1;
        float offset = (Inverse ? 1 : 0)+Brightness/10f;
        float r = .299f*sign, g = .587f*sign, b = .114f*sign;
        return SKColorFilter.CreateColorMatrix(Gray ? new float[] {
            r,g,b,0,offset, r,g,b,0,offset, r,g,b,0,offset, 0,0,0,1,0
        } : new float[] {
            sign,0,0,0,offset, 0,sign,0,0,offset, 0,0,sign,0,offset, 0,0,0,1,0
        });
    }

    internal Point ViewPoint(PixelSize raw,MarkPoint p)
    {
        var point = Rotation switch {
            1 => new Point(raw.Height-p.Y,p.X),
            2 => new Point(raw.Width-p.X,raw.Height-p.Y),
            3 => new Point(p.Y,raw.Width-p.X),
            _ => new Point(p.X,p.Y)
        };
        double x=Mirror ? Oriented(raw).Width-point.X : point.X;
        return new Point(x-(Crop?.X ?? 0),point.Y-(Crop?.Y ?? 0));
    }

    internal MarkPoint OriginalPoint(PixelSize raw, float x,float y)
    {
        x+=Crop?.X ?? 0;
        y+=Crop?.Y ?? 0;
        if (Mirror) x=Oriented(raw).Width-x;
        return Rotation switch {
            1 => new(y,raw.Height-x),
            2 => new(raw.Width-x,raw.Height-y),
            3 => new(raw.Width-y,x),
            _ => new(x,y)
        };
    }

    public Bitmap? Render(Bitmap source, PinMark[]? marks = null)
    {
        if (this == default && marks is not { Length: >0 }) return null;
        var size = source.PixelSize;
        var full = Oriented(size);
        var crop = Crop ?? new PinCrop(0,0,full.Width,full.Height);
        if (!crop.Fits(full)) throw new IOException("裁剪范围超出图片。");
        // Clipping a cubic before rasterizing changes Skia's tessellation at crop edges.
        bool direct=source.Format==PixelFormat.Bgra8888 &&
            source.AlphaFormat is AlphaFormat.Premul or AlphaFormat.Opaque;
        bool subset=direct && Crop!=null && marks?.Any(m=>m.Samples || m.Tool==PinTool.Curve)!=true;
        var rect=subset ? SourceRect(crop,size) : new PixelRect(0,0,size.Width,size.Height);
        using var input = new SKBitmap(rect.Width,rect.Height,SKColorType.Bgra8888,
            direct && source.AlphaFormat == AlphaFormat.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        if (direct)
            source.CopyPixels(rect,input.GetPixels(),input.ByteCount,input.RowBytes);
        else
        {
            using var buffer = new LockedFramebuffer(input.GetPixels(),size,input.RowBytes,new Vector(96,96),
                PixelFormat.Bgra8888,AlphaFormat.Premul,() => { });
            source.CopyPixels(buffer);
        }
        if (marks is { Length: >0 })
        {
            PinMark.Composite(input,rect,marks);
        }
        var target = new PixelSize(crop.Width,crop.Height);
        // Draw into the actual returned framebuffer rather than copying a second full-size raster.
        var output=new WriteableBitmap(target,new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        try
        {
            using var buffer=output.Lock();
            var info=new SKImageInfo(target.Width,target.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using var surface=SKSurface.Create(info,buffer.Address,buffer.RowBytes)
                ?? throw new IOException("无法创建贴图绘制区域。");
            using var filter=Filter();
            using var paint=new SKPaint { BlendMode=SKBlendMode.Src,ColorFilter=filter };
            var canvas=surface.Canvas;
            canvas.Translate(full.Width/2f-crop.X,full.Height/2f-crop.Y);
            if (Mirror) canvas.Scale(-1,1);
            canvas.RotateDegrees(Rotation*90);
            canvas.DrawBitmap(input,rect.X-size.Width/2f,rect.Y-size.Height/2f,paint);
            surface.Flush();
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }
}
