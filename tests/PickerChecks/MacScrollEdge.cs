using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed class EdgeDocument : Control
    {
        private int offset;
        public void Scroll(int y) { offset=y; InvalidateVisual(); }
        public override void Render(DrawingContext context)
        {
            var random=new Random(90604);
            for (int y=0;y<Bounds.Height+64;y+=4)
                for (int x=0;x<Bounds.Width;x+=20)
                    context.FillRectangle(new SolidColorBrush(Color.FromUInt32(0xff000000u|(uint)random.Next(1<<24))),
                        new Rect(x,y-offset,20,4));
        }
    }

    internal async Task VerifyMacEdges(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
    {
        var screen=Screens.All.Single(s=>s.Bounds.Width==390 && s.Bounds.Height==840 && s.Scaling==1);
        var work=screen.WorkingArea;
        var area=screen.Bounds;
        if (Screens.All.Count!=2 || work.Width!=390 || work.Height<700 || area.X==0) throw new IOException("No portrait desktop");
        var doc=new EdgeDocument();
        var page=new Window { Title="Scroll edge document",WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,Position=work.Position,
            Width=work.Width,Height=work.Height,CanResize=false,Content=doc };
        static PixelRect Frame(Window w)=>new(w.PointToScreen(default),PixelSize.FromSize(w.ClientSize,1));
        async Task<SKBitmap> Read(PixelRect local,int offset)
        {
            doc.Scroll(offset);
            await Task.Delay(260,token);
            using var display=await CaptureFrame(area,false,token) ?? throw new IOException("No frame");
            var box=new SKBitmap();
            if (display.Width!=390 || display.Height!=840 ||
                !display.ExtractSubset(box,new SKRectI(local.X,local.Y,local.Right,local.Bottom)))
                throw new IOException("No live subset");
            return box;
        }
        try
        {
            new LongCaptureSettings(LongIncludeCursor:false).Store(Portable.Data);
            page.Show();
            await MacMulti.Mouse(5,300,300);
            await Task.Delay(500,token);
            if (Frame(page)!=work) throw new IOException($"Document {Frame(page)} wanted {work}");
            bool key=Environment.GetEnvironmentVariable("FLYPIN_MAC_MULTI_ROUTE")=="edgekey";
            if (key && area.X!=-390) throw new IOException("Expected negative display");
            foreach (var (x,y) in key ? new[]{(0,220)} : new[]{(80,0),(80,work.Height-240),(0,220),(work.Width-232,220)})
            {
                page.Activate();
                var box=new PixelRect(work.X+x,work.Y+y,232,240);
                var local=new PixelRect(box.X-area.X,box.Y-area.Y,232,240);
                using var shifted=await Read(local,64);
                using var first=await Read(local,0);
                void Compare(SKBitmap image,int start,SKBitmap expected,int from,int rows)
                {
                    for (int j=0;j<rows;j++) for (int i=0;i<232;i++)
                        if (image.GetPixel(i,j+start)!=expected.GetPixel(i,j+from))
                            throw new IOException($"Pixel mismatch box={box} at {i},{j+start}");
                }
                Compare(first,64,shifted,0,176);
                var dry=new ScrollSession(first,false).Append(shifted);
                if (dry!=64) throw new IOException($"Clean pair delta={dry}, first={first.GetPixel(71,84)} second={shifted.GetPixel(71,84)}");
                var session=new ScrollSession(first,false);
                var task=ScrollToolbar.Run(session,area,local,area.Size,1,false);
                await Task.Delay(600,token);
                if (task.IsCompleted) { using var early=await task; throw new IOException("Early stop"); }
                var bar=app.Windows.Single(w=>w.Title=="FlyPin 滚动截图");
                void Check()
                {
                    var panels=app.Windows.Where(w=>w.IsVisible && w!=page).ToArray();
                    if (!bar.IsVisible || !work.Contains(Frame(bar)) || panels.Any(w=>Frame(w).Intersects(box)))
                        throw new IOException($"Overlap {box} panels="+string.Join("/",panels.Select(w=>w.Title+Frame(w))));
                }
                Check();
                bar.Position=new PixelPoint(area.X,area.Bottom-8);
                scrollController!.Recall();
                await Task.Delay(350,token);
                Check();
                doc.Scroll(64);
                for (var i=0;i<45 && session.Length==240 && !task.IsCompleted;i++) await Task.Delay(100,token);
                if (session.Length!=304)
                {
                    using var actual=await Read(local,64);
                    int bad=0,left=232,right=0,top=240,bottom=0;
                    for (int j=0;j<240;j++) for(int i=0;i<232;i++)
                        if (actual.GetPixel(i,j)!=shifted.GetPixel(i,j))
                        {
                            bad++;left=Math.Min(i,left);right=Math.Max(i,right);top=Math.Min(j,top);bottom=Math.Max(j,bottom);
                        }
                    var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(b=>b.Name=="progress").Text;
                    throw new IOException($"No stitch {box} length={session.Length} bar={Frame(bar)} progress={status} mismatched={bad} [{left},{top}..{right},{bottom}] delta={new ScrollSession(first,false).Append(actual)}");
                }
                Check();
                var done=bar.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="done");
                if (!done.IsEffectivelyEnabled) throw new IOException("Cannot complete after recall");
                if (key) await MacMulti.Key(bar,14); // E
                else done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using var image=await task.WaitAsync(token) ?? throw new IOException("No output");
                if (image.Width!=232 || image.Height!=304) throw new IOException("Bad dimensions");
                Compare(image,0,first,0,240);
                Compare(image,240,shifted,176,64);
                Console.WriteLine($"MULTI F06-04 {box} recalled, 70528 pixels");
            }
            if (key) Console.WriteLine($"MULTI F06-04 KEY PASS work={work}, physical E after recall");
            else Console.WriteLine($"MULTI F06-04 PASS work={work}, 4 edges, 282112 live pixels");
        }
        finally { page.Close(); }
    }
}
