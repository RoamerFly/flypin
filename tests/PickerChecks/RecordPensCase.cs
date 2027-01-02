#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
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
        bool x11=RecordingHost.LocalX11 && !DesktopCapture.UsesPortal && !RecordingHost.Fixture;
        bool mac=OperatingSystem.IsMacOS() && !RecordingHost.Fixture;
        if (x11) RequirePinXvfb();
        if (mac) MacPointer.RequireInkDesktop();
        if (!(OperatingSystem.IsWindows() || x11 || mac) || app.MainWindow!=this || !workbench || editingVideo || capturing ||
            IsVisible || canReactivate || registered.Count!=0 || tray!=null || source!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated Windows, macOS or Xvfb workbench");
        string[] all=["overlay","tools"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_PENS")?.Split(',') ?? all;
        if (routes is ["transition"])
        {
            ProfileTestDesktop.Require();
            all=["transition"];
        }
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length || (x11 || mac) && routes.Length!=1)
            throw new ArgumentException("Unexpected recording annotation route");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var name in routes) await new RecordPensCase(app,timeout.Token).Run(name=="tools",name=="transition");
    }
}

// Windows uses routed input and a synthetic clip. Xvfb and macOS use
// real desktop input and read only the controlled receiver's pixels.
internal sealed partial class RecordPensCase(IClassicDesktopStyleApplicationLifetime app,CancellationToken token)
{
    private const int Width=320,Height=180,Frames=33;
    private readonly PixelSize size=new(Width,Height);
    private int frame;
    private string? error;
    private byte[]? last;
    private RecordingCueTrack? timeline;
    private Button[] buttons=[];
    private IInkRig? rig;
    private interface IInkRig
    {
        string Input { get; }
        MemoryStream Movie { get; }
        Task Ready(RecordingInkBoard ink,Grid surface);
        Task Click(Button button,string name,PixelPoint? point=null);
        Task Drag(int x,int y,int u,int v,Func<Task> beforeRelease);
        Task History(bool redo);
        Task Sample(int first,byte[]? published,bool arrow=false);
    }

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

    internal async Task Run(bool tools,bool transition)
    {
        bool mac=OperatingSystem.IsMacOS();
        bool native=OperatingSystem.IsLinux() || mac;
        var receiver=new Button { Content="FlyPin controlled receiver",Background=Brushes.White,
            HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment=Avalonia.Layout.VerticalAlignment.Stretch };
        if (native) receiver.Template=new FuncControlTemplate<Button>((_,_)=>new Border { Background=Brush.Parse("#181818") });
        var owner=new Window { Width=500,Height=322,WindowDecorations=WindowDecorations.None,Topmost=!native,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=receiver,CanResize=false };
        // DesktopTheme.Hover fades the receiver to 86% on pointer entry. Match
        // its backing so the click changes opacity but not the colour reference.
        if (native && (!tools || mac)) owner.Background=Brush.Parse("#181818");
        var bar=new Window { Width=446,Height=192,WindowDecorations=WindowDecorations.None,Topmost=true,
            WindowStartupLocation=WindowStartupLocation.Manual,CanResize=false };
        string session=Path.Combine(Root,".FlyPin-"+Guid.NewGuid().ToString("N"));
        if (tools)
        {
            Directory.CreateDirectory(session);
            if (!native)
            {
                timeline=new RecordingCueTrack(session,size,Blank);
                timeline.Attach();
            }
        }
        try
        {
            owner.Show();
            await InkUndoCase.Until(()=>receiver.Bounds.Width>=400 && (!native || owner.IsActive),"controlled receiver",token);
            var origin=owner.PointToScreen(native ? new Point(24,24) : default);
            var region=new PixelRect(origin,size);
            bar.Position=new PixelPoint(origin.X,origin.Y+(tools ? Height+5 : 100));
            if (mac)
            {
                region=MacInkRig.Position(owner,bar,origin);
                rig=new MacInkRig(owner,bar,region,token);
            }
            else if (native)
            {
                var area=DesktopCapture.Displays(owner.Screens,false).Areas.Single();
                var layout=RecordingToolbar.Layout(area,area.Size,region,owner.RenderScaling);
                if (area!=new PixelRect(0,0,1600,1000) || owner.RenderScaling!=1 || layout.Actual!=region ||
                    layout.Placement is not {} placement) throw new IOException("X11 requires an unshared noncompact recording region");
                bar.Position=placement;
                rig=new X11Rig(owner,bar,region,token);
            }
            using var inline=new RecordingInlineInk(bar,region,size,MacPointer.DesktopScale(owner.RenderScaling),Publish,message=>error=message);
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
            await Activate(tools?"ink-pen":"ink-arrow");
            var layer=app.Windows.OfType<RecordingInkBoard>().Single(w=>w.IsVisible);
            var canvas=(Grid)((Viewbox)layer.Content!).Child!;
            await InkUndoCase.Until(()=>canvas.Bounds.Width==Width && canvas.Bounds.Height==Height &&
                layer.PointToScreen(default)==origin,"recording ink at original coordinates",token);
            if (rig!=null) await rig.Ready(layer,canvas);
            using var mouse=native ? null : new ShapePointer(canvas,p=>new Point(p.X,p.Y));
            if (tools) await Tools(bar,mouse);
            else if (rig!=null) await OverlayNative(rig,receiver,layer,canvas);
            else if (transition) await Transition(owner,receiver,bar,layer,canvas,mouse!,origin,inline);
            else await Overlay(owner,receiver,bar,layer,canvas,mouse!,origin);
        }
        finally { bar.Close(); owner.Close(); }
        if (tools) await Export(session);
    }

