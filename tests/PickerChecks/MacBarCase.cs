#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckMacBar(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string mode=Env("FLYPIN_MAC_BAR") ?? "";
        bool full=mode=="full";
        var rid=ProfileTestDesktop.RequireProfileDesktop();
        if (!OperatingSystem.IsMacOS() || mode is not ("normal" or "full") || rid!=Env("RID") ||
            Path.GetFileName(Root)!="capture-mac-bar-"+mode ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(Env("GITHUB_WORKSPACE")!,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || IsVisible || canReactivate || tray!=null || source!=null || capturing ||
            registered.Count!=0 || testRecordingPause!=null || recordingPause!=null || TestRecordDialog ||
            !RecordingToolbar.Available || RecordingHost.Fixture || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || !MacPointer.MacPauseAllowed() ||
            Screens.All is not [var monitor] || MacPointer.ActiveDisplays() is not [var screen] ||
            monitor.Bounds!=screen || screen.Position!=default || monitor.Scaling is not (1 or 2))
            throw new IOException("Isolated Mac recording desktop required");
        // Require the preflight-only ScreenCaptureKit child and virtual mic
        // built by mac_pause_audio.py. No test on the user's installed app.
        string tools=Path.Combine(AppContext.BaseDirectory,"env","recorder");
        var hashes=File.ReadAllLines(Path.Combine(tools,"mac-pause-fixtures.txt"));
        foreach (var (file,index) in new[]{("FlyPin.Capture",0),("FlyPin.Microphone",1)})
        {
            var input=new FileInfo(Path.Combine(tools,file));
            if (input.LinkTarget!=null || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input.FullName)))!=hashes[index])
                throw new IOException("Expected the staged native "+file);
        }
        int scale=(int)monitor.Scaling;
        var work=monitor.WorkingArea;
        var area=full ? screen : new PixelRect(work.X+52,work.Y+65,320,128);
        var pixels=new PixelRect(area.X*scale,area.Y*scale,area.Width*scale,area.Height*scale);
        var size=new PixelSize(screen.Width*scale,screen.Height*scale);
        var layout=RecordingToolbar.Layout(screen,size,pixels,1);
        if ((!full && !work.Contains(area)) || layout.Actual!=area || (layout.Placement==null)!=full ||
            (pixels.Width&1)!=0 || (pixels.Height&1)!=0)
            throw new IOException($"Mac recording geometry {screen} work={work} area={area} layout={layout}");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var token=timeout.Token;
        string label="F09-09 Mac "+mode;
        var movie=Path.Combine(Root,"toolbar.mp4");
        var page=new Window { Title="FlyPin Mac recording source",WindowDecorations=WindowDecorations.None,
            WindowStartupLocation=WindowStartupLocation.Manual,Position=area.Position,
            Width=area.Width,Height=area.Height,CanResize=false,Background=Brushes.Blue };
        Window? bar=null;
        string? inkOpened=null;
        using var observer=Window.WindowOpenedEvent.AddClassHandler<Window>((w,_)=>{
            if (w.Title=="FlyPin · 录屏") bar??=w;
            if (full && w is RecordingInkBoard) inkOpened=$"{w.Position}/{w.ClientSize}";
        },RoutingStrategies.Direct,true);
        string State()=>bar?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t=>t.Name=="recordingStatus")?.Text?.Replace(" ","") ?? "";
        bool OwnsSource()=>page.IsVisible && page.PointToScreen(default)==area.Position &&
            PixelSize.FromSize(page.ClientSize,1)==area.Size && MacPointer.MacPauseOwns(page,area);
        string InkState()
        {
            if (!full || inkOpened==null) return "";
            var layer=app.Windows.OfType<RecordingInkBoard>().FirstOrDefault(w=>w.IsVisible);
            return layer==null ? $" opened={inkOpened} ink=hidden" :
                $" opened={inkOpened} ink={layer.PointToScreen(default)}/{layer.ClientSize} input={layer.IsHitTestVisible} "+
                MacPointer.MacBarLayer(layer,bar,screen);
        }
        void Trace(string step)=>File.AppendAllText(Path.Combine(Root,"steps.txt"),
            $"{step} page={page.Position}/{page.ClientSize}/{page.IsActive} bar={bar?.Position}/{bar?.IsVisible}/{bar?.IsActive} "+
            $"registered={recordingPause!=null} state={State()}{InkState()}\n");
        page.Show();
        try
        {
            if (full) MacPointer.MacBarBackdrop(page,screen,true);
            else page.Position=area.Position;
            await Task.Delay(450,token);
            Trace("source");
            if (!OwnsSource()) throw new IOException("Recording source must cover the complete original rectangle");
            using var preview=await DesktopCapture.Grab(area,true,token) ?? throw new IOException("Missing source");
            if (!OwnsSource() || preview.Width!=pixels.Width || preview.Height!=pixels.Height)
                throw new IOException("Recording source dimensions changed");
            foreach (int x in new[]{0,preview.Width/2,preview.Width-1})
            foreach (int y in new[]{0,preview.Height/2,preview.Height-1})
            {
                var c=preview.GetPixel(x,y);
                if (c.Blue<240 || c.Red>15 || c.Green>15)
                    throw new IOException($"Mac recording source edge not covered at {x},{y} {c}");
            }
            if (full) MacPointer.MacBarBackdrop(page,screen,false);
            // RecordingToolbar expects a full-size preview. Only the owned
            // window is captured for the ordinary rectangle.
            using var frame=full ? preview : new SkiaSharp.SKBitmap(size.Width,size.Height);
            if (!full)
            {
                frame.Erase(SkiaSharp.SKColors.Black);
                using var canvas=new SkiaSharp.SKCanvas(frame);
                canvas.DrawBitmap(preview,pixels.X,pixels.Y);
                preview.Dispose();
            }
            var run=RecordingToolbar.Run(this,screen,pixels,1,Root,null,frame,false);
            async Task Until(Func<bool> ready,string step)
            {
                Trace(step);
                while (!ready())
                {
                    if (run.IsCompleted) throw new IOException(step+" finished early: "+await run);
                    if (token.IsCancellationRequested)
                    {
                        Trace("timeout "+step);
                        throw new IOException(step+" "+State()+" "+Message.Text);
                    }
                    await Task.Delay(25);
                }
            }
            T? Visible<T>() where T:Window=>app.Windows.OfType<T>().SingleOrDefault(w=>w.IsVisible);
            await Until(()=>Visible<RecordingOptions>()?.ClientSize.Width>0,"options");
            var dialog=Visible<RecordingOptions>()!;
            dialog.UpdateLayout();
            T Field<T>(string name) where T:Control=>dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            Field<CheckBox>("quick").IsChecked=false;
            Field<CheckBox>("inputCues").IsChecked=false;
            var notice=Field<TextBlock>("deviceNotice").Text ?? "";
            Check(dialog.Source==0 && dialog.Camera==null && Field<Button>("start").IsEffectivelyEnabled &&
                (!full || notice.Contains("F8")),label+" x"+scale+" "+pixels+" "+notice);
            Button? ButtonFor(string caption)=>bar?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b=>b.Content as string==caption && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
            void Press(string caption)
            {
                var button=ButtonFor(caption) ?? throw new IOException("Missing "+caption+" in "+State());
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Geometry(string caption)
            {
                var visible=bar ?? throw new IOException("Missing recording toolbar");
                var box=new PixelRect(visible.PointToScreen(default),PixelSize.FromSize(visible.ClientSize,1));
                var inside=new PixelRect(box.X+8,box.Y+8,box.Width-16,box.Height-16);
                Check(visible.IsVisible && visible.Topmost && screen.Contains(box) && box.Size==new PixelSize(446,192) &&
                    (full || !box.Intersects(area)) && MacPointer.MacPauseOwns(visible,inside) &&
                    State().Contains($"{pixels.Width}×{pixels.Height}") && State().Contains(':') &&
                    ButtonFor(caption)!=null && ButtonFor("重录")!=null && ButtonFor("停止并剪辑")!=null &&
                    ButtonFor("画笔")!=null && ButtonFor("箭头")!=null,
                    $"{label} {caption} {State()} at {box}");
            }
            async Task ClickTool(string caption)
            {
                var host=bar ?? throw new IOException("Missing paused toolbar");
                var tool=ButtonFor(caption) ?? throw new IOException("Missing "+caption);
                var at=tool.PointToScreen(new(tool.Bounds.Width/2,tool.Bounds.Height/2));
                void Guard()
                {
                    token.ThrowIfCancellationRequested();
                    if (!full || recordingPause!=null || !State().StartsWith("已暂停") ||
                        ButtonFor(caption)!=tool || TopLevel.GetTopLevel(tool)!=host ||
                        !new Rect(tool.Bounds.Size).Contains(tool.PointToClient(at)) || !screen.Contains(at) ||
                        !MacPointer.MacBarTarget(host,at))
                        throw new IOException($"Unsafe paused toolbar target {caption} at {at}");
                }
                Trace("click "+caption);
                MacPointer.InkMouse(5,at,Guard);
                await Until(()=>tool.IsPointerOver && MacPointer.InkCursor()==at,"hover "+caption);
                int clicks=0;
                void Count(object? sender,RoutedEventArgs e)=>clicks++;
                tool.Click+=Count;
                try
                {
                    MacPointer.InkMouse(1,at,Guard);
                    MacPointer.InkMouse(2,at,Guard);
                    await Until(()=>clicks==1 && MacPointer.InkCursor()==at && tool.Classes.Contains("accent"),
                        "single click "+caption);
                }
                finally { tool.Click-=Count; }
            }
            for (int pass=0;pass<2;pass++)
            {
                if (pass==0) Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else Press("继续");
                await Until(()=>bar!=null,"controller");
                if (full)
                {
                    await Until(()=>!bar!.IsVisible && recordingPause!=null,"hidden with F8");
                    MacPointer.MacBarBackdrop(page,screen,true);
                }
                await Until(()=>State().StartsWith("录制中") && OwnsSource() &&
                    (full ? !bar!.IsVisible && recordingPause!=null && page.IsActive : ButtonFor("暂停")!=null),
                    "recording "+pass);
                await Task.Delay(1150,token);
                if (full)
                {
                    if (bar!.IsVisible || recordingPause==null || !OwnsSource()) throw new IOException("F8 route changed");
                    Trace("F8 "+pass);
                    MacPointer.MacBarF8(page);
                    await Until(()=>recordingPause==null && bar.IsVisible,"F8 restore");
                    MacPointer.MacBarBackdrop(page,screen,false);
                }
                else { Geometry("暂停"); Press("暂停"); }
                await Until(()=>State().StartsWith("已暂停") && recordingPause==null && ButtonFor("继续")!=null,"pause");
                await Task.Delay(190,token);
                Geometry("继续");
                if (pass==1) break;
                if (full)
                {
                    await ClickTool("画笔");
                    var sample=new PixelRect(screen.Width/2-8,screen.Height/2-8,16,16);
                    await Until(()=>Visible<RecordingInkBoard>() is { IsHitTestVisible:true } board &&
                        board.PointToScreen(default)==screen.Position && PixelSize.FromSize(board.ClientSize,1)==screen.Size &&
                        MacPointer.MacPauseOwns(board,sample),"native full-screen drawing layer");
                    Geometry("继续");
                    Check(Visible<RecordingInkBoard>()?.MacRecordingArea==screen,label+" full-size layer"+InkState());
                    await ClickTool("操作桌面");
                    await Until(()=>Visible<RecordingInkBoard>()==null,"empty overlay gone");
                    Geometry("继续");
                    Check(ButtonFor("画笔")?.Classes.Contains("accent")==false,
                        label+" native pen, foreground controls above ink, return to desktop");
                }
                page.Background=Brushes.Magenta;
                await Task.Delay(460,token);
                page.Background=Brushes.Lime;
                await Task.Delay(320,token);
            }
            Press("停止并剪辑");
            await Until(()=>Visible<VideoExportDialog>()!=null,"editor");
            var editor=Visible<VideoExportDialog>()!;
            await editor.ClipReady(token);
            await editor.Export(movie).WaitAsync(token);
            Check(await run.WaitAsync(token)==movie && File.Exists(movie) && recordingPause==null,
                label+" final silent MP4"+(full?", two real F8 events released":""));
            await VerifyBarPixels(movie,"Mac "+mode,pixels,token);
        }
        finally { page.Close(); }
    }
}

