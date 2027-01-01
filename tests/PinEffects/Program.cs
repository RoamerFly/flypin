using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FlyPin.Desktop;
using SkiaSharp;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
        using var raw = new SKBitmap(73,48,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Red);
        raw.SetPixel(1,2,SKColors.Blue);
        raw.SetPixel(11,30,new SKColor(0,255,0,128));
        raw.SetPixel(64,34,SKColors.Transparent);
        using var original = new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,raw.GetPixels(),
            new PixelSize(raw.Width,raw.Height),new Vector(96,96),raw.RowBytes);
        SKBitmap Transform(PinTransform effect,PinMark[]? layer=null)
        {
            using var view = effect.Render(original,layer);
            using var stream = new MemoryStream();
            (view ?? original).Save(stream,new PngBitmapEncoderOptions());
            return SKBitmap.Decode(stream.ToArray());
        }

        var value = new PinTransform();
        int x=1,y=2,w=73,h=48;
        foreach (int action in new[] {1,3,1,4,2,3,4,2,1,3})
        {
            (x,y,w,h) = action switch {
                1 => (h-1-y,x,h,w), 2 => (y,w-1-x,h,w),
                3 => (w-1-x,y,w,h), _ => (x,h-1-y,w,h)
            };
            value = value.Apply(action,original.PixelSize);
            using var image = Transform(value);
            if (image.Width!=w || image.Height!=h || image.GetPixel(x,y)!=SKColors.Blue)
                throw new Exception($"Wrong orientation after {action}");
        }
        Console.WriteLine("PASS ten composed transforms on non-square odd-width source");
        value = value.Apply(0,original.PixelSize).Apply(5,original.PixelSize).Apply(6,original.PixelSize).Apply(7,original.PixelSize);
        using var gray = Transform(value);
        var p = gray.GetPixel(0,0);
        if (Math.Abs(p.Red-204)>2 || p.Red!=p.Blue || p.Red!=p.Green ||
            gray.GetPixel(11,30).Alpha!=128 || gray.GetPixel(64,34).Alpha!=0)
            throw new Exception($"Mixed filters changed luminance or alpha {p}");
        Console.WriteLine($"PASS gray inverse brightness {p}, alpha 0 and 128");
        foreach (int action in new[] {7,8})
        {
            for (int i=0;i<25;i++) value=value.Apply(action,original.PixelSize);
            using var image = Transform(value);
            if (value.Brightness!=(action==7 ? 10 : -10) ||
                image.GetPixel(0,0)!=(action==7 ? SKColors.White : SKColors.Black))
                throw new Exception("Brightness bounds");
        }
        using var reset = Transform(value.Apply(0,original.PixelSize));
        if (!reset.Bytes.SequenceEqual(raw.Bytes)) throw new Exception("Reset altered source");
        Console.WriteLine("PASS brightness extremes and byte-identical reset");
        int count = 0;
        foreach (bool mirror in new[] { false,true })
        for (int turn=0;turn<4;turn++)
        {
            var oriented = new PinTransform(turn,mirror,false,true,0);
            using var full = Transform(oriented);
            foreach (var crop in new[] { new PinCrop(0,0,36,39), new PinCrop(3,7,29,35),
                         new PinCrop(full.Width-17,full.Height-13,17,13) })
            {
                using var part = Transform(oriented with { Crop = crop });
                for (int row=0;row<crop.Height;row++)
                for (int col=0;col<crop.Width;col++)
                    if (part.GetPixel(col,row)!=full.GetPixel(crop.X+col,crop.Y+row))
                        throw new Exception($"Incorrect crop {crop} in {oriented}");
                count++;
            }
        }
        if (new PinCrop(int.MaxValue,0,3,3).Fits(original.PixelSize)) throw new Exception("Invalid bounds accepted");
        Console.WriteLine($"PASS {count} crop comparisons including all orientations and mirrored edges");
        using var large = new SKBitmap(3840,2160,SKColorType.Bgra8888,SKAlphaType.Premul);
        large.Erase(SKColors.Navy);
        large.SetPixel(3839,2159,SKColors.Red);
        using var screen = new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,large.GetPixels(),
            new PixelSize(3840,2160),new Vector(96,96),large.RowBytes);
        var corner = new PinTransform(0,false,false,false,0,new PinCrop(3680,2060,160,100));
        using var thumb = corner.Apply(1,screen.PixelSize).Render(screen);
        using var png = new MemoryStream();
        thumb!.Save(png,new PngBitmapEncoderOptions());
        using var rotated = SKBitmap.Decode(png.ToArray());
        if (rotated.Width!=100 || rotated.Height!=160 || rotated.GetPixel(0,159)!=SKColors.Red ||
            rotated.GetPixel(1,159)!=SKColors.Navy) throw new Exception("Lost final source pixel");
        Console.WriteLine("PASS 4K thumbnail rotation including final source pixel");
        var mark = new PinMark(PinTool.Cover,0xff00ff00,4,[new(10,8),new(34,30)]);
        if (!mark.Valid(original.PixelSize) || !mark.Hit(new(16,15),1) || mark.Hit(new(42,31),1))
            throw new Exception("Ink hit test");
        if (mark.Move(-500,800,original.PixelSize).Points[0]!=new MarkPoint(0,26))
            throw new Exception("Ink edge clamp");
        foreach (bool mirror in new[] {false,true})
        for (int turn=0;turn<4;turn++)
        {
            var edit = new PinTransform(turn,mirror,false,false,0,new PinCrop(3,4,40,41));
            using var painted = edit.Render(original,[mark]);
            using var encoded = new MemoryStream();
            painted!.Save(encoded,new PngBitmapEncoderOptions());
            using var result = SKBitmap.Decode(encoded.ToArray());
            for (int row=0;row<result.Height;row++)
            for (int col=0;col<result.Width;col++)
            {
                var pt=edit.OriginalPoint(original.PixelSize,col+.5f,row+.5f);
                var roundtrip=edit.ViewPoint(original.PixelSize,pt);
                if (roundtrip!=new Point(col+.5,row+.5)) throw new Exception("Ink inverse mapping");
                var expected=pt.X>=10 && pt.X<34 && pt.Y>=8 && pt.Y<30 ? SKColors.Lime :
                    raw.GetPixel((int)pt.X,(int)pt.Y);
                if (result.GetPixel(col,row)!=expected) throw new Exception($"Ink mismatch {edit} {col} {row}");
            }
        }
        Console.WriteLine("PASS eight mirrored crop orientations, ink hit test, edge clamp and inverse mapping");
        var pixelate=new PinMark(PinTool.Mosaic,0,6,[new(2,21),new(15,33)]);
        var lens=new PinMark(PinTool.Magnify,0xff000000,1,[new(0,16),new(32,48)]);
        var mask=new PinMark(PinTool.Cover,0xff00ffff,1,[new(10,29),new(13,32)]);
        if ((lens with {Factor=6}).Valid(original.PixelSize) || !lens.Valid(original.PixelSize))
            throw new Exception("Magnification range");
        using (var blocks=Transform(default,[pixelate]))
        {
            var sample=raw.GetPixel(11,30);
            for (int yy=27;yy<33;yy++)
            for (int xx=8;xx<14;xx++)
                if (blocks.GetPixel(xx,yy)!=sample) throw new Exception("Premultiplied mosaic");
            if (blocks.GetPixel(14,30)!=SKColors.Red) throw new Exception("Partial block");
        }
        foreach (var layers in new PinMark[][] { [mask,lens],[lens,mask],[pixelate,mask,lens],[lens,pixelate,mask] })
        {
            using var masked=Transform(default,layers);
            if (masked.GetPixel(6,28)!=SKColors.Cyan || masked.GetPixel(11,30)!=SKColors.Cyan)
                throw new Exception("Lens disclosed a covered pixel");
        }
        foreach (int zoom in new[] {2,3,4,5})
        {
            PinMark[] layer=[pixelate,lens with {Factor=zoom}];
            using var fullView=Transform(default,layer);
            foreach (bool mirror in new[] {false,true})
            for (int turn=0;turn<4;turn++)
            {
                var view=new PinTransform(turn,mirror,false,false,0,new PinCrop(6,5,40,40));
                using var part=Transform(view,layer);
                for (int yy=0;yy<part.Height;yy++)
                for (int xx=0;xx<part.Width;xx++)
                {
                    var pt=view.OriginalPoint(original.PixelSize,xx+.5f,yy+.5f);
                    if (part.GetPixel(xx,yy)!=fullView.GetPixel((int)pt.X,(int)pt.Y))
                        throw new Exception($"Lens crop mismatch {zoom} {view} {xx} {yy}");
                }
            }
        }
        Console.WriteLine("PASS transparent mosaic, partial block, four cover orders and 32 lens crops");
        if (PinLabel.Sequence(26,1)!="Z" || PinLabel.Sequence(27,1)!="AA" ||
            PinLabel.Sequence(703,2)!="aaa") throw new Exception("Letter sequence rollover");
        using var white=new SKBitmap(240,240,SKColorType.Bgra8888,SKAlphaType.Premul);
        white.Erase(SKColors.White);
        using var empty=new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,white.GetPixels(),
            new PixelSize(240,240),new Vector(96,96),white.RowBytes);
        byte[]? reference=null;
        for (int direction=0;direction<8;direction++)
        {
            var view=new PinTransform(direction&3,direction>=4,false,false,0);
            PinMark Place(PinTool tool,float x,float y,string text,int shape=0)
            {
                var point=view.OriginalPoint(empty.PixelSize,x,y);
                var m=new PinMark(tool,0xffeb394c,4,[point,point]){
                    Label=new PinLabel(text,18,direction,shape,shape,45) };
                if (!m.Valid(empty.PixelSize) || !m.Hit(point,0)) throw new Exception("Label hit or format");
                return m;
            }
            PinMark[] labels=[Place(PinTool.Text,22,24,"FlyPin 中文"),Place(PinTool.Watermark,22,70,"水印"),
                Place(PinTool.Number,45,145,"?",0),Place(PinTool.Number,110,145,"?",1),
                Place(PinTool.Number,175,145,"?",2)];
            PinMark.Renumber(labels);
            if (labels[2].Label!.Text!="1" || labels[3].Label!.Text!="B" || labels[4].Label!.Text!="c")
                throw new Exception("Mixed number styles");
            using var labeled=view.Render(empty,labels);
            using var bytes=new MemoryStream();
            labeled!.Save(bytes,new PngBitmapEncoderOptions());
            using var result=SKBitmap.Decode(bytes.ToArray());
            if (result.GetPixel(45,133)!=new SKColor(235,57,76) || result.Pixels.Any(p=>p.Red<230))
                throw new Exception("Unexpected label pixels");
            reference??=result.Bytes;
            if (!result.Bytes.SequenceEqual(reference)) throw new Exception("Label direction "+direction);
        }
        Console.WriteLine("PASS all eight label orientations, mixed badge styles and alphabet rollover");
        var stress=Enumerable.Range(1,100).Select(i=>{
            var pt=new MarkPoint(140+(i-1)%10*360,100+(i-1)/10*210);
            return new PinMark(PinTool.Number,0xffeb394c,4,[pt,pt]){
                Label=new PinLabel("1",18,0,0,0,45) };
        }).ToArray();
        PinMark.Renumber(stress);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        for (int repeat=0;repeat<5;repeat++)
        {
            using var painted=new PinTransform().Render(screen,stress);
            if (painted!.PixelSize!=screen.PixelSize) throw new Exception("Large image size changed");
        }
        Console.WriteLine($"PASS 4K 100 badges x5 in {timer.ElapsedMilliseconds} ms, process peak {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64/1048576} MiB");
        var spline=new PinMark(PinTool.Curve,0xffeb394c,4,[new(10,130),new(90,10),new(170,130)]);
        var straight=spline with { Tool=PinTool.Polyline };
        if (!spline.Valid(empty.PixelSize) || !straight.Valid(empty.PixelSize) ||
            !spline.Hit(new(45,62.5f),0) || spline.Hit(new(50,70),0) ||
            straight.Hit(new(45,62.5f),0) || !straight.Hit(new(50,70),0))
            throw new Exception("Spline hit differs from visible path");
        var moved=spline.Move(500,-500,empty.PixelSize,1);
        if (moved.Points[1]!=new MarkPoint(240,0) || spline.Points[1]!=new MarkPoint(90,10) ||
            moved.Points[0]!=spline.Points[0] || moved.Points[2]!=spline.Points[2])
            throw new Exception("Single node bounds or undo isolation");
        using var plain=new PinTransform().Render(empty,[spline]);
        using var expectedStream=new MemoryStream();
        plain!.Save(expectedStream,new PngBitmapEncoderOptions());
        using var control=SKBitmap.Decode(expectedStream.ToArray());
        for (int d=0;d<8;d++)
        {
            var view=new PinTransform(d&3,d>=4,false,false,0,new PinCrop(27,25,180,188));
            using var part=view.Render(empty,[spline]);
            using var bytes=new MemoryStream();
            part!.Save(bytes,new PngBitmapEncoderOptions());
            using var result=SKBitmap.Decode(bytes.ToArray());
            for (int yy=0;yy<result.Height;yy++)
            for (int xx=0;xx<result.Width;xx++)
            {
                var pt=view.OriginalPoint(empty.PixelSize,xx+.5f,yy+.5f);
                var actual=result.GetPixel(xx,yy);
                var expected=control.GetPixel((int)pt.X,(int)pt.Y);
                if (actual!=expected)
                    throw new Exception($"Spline crop {d} {xx} {yy} {expected} {actual}");
            }
        }
        Console.WriteLine("PASS spline hit, vertex clamp, immutable edit and eight cropped directions");
        CheckLiveFrames().GetAwaiter().GetResult();
        CheckWindowsPixelMap();
        CheckMacWindowPixels();
        CheckLensSamples();
        if (Environment.GetEnvironmentVariable("FLYPIN_INK_STRESS")=="1")
        {
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            PinMark[] layered=[..stress,spline,
                new PinMark(PinTool.Mosaic,0,12,[new(100,100),new(1340,900)]),
                new PinMark(PinTool.Magnify,0xffeb394c,4,[new(120,120),new(500,500)])];
            int frames=0, interval=0;
            timer.Restart();
            while (timer.Elapsed.TotalSeconds<120)
            {
                var transform=new PinTransform(frames&3,(frames&4)!=0,false,false,0);
                using (var painted=transform.Render(screen,layered))
                {
                    if (painted!.PixelSize!=transform.Oriented(screen.PixelSize))
                        throw new Exception("Unexpected output extent");
                }
                frames++;
                if (timer.Elapsed.TotalSeconds>=interval*15)
                {
                    process.Refresh();
                    Console.WriteLine($"sample {timer.Elapsed.TotalSeconds:F1}s {frames} frames private={process.PrivateMemorySize64/1048576} MiB working={process.WorkingSet64/1048576} MiB");
                    interval++;
                }
                Thread.Sleep(60);
            }
            Console.WriteLine($"PASS two minutes 4K mixed ink {frames} frames, process peak {process.PeakWorkingSet64/1048576} MiB");
        }
    }

    private static async Task CheckLiveFrames()
    {
        var cache=new LiveFrameBuffer();
        const int width=257,height=193;
        var raw=new byte[width*height*4];
        async Task Test(bool expected,bool first=false,bool transpose=false)
        {
            using var stream=new MemoryStream();
            stream.Write(raw);
            stream.WriteByte(137);
            stream.Position=0;
            bool changed=await cache.ReadChanged(stream,transpose ? height : width,
                transpose ? width : height,first,CancellationToken.None);
            if (changed!=expected || stream.ReadByte()!=137 || !cache.Pixels.AsSpan().SequenceEqual(raw))
                throw new Exception("Live buffer content or frame boundary");
        }
        await Test(true,true);
        await Test(false);
        await Test(true,true);
        foreach (int offset in new[]{0,65535,65536,131071,131072,raw.Length-1})
        {
            raw[offset]=255;
            await Test(true);
            await Test(false);
        }
        await Test(true,transpose:true);
        await Test(false,transpose:true);
        await Test(true);
        using var truncated=new MemoryStream(raw,0,raw.Length-1);
        try
        {
            await cache.ReadChanged(truncated,width,height,false,CancellationToken.None);
            throw new Exception("Accepted truncated frame");
        }
        catch (EndOfStreamException) { }
        await Test(true);
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        using var pending=new MemoryStream(raw);
        try
        {
            await cache.ReadChanged(pending,width,height,false,cancelled.Token);
            throw new Exception("Ignored cancellation");
        }
        catch (OperationCanceledException) { }
        await Test(true);
        Console.WriteLine("PASS duplicate frames, block edges, dimension changes, truncation and cancellation");
    }

    private static void CheckWindowsPixelMap()
    {
        int count=0;
        foreach (var (sw,sh,w,h) in new[] {
            (220,128,275,160),(73,49,110,74),(41,23,82,46),(137,91,91,61),
            (1,1,2,2),(11,7,1,1),(127,71,127,71),(32768,1,32767,1) })
        {
            var data=Enumerable.Range(1,sw*sh).Select(i=>unchecked(i*731123)).ToArray();
            var handle=System.Runtime.InteropServices.GCHandle.Alloc(data,System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var map=new WindowPixelMap(sw,sh,w,h);
                var full=new byte[w*h*4];
                map.Copy(handle.AddrOfPinnedObject(),0,0,w,h,full);
                foreach (var area in new[] {new PixelRect(0,0,w,h),new PixelRect(w-1,h-1,1,1),
                    new PixelRect(w/3,h/4,w-w/3,h-h/4),new PixelRect(0,0,1,1)})
                {
                    byte[] selected=new byte[area.Width*area.Height*4];
                    map.Copy(handle.AddrOfPinnedObject(),area.X,area.Y,area.Width,area.Height,selected);
                    for (int y=0;y<area.Height;y++)
                    for (int x=0;x<area.Width;x++)
                    {
                        int col=x+area.X,row=y+area.Y;
                        int sx=(int)Math.Floor((col+0.5)*sw/w);
                        int sy=(int)Math.Floor((row+0.5)*sh/h);
                        var pixel=BitConverter.ToInt32(selected,4*(y*area.Width+x));
                        if (pixel!=data[sy*sw+sx] || pixel!=BitConverter.ToInt32(full,4*(row*w+col)))
                            throw new Exception("DPI crop mismatch");
                        count++;
                    }
                }
            }
            finally { handle.Free(); }
        }
        Console.WriteLine($"PASS {count} Windows DPI pixel and crop comparisons");
    }

    private static void CheckMacWindowPixels()
    {
        foreach (int scale in new[]{1,2})
        {
            var size=MacWindowPixels.Size(73,49,scale);
            if (size!=new PixelSize(73*scale,49*scale)) throw new Exception("Retina scale");
            foreach (var rect in new[]{new PixelRect(size),new PixelRect(0,0,5,11),
                new PixelRect(size.Width-3,size.Height-9,3,9),new PixelRect(4,7,23,13)})
            {
                var origin=MacWindowPixels.DrawOrigin(size,rect);
                for (int y=0;y<rect.Height;y++)
                for (int x=0;x<rect.Width;x++)
                    if (x-origin.X!=rect.X+x || size.Height-1-(rect.Height-1-y-origin.Y)!=rect.Y+y)
                        throw new Exception("Quartz crop");
            }
        }
        if (MacWindowPixels.Size(1.25,2.25,2)!=new PixelSize(3,5) ||
            MacWindowPixels.Size(8000,4000,1)!=new PixelSize(8000,4000)) throw new Exception("Rounding");
        foreach (var w in new[]{double.NaN,double.PositiveInfinity,0,-1,8001,32769})
        {
            try { MacWindowPixels.Size(w,4000,1); throw new Exception("Invalid size"); }
            catch (IOException) { }
        }
        foreach (var rect in new[]{new PixelRect(-1,0,1,1),new PixelRect(0,1,1,0),
            new PixelRect(int.MaxValue,0,1,1),new PixelRect(0,2,1,9)})
        {
            try { MacWindowPixels.DrawOrigin(new PixelSize(10,10),rect); throw new Exception("Invalid crop"); }
            catch (ArgumentOutOfRangeException) { }
        }
        Console.WriteLine("PASS Quartz crop, Retina scale, rounding and bounds");
    }

    private static void CheckLensSamples()
    {
        using var gradient=new SKBitmap(381,197,SKColorType.Bgra8888,SKAlphaType.Premul);
        for (int y=0;y<gradient.Height;y++)
        for (int x=0;x<gradient.Width;x++) gradient.SetPixel(x,y,new SKColor((byte)x,(byte)y,(byte)(x+y)));
        using var source=new Bitmap(PixelFormat.Bgra8888,AlphaFormat.Premul,gradient.GetPixels(),
            new PixelSize(381,197),new Vector(96,96),gradient.RowBytes);
        PinMark Lens(int x,int y,int w,int h,int factor) =>
            new(PinTool.Magnify,0xff00ffff,2,[new(x,y),new(x+w,y+h)]) { Factor=factor };
        var a=Lens(3,7,83,71,3);
        var b=Lens(260,112,121,85,5);
        var c=Lens(40,40,78,94,2);
        var empty=Lens(0,0,1,1,2);
        using var result=new PinTransform().Render(source,[a,b,c,empty]);
        using var encoded=new MemoryStream();
        result!.Save(encoded,new PngBitmapEncoderOptions());
        using var pixels=SKBitmap.Decode(encoded.ToArray());
        foreach (var m in new[]{a,b,c})
        {
            int x=(int)m.Points[0].X,y=(int)m.Points[0].Y;
            int w=(int)m.Points[1].X-x,h=(int)m.Points[1].Y-y,z=m.Factor;
            int sx=x+(w-(w+z-1)/z)/2,sy=y+(h-(h+z-1)/z)/2;
            for (int j=2;j<h-2;j++)
            for (int i=2;i<w-2;i++)
            {
                if (m==a && x+i>=38 && y+j>=38) continue;
                if (pixels.GetPixel(x+i,y+j)!=gradient.GetPixel(sx+i/z,sy+j/z))
                    throw new Exception($"Lens sample mismatch at {x+i},{y+j}");
            }
        }
        Console.WriteLine("PASS distant and overlapping lens samples with odd edges and a degenerate lens");
    }
}