    private async Task Activate(string id)
    {
        if (rig==null) { Press(id); return; }
        await rig.Click(Find(id),id);
        if (error!=null) throw new IOException(error);
    }

    private sealed class X11Rig(Window owner,Window bar,PixelRect region,CancellationToken token) : IInkRig
    {
        private RecordingInkBoard layer=null!;
        private Grid canvas=null!;
        public string Input=>"X11 XTEST";
        public MemoryStream Movie { get; }=new();
        private Task Wait(Func<bool> ready,string step)=>InkUndoCase.Until(ready,"X11 ink "+step,token);
        private bool Stacked()=>layer.IsVisible && layer.Topmost && owner.IsVisible && bar.IsVisible &&
            owner.PointToScreen(new Point(24,24))==region.Position &&
            canvas.PointToScreen(default)==region.Position && canvas.PointToScreen(new(Width,Height))==region.BottomRight &&
            !new PixelRect(bar.PointToScreen(default),PixelSize.FromSize(bar.ClientSize,1)).Intersects(region) &&
            DesktopCapture.FixtureAbove(layer,owner,region.Position);

        public async Task Ready(RecordingInkBoard ink,Grid surface)
        {
            layer=ink;
            canvas=surface;
            await Wait(Stacked,"layer above receiver, toolbar outside recording");
            Check(!layer.ShowActivated && layer.ActualTransparencyLevel!=WindowTransparencyLevel.None &&
                layer.IsHitTestVisible && canvas.Background is ISolidColorBrush { Color.A:1 },
                $"X11 XTEST recording region={region} toolbar={bar.Position} transparent={layer.ActualTransparencyLevel}");
        }

        private async Task Move(Control target,PixelPoint at)
        {
            SaveWindow.RequirePinXvfb();
            var host=TopLevel.GetTopLevel(target);
            if (host==null || host!=owner && host!=bar && host!=layer ||
                !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled || DesktopCapture.PinFixturePointer().Down ||
                !new PixelRect(target.PointToScreen(default),PixelSize.FromSize(target.Bounds.Size,1)).Contains(at))
                throw new IOException("X11 input outside fixture at "+at);
            await SaveWindow.XInput($"mousemove {at.X} {at.Y}",token);
            await Wait(()=>target.IsPointerOver && DesktopCapture.PinFixturePointer()==(at,false),"pointer at "+at);
        }

        public async Task Click(Button button,string name,PixelPoint? point=null)
        {
            var at=point ?? button.PointToScreen(new Point(button.Bounds.Width/2,button.Bounds.Height/2));
            await Move(button,at);
            if (point!=null && (!Stacked() || layer.IsHitTestVisible || !region.Contains(at)))
                throw new IOException("Drawing surface lost above receiver");
            int clicks=0;
            void Count(object? sender,RoutedEventArgs e)=>clicks++;
            button.Click+=Count;
            try
            {
                SaveWindow.RequirePinXvfb();
                await SaveWindow.XInput("click 1",token);
                await Wait(()=>clicks==1 && DesktopCapture.PinFixturePointer()==(at,false),"single click "+name);
            }
            finally { button.Click-=Count; }
        }