internal static partial class MacPointer
{
    // Cover the menu and Dock only with our own temporary test image while
    // the recorder is already hidden. Never change the controller or OS UI.
    internal static void MacBarBackdrop(Window page,PixelRect screen,bool cover)
    {
        var window=NativeWindow(page);
        if (window==0 || !page.IsVisible || GetInteger(Send(objc_getClass("NSRunningApplication"),
            sel_registerName("currentApplication")),sel_registerName("processIdentifier"))!=Environment.ProcessId)
            throw new IOException("Missing Mac source window");
        SetWindowInteger(window,sel_registerName("setLevel:"),cover ? CGWindowLevelForKey(8)+2 : 0);
        if (!cover) return;
        CoverDisplay(page,screen);
        page.Activate();
    }

    [DllImport(CG,EntryPoint="CGEventGetFlags")] private static extern ulong BarEventFlags(nint evt);
    internal static string MacBarLayer(Window board,Window? bar,PixelRect screen)
    {
        var ink=NativeWindow(board);
        var controls=bar==null ? 0 : NativeWindow(bar);
        if (ink==0 || controls==0) return "missing native window";
        var number=Send(ink,sel_registerName("windowNumber"));
        var level=sel_registerName("level");
        string frame="unknown";
        var list=number>0 ? CGWindowListCopyWindowInfo(8,(uint)number) : 0;
        if (list!=0)
        {
            try
            {
                if (CFArrayGetCount(list)==1)
                {
                    var bounds=CFDictionaryGetValue(CFArrayGetValueAtIndex(list,0),WindowKeys.Frame);
                    if (bounds!=0 && CGRectMakeWithDictionaryRepresentation(bounds,out var r)!=0)
                        frame=$"{r.Origin.X},{r.Origin.Y}/{r.Size.X}x{r.Size.Y}";
                }
            }
            finally { CFRelease(list); }
        }
        var center=ScrollWindowAt(new(screen.Width/2,screen.Height/2));
        return $"native={frame} levels={Send(controls,level)}/{Send(ink,level)} "+
            $"center={center==number} passThrough={InkFlag(ink,sel_registerName("ignoresMouseEvents"))}";
    }

