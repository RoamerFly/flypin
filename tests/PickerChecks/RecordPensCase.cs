#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckRecordPens(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || editingVideo || capturing ||
            IsVisible || canReactivate || registered.Count!=0 || tray!=null || source!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated Windows workbench");
        string[] all=["overlay","tools"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_PENS")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unexpected recording annotation route");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var name in routes) await new RecordPensCase(app,timeout.Token).Run(name=="tools");
    }
}

// No capture source, device, global pointer or input hook. Both windows
// belong to the fixture. Only their client visuals are rendered to PNG.
internal sealed class RecordPensCase(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
{
    private const int Width=320,Height=180,Frames=33;
    private readonly PixelSize size=new(Width,Height);
    private int frame;
    private string? error;
    private byte[]? last;
    private RecordingCueTrack? timeline;
    private Button[] buttons=[];

    [DllImport("user32")] private static extern nint WindowFromPoint(long screenPoint);
    [DllImport("user32")] private static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32")] private static extern bool PostMessageW(nint hwnd,uint message,nint key,nint data);

    private static nint Handle(Window owner) => owner.TryGetPlatformHandle() is { Handle:var id,HandleDescriptor:"HWND" }
        && id!=0 ? id : throw new IOException("Missing fixture HWND");
    private static nint Hit(PixelPoint origin,int x,int y) =>
        WindowFromPoint(((long)(origin.Y+y)<<32) | (uint)(origin.X+x));
    private Button Find(string id) => buttons.Single(b=>AutomationProperties.GetAutomationId(b)==id);
    private void Press(string id)
    {
        var button=Find(id);
        if (!button.IsEffectivelyEnabled || !button.IsVisible) throw new IOException("Inactive recording button "+id);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (error!=null) throw new IOException(error);
    }
    private static byte[] Blank()
    {
        using var image=new SKBitmap(Width,Height,SKColorType.Rgba8888,SKAlphaType.Premul);
        image.Erase(SKColors.Transparent);
        using var data=image.Encode(SKEncodedImageFormat.Png,100);
        return data.ToArray();
    }
    private void Publish(byte[] layer)
    {
        timeline?.Publish(frame,layer);
        last=layer;
    }

    internal async Task Run(bool tools)
    {
        var receiver=new Button { Content="FlyPin controlled receiver",Background=Brushes.White,
            HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment=Avalonia.Layout.VerticalAlignment.Stretch };
        var owner=new Window { Width=500,Height=322,WindowDecorations=WindowDecorations.None,Topmost=true,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=receiver,CanResize=false };
        var bar=new Window { Width=446,Height=192,WindowDecorations=WindowDecorations.None,Topmost=true,
            WindowStartupLocation=WindowStartupLocation.Manual,CanResize=false };
        string session=Path.Combine(Root,".FlyPin-"+Guid.NewGuid().ToString("N"));
        if (tools)
        {
            Directory.CreateDirectory(session);
            timeline=new RecordingCueTrack(session,size,Blank);
            timeline.Attach();
        }
        try
        {
            owner.Show();
            await InkUndoCase.Until(()=>receiver.Bounds.Width>=400,"controlled receiver",token);
            var origin=owner.PointToScreen(default);
            var region=new PixelRect(origin,size);
            bar.Position=new PixelPoint(origin.X,origin.Y+(tools ? Height+5 : 100));
            using var inline=new RecordingInlineInk(bar,region,size,owner.RenderScaling,Publish,message=>error=message);
            bar.Content=new Border { Padding=new(3,0),Child=inline.Panel };
            bar.Show();
            await InkUndoCase.Until(()=>inline.Panel.Bounds.Width>=410,"annotation toolbar",token);
            buttons=inline.Panel.GetVisualDescendants().OfType<Button>().ToArray();
            if (tools)
            {
                string[] names=["ink-","ink-pen","ink-arrow","ink-box","ink-ellipse","ink-number",
                    "inkColor","inkWidth","inkUndo","inkRedo","inkClear"];
                int[] widths=[94,61,61,61,61,61,82,92,70,70,76];
                int[] offsets=[0,97,161,225,289,353,0,85,181,254,327];
                File.WriteAllLines(Path.Combine(Root,"measure.txt"),buttons.Select(b=>
                    $"{AutomationProperties.GetAutomationId(b)} {b.Bounds} {b.TranslatePoint(default,inline.Panel)} {b.IsEnabled}"));
                Check(buttons.Select(AutomationProperties.GetAutomationId).SequenceEqual(names) &&
                    buttons.Select((b,i)=>Math.Abs(b.Bounds.Width-widths[i])<=1 && Math.Abs(b.Bounds.Height-33)<=1 &&
                        b.TranslatePoint(default,inline.Panel) is { } p && Math.Abs(p.X-offsets[i])<=1 &&
                        Math.Abs(p.Y-(i<6?0:37))<=1).All(ok=>ok) && Find("ink-").Classes.Contains("accent") &&
                    !Find("inkUndo").IsEnabled && !Find("inkRedo").IsEnabled && !Find("inkClear").IsEnabled,
                    "F09-13 1.0.1 two-row order, sizes, initial desktop and empty actions");
            }
            Press(tools?"ink-pen":"ink-arrow");
            var layer=app.Windows.OfType<RecordingInkBoard>().Single(w=>w.IsVisible);
            var canvas=(Grid)((Viewbox)layer.Content!).Child!;
            await InkUndoCase.Until(()=>canvas.Bounds.Width==Width && canvas.Bounds.Height==Height &&
                layer.PointToScreen(default)==origin,"recording ink at original coordinates",token);
            using var mouse=new ShapePointer(canvas,p=>new Point(p.X,p.Y));
            if (tools) await Tools(bar,mouse);
            else await Overlay(owner,receiver,bar,layer,canvas,mouse,origin);
        }
        finally { bar.Close(); owner.Close(); }
        if (tools) await Export(session);
    }

    private async Task Overlay(Window owner,Button receiver,Window bar,RecordingInkBoard layer,
        Grid canvas,ShapePointer mouse,PixelPoint origin)
    {
        var ink=Handle(layer);
        var controller=Handle(bar);
        var target=Handle(owner);
        const int passive=0x08000000,through=0x20;
        await InkUndoCase.Until(()=>Hit(origin,110,64)==ink && Hit(origin,50,115)==controller,
            "toolbar must remain reachable above overlapping drawing area",token);
        Check(!layer.ShowActivated && layer.Topmost && layer.IsHitTestVisible &&
            (GetWindowLongW(ink,-20)&(passive|through))==passive &&
            layer.PointToScreen(new Point(layer.ClientSize.Width,layer.ClientSize.Height))==
                new PixelPoint(origin.X+Width,origin.Y+Height),
            "F09-12 nonactivating transparent layer over exact receiver bounds, controller above layer");
        mouse.Start(32,64,270,64);
        using (var visual=new RenderTargetBitmap(size,new Vector(96,96)))
        {
            visual.Render(canvas);
            string path=Path.Combine(Root,"record-arrow-drag.png");
            visual.Save(path,new PngBitmapEncoderOptions());
            using var guide=SKBitmap.Decode(path);
            Check(last==null && guide.GetPixel(110,64).Alpha>245 && guide.GetPixel(259,69).Alpha>220 &&
                guide.GetPixel(240,77).Alpha<=1 && guide.GetPixel(11,11).Alpha==1,
                "F09-12 original filled arrow cap while dragging, alpha-one hit surface without early commit");
        }
        mouse.End(270,64);
        using var marked=SKBitmap.Decode(last ?? throw new IOException("Arrow missing"));
        Check(marked.GetPixel(110,64).Alpha==255 && marked.GetPixel(259,69).Alpha>220 &&
            marked.GetPixel(240,77).Alpha==0 && marked.GetPixel(11,11).Alpha==0,
            "F09-12 committed arrow retains drag geometry and transparent surroundings");
        InkUndoCase.KeyPress(bar,Key.Escape);
        await InkUndoCase.Until(()=>Hit(origin,110,64)==target,"painted pixel must pass to receiver",token);
        Check(layer.IsVisible && layer.HasMarks && !layer.IsHitTestVisible &&
            (GetWindowLongW(ink,-20)&through)!=0 && canvas.Background is ISolidColorBrush { Color.A:0 },
            "F09-12 Esc keeps arrow visible and removes hit surface");
        int clicks=0;
        receiver.Click+=(_,_)=>clicks++;
        // Address only our known receiver after the OS hit-test. No
        // SendInput, cursor movement or message to a foreign window.
        foreach (var (message,key) in new (uint,int)[]{(0x200,0),(0x201,1),(0x202,0)})
        {
            if (Hit(origin,110,64)!=target || Handle(owner)!=target || !PostMessageW(target,message,key,110|(64<<16)))
                throw new IOException("Controlled receiver unavailable");
            await Task.Delay(35,token);
        }
        await InkUndoCase.Until(()=>clicks==1,"underlying button click",token);
        Press("ink-arrow");
        Check(layer.IsHitTestVisible && (GetWindowLongW(ink,-20)&through)==0 && clicks==1,
            "F09-12 receiver clicked through painted pixel and drawing re-enabled");
        Press("ink-arrow");
        Press("inkClear");
        Check(!layer.IsVisible && !layer.HasMarks && !layer.IsHitTestVisible,
            "F09-12 second tool click returns to desktop and empty surface hides");
    }

    private async Task Tools(Window bar,ShapePointer mouse)
    {
        // Coordinates are in the synthetic movie's pixel space. Each change
        // holds for 3 frames at the original 12 fps.
        string[] names=["ink-pen","ink-arrow","ink-box","ink-ellipse","ink-number"];
        uint[] colors=[0xff7ceec0,0xffffd700,0xffffffff,0xff00bfff,0xffd84a2f];
        int[] widths=[3,6,12,5,3];
        (int X,int Y,int U,int V)[] lines=[(12,22,80,22),(105,22,200,22),(16,60,95,146),
            (120,60,200,146),(251,90,280,144)];
        for (int i=0;i<names.Length;i++)
        {
            frame=(i+1)*3;
            if (i>0) Press(names[i]);
            Press("inkColor");
            Press("inkWidth");
            var swatch=(Border)((StackPanel)Find("inkColor").Content!).Children[0];
            string width=i==3?"默认粗细":widths[i]+" px";
            Check(Find(names[i]).Classes.Contains("accent") && swatch.Bounds.Width>0 &&
                swatch.Width==14 && swatch.Height==14 && swatch.Background is ISolidColorBrush brush &&
                brush.Color.ToUInt32()==colors[i] && (string?)Find("inkWidth").Content==width,
                $"F09-13 {names[i]} swatch {colors[i]:X8} and {width}");
            var (x,y,u,v)=lines[i];
            var previous=last;
            mouse.Start(x,y,u,v);
            if (i==4) Check(last!=previous,"F09-13 number is committed on press");
            var onPress=last;
            mouse.End(u,v);
            if (error!=null) throw new IOException(error);
            using var published=SKBitmap.Decode(last ?? throw new IOException("Missing mark"));
            uint ColorAt(int a,int b) => (uint)published.GetPixel(a,b);
            // Integrate coverage across the stroke. A centred even-width
            // line has two half-covered edge pixels in the GDI+ geometry.
            double Span(int a,int b) => Enumerable.Range(b-15,31).Sum(row=>(int)published.GetPixel(a,row).Alpha)/255d;
            bool correct=i switch
            {
                0=>ColorAt(40,22)==colors[0] && Math.Abs(Span(40,22)-3)<.2,
                1=>ColorAt(130,22)==colors[1] && ColorAt(191,25)==colors[1] && Math.Abs(Span(130,22)-6)<.2,
                2=>ColorAt(50,60)==colors[2] && Math.Abs(Span(50,60)-12)<.2 && ColorAt(50,100)==0,
                3=>ColorAt(160,60)==colors[3] && Math.Abs(Span(160,60)-5)<.2 && ColorAt(160,100)==0,
                _=>last==onPress && ColorAt(241,90)==colors[4] && ColorAt(236,90)==0 &&
                    ColorAt(266,90)==0 && ColorAt(280,144)==0
            };
            Check(correct && last!=previous && Find("inkUndo").IsEnabled && !Find("inkRedo").IsEnabled &&
                Find("inkClear").IsEnabled,$"F09-13 {names[i]} geometry and colour frame {frame}");
        }
        await Snap(bar,"record-pen-controls");
        frame=18;
        InkUndoCase.KeyPress(bar,Key.Z,KeyModifiers.Control);
        Check(Find("inkRedo").IsEnabled,"F09-13 Ctrl+Z removes badge");
        frame=21;
        InkUndoCase.KeyPress(bar,Key.Y,KeyModifiers.Control);
        Check(!Find("inkRedo").IsEnabled,"F09-13 Ctrl+Y restores badge");
        frame=24;
        Press("inkClear");
        Check(!Find("inkClear").IsEnabled && Find("inkUndo").IsEnabled,"F09-13 clear is undoable");
        frame=27;
        Press("inkUndo");
        frame=30;
        Press("inkRedo");
        Check(!Find("inkClear").IsEnabled && !Find("inkRedo").IsEnabled,"F09-13 redo clear");
    }

    private async Task Export(string session)
    {
        var ffmpeg=Path.Combine(AppContext.BaseDirectory,"env","bin","ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Missing isolated FFmpeg");
        async Task Media(params string[] args)
        {
            var info=new ProcessStartInfo(ffmpeg) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file"} };
            info.Environment.Remove("FFREPORT");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot process "+args[^1]);
        }
        string raw=Path.Combine(Root,"pen.gray"),clip=Path.Combine(session,"clip-000000-0000000033.mkv");
        string movie=Path.Combine(Root,"record-pens.mp4"),rgb=Path.Combine(Root,"pen.rgb");
        var background=new byte[Width*Height*Frames];
        Array.Fill(background,(byte)24);
        await File.WriteAllBytesAsync(raw,background,token);
        await Media("-f","rawvideo","-pixel_format","gray","-video_size","320x180","-framerate","12","-i",raw,
            "-an","-c:v","ffv1","-pix_fmt","yuv420p",clip);
        var draft=new RecordingDraft(session,size,Frames,false,timeline!.HasInk);
        await draft.Export(ffmpeg,movie,0,null,1,false,false,token);
        await Media("-i",movie,"-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo",rgb);
        var pixels=await File.ReadAllBytesAsync(rgb,token);
        File.Delete(raw);
        File.Delete(rgb);
        Check(pixels.Length==Width*Height*Frames*3,"F09-13 original 33 frames in exported MP4");
        int[] expected=[0,1,3,7,15,31,15,31,0,31,0];
        (int X,int Y)[] probes=[(40,22),(130,22),(50,60),(160,60),(241,90)];
        for (int index=0;index<Frames;index++)
        {
            int mask=0;
            for (int i=0;i<probes.Length;i++)
            {
                var (x,y)=probes[i];
                int at=3*((index*Height+y)*Width+x);
                int r=pixels[at],g=pixels[at+1],b=pixels[at+2];
                if (Math.Max(Math.Max(r,g),b)<70) continue;
                bool color=i switch
                {
                    0=>g>160 && g>r+30 && b>r,
                    1=>r>180 && g>130 && b<90,
                    2=>Math.Min(Math.Min(r,g),b)>190,
                    3=>b>150 && g>90 && b>r+60,
                    _=>r>140 && r>g+50 && r>b+50
                };
                if (!color) throw new IOException($"Frame {index}, probe {i}, RGB {r},{g},{b}");
                mask|=1<<i;
            }
            if (mask!=expected[index/3]) throw new IOException($"Frame {index}, expected {expected[index/3]}, got {mask}");
        }
        Check(true,"F09-12/13 every decoded frame matches blank, pen, arrow, rectangle, ellipse, number, undo, redo, clear, undo, redo");
    }
}
#endif