        public async Task Drag(int x,int y,int u,int v,Func<Task> beforeRelease)
        {
            var start=canvas.PointToScreen(new(x,y));
            var end=canvas.PointToScreen(new(u,v));
            if (!Stacked() || !layer.IsHitTestVisible || !region.Contains(end))
                throw new IOException("X11 ink geometry changed");
            await Move(canvas,start);
            int down=0,up=0;
            void Down(object? sender,PointerPressedEventArgs e)=>down++;
            void Up(object? sender,PointerReleasedEventArgs e)=>up++;
            canvas.AddHandler(InputElement.PointerPressedEvent,Down,RoutingStrategies.Tunnel,true);
            canvas.AddHandler(InputElement.PointerReleasedEvent,Up,RoutingStrategies.Tunnel,true);
            try
            {
                try
                {
                    SaveWindow.RequirePinXvfb();
                    await SaveWindow.XInput("mousedown 1",token);
                    await Wait(()=>down==1 && DesktopCapture.PinFixturePointer()==(start,true),"press "+start);
                    await SaveWindow.XInput($"mousemove {end.X} {end.Y} sleep 0.08",token);
                    if (!Stacked() || DesktopCapture.PinFixturePointer()!=(end,true))
                        throw new IOException("X11 ink drag lost at "+end);
                    await beforeRelease();
                }
                finally
                {
                    SaveWindow.RequirePinXvfb();
                    using var release=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await SaveWindow.XInput("mouseup 1",release.Token);
                }
                await Wait(()=>up==1 && DesktopCapture.PinFixturePointer()==(end,false),"release "+end);
            }
            finally
            {
                canvas.RemoveHandler(InputElement.PointerPressedEvent,Down);
                canvas.RemoveHandler(InputElement.PointerReleasedEvent,Up);
            }
        }

        public async Task History(bool redo)
        {
            await Wait(()=>layer.IsActive || bar.IsActive,"keyboard focus in the drawing tools");
            SaveWindow.RequirePinXvfb();
            await SaveWindow.XKey(redo ? "ctrl+y" : "ctrl+z",token);
            await Wait(()=>layer.CanRedo!=redo,redo?"Ctrl+Y":"Ctrl+Z");
        }

        public Task Sample(int first,byte[]? published,bool arrow=false) =>
            ReadFrames(first,published,arrow,region,Movie,Stacked,token,false);
    }

    // The desktop already contains the composited ink. The published PNG
    // is only an independent colour reference, never part of the encoding.
    private static async Task ReadFrames(int first,byte[]? published,bool arrow,PixelRect region,MemoryStream movie,
        Func<bool> stacked,CancellationToken token,bool mac)
    {
        string platform=mac ? "Mac" : "X11";
        using var marks=published==null ? null : SKBitmap.Decode(published) ?? throw new IOException("Bad ink PNG");
        (int x,int y)[] points=arrow ? [(110,64),(259,69),(240,77),(11,11)] :
            [(40,22),(130,22),(50,60),(160,60),(241,90),(11,11)];
        if (!arrow && movie.Length!=first*Width*Height*4) throw new IOException("Unexpected native frame number");
        int seen=0;
        string issue="";
        for (int n=0;n<24;n++)
        {
            await Task.Delay(seen==0 ? 40 : 84,token);
            if (!stacked()) throw new IOException(platform+" image area lost");
            using var image=await DesktopCapture.Grab(region,mac,token) ?? throw new IOException("No native image");
            if (image.Width!=Width || image.Height!=Height || mac && !stacked())
                throw new IOException($"{platform} changed area or scale, frame={image.Width}x{image.Height} region={region}");
            issue="";
            foreach (var (x,y) in points)
            {
                var ink=marks?.GetPixel(x,y) ?? SKColors.Transparent;
                var pixel=image.GetPixel(x,y);
                bool Matches(int value,int color)=>Math.Abs(value-(ink.Alpha*color+(255-ink.Alpha)*24)/255d)<=(mac ? 12 : 3);
                if (!Matches(pixel.Red,ink.Red) || !Matches(pixel.Green,ink.Green) || !Matches(pixel.Blue,ink.Blue))
                {
                    issue=$"frame {first+seen} at {x},{y} actual={pixel} layer={ink}";
                    break;
                }
            }
            if (issue.Length>0)
            {
                if (seen>0) break;
                continue;
            }
            if (arrow || first==15 && seen==0)
            {
                using var picture=image.Encode(SKEncodedImageFormat.Png,100);
                string prefix=mac ? "mac" : "x";
                File.WriteAllBytes(Path.Combine(Root,arrow ? $"{prefix}-arrow-{first}.png" : $"{prefix}-five-tools.png"),picture.ToArray());
            }
            if (arrow) return;
            if (mac && image.ColorType!=SKColorType.Bgra8888)
            {
                using var bgra=image.Copy(SKColorType.Bgra8888);
                movie.Write(bgra.GetPixelSpan());
            }
            else movie.Write(image.GetPixelSpan());
            if (++seen==3) return;
        }
        throw new IOException($"Unexpected {platform} composite "+issue);
    }