    internal static bool MacBarTarget(Window bar,PixelPoint point)
    {
        var window=NativeWindow(bar);
        if (window==0 || !bar.IsActive || !bar.IsVisible) return false;
        var number=Send(window,sel_registerName("windowNumber"));
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var workspace=Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace"));
        var front=Send(workspace,sel_registerName("frontmostApplication"));
        return geteuid()!=0 && MacPauseAllowed() && CGPreflightPostEventAccess()!=0 && CanReadControls() &&
            InkFlag(window,sel_registerName("isVisible"))!=0 &&
            InkFlag(window,sel_registerName("ignoresMouseEvents"))==0 &&
            GetInteger(front,sel_registerName("processIdentifier"))==Environment.ProcessId &&
            Send(app,sel_registerName("modalWindow"))==0 && Send(app,sel_registerName("keyWindow"))==window &&
            number>0 && ScrollWindowAt(point)==number;
    }

    internal static void MacBarF8(Window page)
    {
        var app=Send(objc_getClass("NSApplication"),sel_registerName("sharedApplication"));
        var workspace=Send(objc_getClass("NSWorkspace"),sel_registerName("sharedWorkspace"));
        foreach (byte down in new byte[]{1,0})
        {
            var front=Send(workspace,sel_registerName("frontmostApplication"));
            if (geteuid()==0 || !MacPauseAllowed() || CGPreflightPostEventAccess()==0 || !CanReadControls() ||
                !page.IsActive || !page.IsVisible || GetInteger(front,sel_registerName("processIdentifier"))!=Environment.ProcessId ||
                Send(app,sel_registerName("modalWindow"))!=0 || Send(app,sel_registerName("keyWindow"))!=NativeWindow(page))
                throw new IOException("F8 requires our own foreground key window and existing input access");
            var evt=CGEventCreateKeyboardEvent(0,0x64,down);
            if (evt==0) throw new IOException("Cannot create F8");
            try
            {
                if ((BarEventFlags(evt)&0x1F0000)!=0) throw new IOException("Unexpected F8 modifier");
                CGEventPost(0,evt);
            }
            finally { CFRelease(evt); }
        }
    }
}
#endif