    private async Task OverlayNative(IInkRig desktop,Button receiver,RecordingInkBoard layer,Grid canvas)
    {
        string input=desktop.Input;
        int clicks=0;
        receiver.Click+=(_,_)=>clicks++;
        await desktop.Drag(32,64,270,64,async ()=>
        {
            using var visual=new RenderTargetBitmap(size,new Vector(96,96));
            visual.Render(canvas);
            using var buffer=new MemoryStream();
            visual.Save(buffer,new PngBitmapEncoderOptions());
            using var guide=SKBitmap.Decode(buffer.ToArray());
            Check(last==null && guide.GetPixel(110,64).Alpha>245 && guide.GetPixel(259,69).Alpha>220 &&
                guide.GetPixel(240,77).Alpha<=1 && guide.GetPixel(11,11).Alpha==1,
                $"F09-12 {input} native arrow drag, filled cap, no early commit");
            await desktop.Sample(0,buffer.ToArray(),true);
        });
        using var marked=SKBitmap.Decode(last ?? throw new IOException("Arrow missing"));
        Check(clicks==0 && marked.GetPixel(110,64).Alpha==255 && marked.GetPixel(259,69).Alpha>220 &&
            marked.GetPixel(240,77).Alpha==0 && marked.GetPixel(11,11).Alpha==0,
            $"F09-12 {input} arrow committed, receiver ignored ink gesture");
        await Activate("ink-");
        Check(!layer.IsHitTestVisible && layer.HasMarks && canvas.Background is ISolidColorBrush { Color.A:0 },
            $"F09-12 {input} 操作桌面 retains arrow and removes drawing input");
        await desktop.Sample(1,last,true);
        await desktop.Click(receiver,"underlying button",canvas.PointToScreen(new(110,64)));
        await InkUndoCase.Until(()=>receiver.IsPointerOver && Math.Abs(receiver.Opacity-.86)<.001,
            "Receiver hover after pass-through click",token);
        Check(clicks==1,$"F09-12 {input} receiver hover opacity={receiver.Opacity:F2}, clicks={clicks}");
        await desktop.Sample(2,last,true);
        await Activate("ink-arrow");
        Check(clicks==1 && layer.IsHitTestVisible && layer.HasMarks,
            $"F09-12 {input} clicked once through visible arrow, layer remained above receiver, drawing restored");
        await Activate("ink-arrow");
        await Activate("inkClear");
        Check(!layer.IsVisible && !layer.HasMarks && !layer.IsHitTestVisible,$"F09-12 empty {input} layer hides");
    }

    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern nint GetWindow(nint hwnd,uint command);

    private async Task Transition(Window owner,Button receiver,Window bar,RecordingInkBoard layer,
        Grid canvas,ShapePointer mouse,PixelPoint origin,RecordingInlineInk inline)
    {
        var ink=Handle(layer);
        var target=Handle(owner);
        int hidden=0,clicks=0;
        const int noActivate=0x08000000,through=0x20;
        layer.PropertyChanged+=(_,e)=>{ if (e.Property==Window.IsVisibleProperty && !layer.IsVisible) hidden++; };
        receiver.Click+=(_,_)=>clicks++;
        await InkUndoCase.Until(()=>Hit(origin,110,64)==ink,"initial ink hit",token);
        mouse.Start(32,64,270,64);
        mouse.End(270,64);
        var first=last ?? throw new IOException("Missing committed arrow");
        async Task Inspect(bool suspended,string step)
        {
            var expected=suspended ? target : ink;
            await Task.Delay(180,token);
            string WindowAt(int x,int y)
            {
                var hit=Hit(origin,x,y);
                return hit==ink ? "ink" : hit==target ? "source" : hit==Handle(bar) ? "bar" : "other";
            }
            File.AppendAllText(Path.Combine(Root,"hits.txt"),
                $"{step} arrow={WindowAt(110,64)} controls={WindowAt(50,115)} flags={GetWindowLongW(ink,-20):X} active={owner.IsActive}/{bar.IsActive} error={error}\n");
            await InkUndoCase.Until(()=>Hit(origin,110,64)==expected && Hit(origin,50,115)==Handle(bar),step,token);
            await Task.Delay(80,token);
            int flags=GetWindowLongW(ink,-20);
            Check(error==null && hidden==0 && ink==Handle(layer) && IsWindowVisible(ink) &&
                layer.IsVisible && layer.HasMarks && layer.CanUndo && layer.IsHitTestVisible!=suspended &&
                inline.Active && inline.Panel.IsEffectivelyEnabled!=suspended &&
                (flags&(noActivate|through))==(noActivate|(suspended?through:0)) &&
                canvas.Background is ISolidColorBrush bg && bg.Color.A==(suspended?0:1) &&
                last!=null && first.AsSpan().SequenceEqual(last),
                $"F09-09 {step} scale={owner.RenderScaling} visible={IsWindowVisible(ink)} hidden={hidden} style={flags:X} suspended={suspended}");
            using var visual=new RenderTargetBitmap(size,new Vector(96,96));
            visual.Render(canvas);
            string file=Path.Combine(Root,step+".png");
            visual.Save(file,new PngBitmapEncoderOptions());
            using var image=SKBitmap.Decode(file);
            Check(image.GetPixel(110,64).Alpha==255 && image.GetPixel(259,69).Alpha>220 &&
                image.GetPixel(110,32).Alpha<=1,step+" committed arrow only");
        }
        // Interrupt an unfinished stroke without losing the previous one.
        mouse.Start(32,32,270,32);
        inline.Suspend(true,keepMarks:true);
        await Inspect(true,"suspending");
        mouse.End(270,32);
        async Task ClickSource()
        {
            int expected=clicks+1;
            foreach (var (message,key) in new (uint,int)[]{(0x200,0),(0x201,1),(0x202,0)})
            {
                if (Hit(origin,110,64)!=target || Handle(owner)!=target || !PostMessageW(target,message,key,110|(64<<16)))
                    throw new IOException("Controlled receiver unavailable");
                await Task.Delay(35,token);
            }
            await InkUndoCase.Until(()=>clicks==expected,"single directed receiver click",token);
        }
        await ClickSource();
        inline.Suspend(false);
        await Inspect(false,"paused");
        Check(owner.IsActive && !bar.IsActive && !layer.IsActive,"restored stacking without changing source focus");
        inline.Suspend(true,keepMarks:true);
        await Inspect(true,"resuming");
        inline.Suspend(false);
        await Inspect(false,"recording");
        mouse.Start(32,32,270,32);
        mouse.End(270,32);
        using var both=SKBitmap.Decode(last!);
        Check(clicks==1 && both.GetPixel(110,32).Alpha==255 && both.GetPixel(110,64).Alpha==255,
            "F09-09 input restored and second arrow committed");
        var snapshot=last;
        foreach (var chord in new[] { KeyModifiers.Control | KeyModifiers.Alt, KeyModifiers.Meta })
        {
            InkUndoCase.KeyPress(layer,Key.Z,chord);
            InkUndoCase.KeyPress(bar,Key.Y,chord);
            InkUndoCase.KeyPress(bar,Key.Escape,chord);
            Check(last==snapshot && !layer.CanRedo && layer.IsHitTestVisible,
                $"F09-09 {chord} does not edit or leave the drawing layer");
        }
        InkUndoCase.KeyPress(bar,Key.Z,KeyModifiers.Control);
        await Inspect(false,"undo");
        InkUndoCase.KeyPress(layer,Key.Y,KeyModifiers.Control);
        using var restored=SKBitmap.Decode(last!);
        Check(!layer.CanRedo && restored.GetPixel(110,32).Alpha==255 && restored.GetPixel(110,64).Alpha==255,
            "F09-09 Ctrl+Y restores the second arrow");
        Press("inkUndo");
        await Inspect(false,"undo after redo");

        // A compact take hides the controls while recording, then brings
        // them back when paused. Keep one window and the same drawing tool.
        var controller=Handle(bar);
        inline.Suspend(true,keepMarks:true);
        bar.Hide();
        inline.Suspend(false);
        await InkUndoCase.Until(()=>Hit(origin,110,64)==ink && Hit(origin,50,115)==ink,
            "ink resumed above the source without the compact controller",token);
        Check(hidden==0 && IsWindowVisible(ink) && !IsWindowVisible(controller) && !bar.IsVisible &&
            layer.HasMarks && layer.IsHitTestVisible && owner.IsActive,"compact recording stays hidden, drawing restored");
        inline.Suspend(true,keepMarks:true);
        bar.Show();
        await InkUndoCase.Until(()=>bar.IsActive,"compact bar shown",token);
        inline.Suspend(false);
        await Inspect(false,"compact-paused");

        // With the desktop tool selected, hit testing intentionally skips
        // ink. Verify stacking separately from input transparency.
        Press("ink-");
        inline.Suspend(true,keepMarks:true);
        await InkUndoCase.Until(()=>Hit(origin,110,64)==target,"desktop tool passes clicks",token);
        await ClickSource();
        await InkUndoCase.Until(()=>owner.IsActive,"source raised while switching",token);
        inline.Suspend(false);
        await Task.Delay(120,token);
        bool AboveSource()
        {
            const uint previous=3;
            var w=target;
            for (int i=0;i<128 && w!=0;i++)
            {
                w=GetWindow(w,previous);
                if (w==ink) return true;
            }
            return false;
        }
        Check(hidden==0 && AboveSource() && owner.IsActive && !inline.Active && layer.HasMarks &&
            Hit(origin,110,64)==target && Hit(origin,50,115)==Handle(bar),
            $"desktop tool ink above source={AboveSource()} controls accessible={Hit(origin,50,115)==Handle(bar)}");
        inline.Suspend(true);
        Check(!layer.IsVisible && !IsWindowVisible(ink),"F09-09 ordinary suspension hides overlay");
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

    private async Task Tools(Window bar,ShapePointer? mouse)
    {
        // Coordinates are in the movie's pixel space. Each change
        // holds for 3 frames at the original 12 fps.
        string[] names=["ink-pen","ink-arrow","ink-box","ink-ellipse","ink-number"];
        uint[] colors=[0xff7ceec0,0xffffd700,0xffffffff,0xff00bfff,0xffd84a2f];
        int[] widths=[3,6,12,5,3];
        (int X,int Y,int U,int V)[] lines=[(12,22,80,22),(105,22,200,22),(16,60,95,146),
            (120,60,200,146),(251,90,280,144)];
        // Retain a 320x180 movie at 2x, choosing coordinates representable
        // by integral desktop points so that rounding is unambiguous.
        if (OperatingSystem.IsMacOS() && bar.RenderScaling==2)
        {
            lines[1]=(104,22,200,22);
            lines[2]=(16,60,96,146);
            lines[4]=(250,90,280,144);
        }
        if (rig!=null) await rig.Sample(0,null);
        for (int i=0;i<names.Length;i++)
        {
            frame=(i+1)*3;
            if (i>0) await Activate(names[i]);
            await Activate("inkColor");
            await Activate("inkWidth");
            var swatch=(Border)((StackPanel)Find("inkColor").Content!).Children[0];
            string width=i==3?"默认粗细":widths[i]+" px";
            Check(Find(names[i]).Classes.Contains("accent") && swatch.Bounds.Width>0 &&
                swatch.Width==14 && swatch.Height==14 && swatch.Background is ISolidColorBrush brush &&
                brush.Color.ToUInt32()==colors[i] && (string?)Find("inkWidth").Content==width,
                $"F09-13 {names[i]} swatch {colors[i]:X8} and {width}");
            var (x,y,u,v)=lines[i];
            var previous=last;
            byte[]? onPress=null;
            Task Held()
            {
                if (i==4) Check(last!=previous,"F09-13 number is committed on press");
                else if (rig!=null && last!=previous) throw new IOException("Premature ink commit");
                onPress=last;
                return Task.CompletedTask;
            }
            if (rig!=null) await rig.Drag(x,y,u,v,Held);
            else
            {
                mouse!.Start(x,y,u,v);
                await Held();
                mouse.End(u,v);
            }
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
                _=>last==onPress && ColorAt(x-10,90)==colors[4] && ColorAt(x-15,90)==0 &&
                    ColorAt(x+15,90)==0 && ColorAt(280,144)==0
            };
            Check(correct && last!=previous && Find("inkUndo").IsEnabled && !Find("inkRedo").IsEnabled &&
                Find("inkClear").IsEnabled,$"F09-13 {names[i]} geometry and colour frame {frame}");
            if (rig!=null) await rig.Sample(frame,last);
        }
        await Snap(bar,"record-pen-controls");
        frame=18;
        if (rig!=null) { await rig.History(false); await rig.Sample(frame,last); }
        else InkUndoCase.KeyPress(bar,Key.Z,KeyModifiers.Control);
        var mod=OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        Check(Find("inkRedo").IsEnabled,$"F09-13 {mod}+Z removes badge");
        frame=21;
        if (rig!=null) { await rig.History(true); await rig.Sample(frame,last); }
        else InkUndoCase.KeyPress(bar,Key.Y,KeyModifiers.Control);
        Check(!Find("inkRedo").IsEnabled,$"F09-13 {mod}+Y restores badge");
        frame=24;
        await Activate("inkClear");
        if (rig!=null) await rig.Sample(frame,last);
        Check(!Find("inkClear").IsEnabled && Find("inkUndo").IsEnabled,"F09-13 clear is undoable");
        frame=27;
        await Activate("inkUndo");
        if (rig!=null) await rig.Sample(frame,last);
        frame=30;
        await Activate("inkRedo");
        if (rig!=null) await rig.Sample(frame,last);
        Check(!Find("inkClear").IsEnabled && !Find("inkRedo").IsEnabled,"F09-13 redo clear");
    }

    private async Task Export(string session)
    {
        var ffmpeg=Path.Combine(AppContext.BaseDirectory,"env","bin",rig!=null ? "ffmpeg" : "ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Missing isolated FFmpeg");
        async Task Media(params string[] args)
        {
            var info=new ProcessStartInfo(ffmpeg) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-nostdin","-n","-v","error","-protocol_whitelist","file"} };
            info.Environment.Remove("FFREPORT");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            if (!await FlyPin.Core.VideoExport.Encode(info,token)) throw new IOException("Cannot process "+args[^1]);
        }
        string format=rig!=null ? "bgra" : "gray";
        string raw=Path.Combine(Root,"pen."+format),clip=Path.Combine(session,"clip-000000-0000000033.mkv");
        string movie=Path.Combine(Root,"record-pens.mp4"),rgb=Path.Combine(Root,"pen.rgb");
        var background=rig?.Movie.ToArray() ?? new byte[Width*Height*Frames];
        if (rig==null) Array.Fill(background,(byte)24);
        else Check(background.Length==Width*Height*Frames*4 && timeline==null,
            $"F09-13 33 {rig.Input} desktop reads of 320x180, no synthetic PNG track");
        await File.WriteAllBytesAsync(raw,background,token);
        await Media("-f","rawvideo","-pixel_format",format,"-video_size","320x180","-framerate","12","-i",raw,
            "-an","-c:v","ffv1","-pix_fmt","yuv420p",clip);
        var draft=new RecordingDraft(session,size,Frames,false,rig==null && timeline!.HasInk);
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
