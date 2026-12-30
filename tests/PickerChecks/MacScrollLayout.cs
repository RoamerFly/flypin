using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private async Task VerifyMacScrollLayout(IClassicDesktopStyleApplicationLifetime app,Process peer,string root,
        Window bar,TextBlock dimensions,PixelRect box,int scale,SKBitmap clean,MacPeer focused,Func<MacPeer> state,
        Action<PixelPoint> guard,nint before,Action<string> note,CancellationToken stop)
    {
        static void Check(bool ok,string detail)
        {
            if (!ok) throw new IOException("F06-03 "+detail);
        }
        static PixelRect Frame(Window w)=>new(w.PointToScreen(default),PixelSize.FromSize(w.ClientSize,1));
        async Task Wait(Func<bool> ready,string stage)
        {
            var timer=Stopwatch.StartNew();
            while (!ready())
            {
                if (peer.HasExited || timer.Elapsed.TotalSeconds>10) throw new IOException("Timeout at "+stage);
                await Task.Delay(50,stop);
            }
        }
        var screen=Screens.Primary ?? throw new IOException("Missing monitor");
        var area=screen.Bounds;
        var work=screen.WorkingArea;
        var expected=new PixelRect(Math.Max(work.X,box.Right-694),box.Bottom+10,694,44);
        var windows=app.Windows.Where(w=>w.IsVisible).ToArray();
        var shades=windows.Where(w=>w.Title=="长截图选区外遮罩").ToArray();
        var preview=windows.SingleOrDefault(w=>w.Title=="长图预览");
        var layout=string.Join("/",windows.Select(w=>$"{w.Title}={Frame(w)}"));
        note($"scroll area {area}, work {work}, hole {box}, {layout}");
        Check(windows.Length==6 && shades.Length==4 && preview!=null && Frame(bar)==expected &&
            work.Contains(expected) && work.Contains(Frame(preview)) &&
            windows.All(w=>!w.IsActive && !w.ShowActivated && w.Topmost && area.Contains(Frame(w)) &&
                !Frame(w).Intersects(box)) && !Frame(preview).Intersects(expected) &&
            shades.All(w=>w.Opacity==.47),"panel placement, expected "+expected);
        PixelRect[] mask=[
            new(area.X,area.Y,area.Width,box.Y-area.Y),new(area.X,box.Bottom,area.Width,area.Bottom-box.Bottom),
            new(area.X,box.Y,box.X-area.X,box.Height),new(box.Right,box.Y,area.Right-box.Right,box.Height)];
        Check(mask.All(rect=>shades.Count(w=>Frame(w)==rect)==1),"missing shade or changed boundary");
        var strip=bar.GetVisualDescendants().OfType<StackPanel>().Single(p=>p.Children.Contains(dimensions));
        var controls=strip.Children.Where(c=>c.IsVisible).ToArray();
        Check(controls.Length==14 && controls.All(c=>c.IsEffectivelyVisible && c.IsEffectivelyEnabled) &&
            strip.Orientation==Orientation.Horizontal && controls[0] is TextBlock { Text:"⠿",Width:17 } &&
            ToolTip.GetTip(controls[0]) as string=="拖动工具栏" && AutomationProperties.GetName(controls[0])=="拖动工具栏" &&
            controls[1]==dimensions && dimensions.Width==98 && dimensions.Text==$"{box.Width*scale} × {box.Height*scale}" &&
            controls[2] is ComboBox { Name:"direction",Width:96,Height:34,SelectedIndex:0 } &&
            controls[3] is CheckBox { Name:"auto",Width:67,Height:34,IsChecked:false } &&
            AutomationProperties.GetName(controls[2])=="拼接方向" && AutomationProperties.GetName(controls[3])=="自动滚动",
            "grip, dimensions, axis or automatic mode");
        string[] names=["restart","toggleLongPreview","splitPdf","quickLong","ocrLong","pinLong","saveLong","done","copyLong","closeLong"];
        string[] tips=["重新开始（L）","拼接预览","分片 PDF","快速保存（Cmd+Shift+S）","识字（Shift+C）",
            "贴图（Cmd+T）","保存（Cmd+S）","送到工作台（E）","复制（Cmd+C）","结束（Esc）"];
        for (int n=0;n<names.Length;n++)
        {
            var button=(Button)controls[4+n];
            var at=button.TranslatePoint(default,bar);
            var accent=button.Foreground is ISolidColorBrush brush && brush.Color==
                Color.Parse(button.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark ? "#7CEEC0" : "#14684F") &&
                button.Background!=Brushes.Transparent;
            Check(button.Name==names[n] && button.Bounds.Size==new Size(36,34) && at==new Point(292+n*40,5) &&
                ToolTip.GetTip(button) as string==tips[n] && AutomationProperties.GetName(button)==tips[n] &&
                button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(p=>p.Data!=null) &&
                accent==(n is 1 or 8),$"button {names[n]} at {at} {button.Bounds.Size}, {ToolTip.GetTip(button)}, accent={accent}");
        }
        var safe=focused.Safe;
        // The private AppKit document is white at all four sample sites.
        PixelPoint[] samples=[new(safe.X+12,box.Y-28),new(safe.X+12,box.Bottom+110),
            new(safe.X+12,box.Y+120),new(safe.Right-18,box.Y+18)];
        var band=new PixelRect(safe.X,safe.Y,safe.Width,box.Bottom+128-safe.Y);
        Check(safe.Contains(band) && samples.All(p=>band.Contains(p) && !Frame(preview!).Contains(p) &&
            !expected.Contains(p)),"screen sample outside the private page");
        string Layers()
        {
            guard(new PixelPoint(box.X+10,box.Y+10));
            Check(state()==focused,"source focus or delivered input changed");
            for (int i=0;i<mask.Length;i++)
            {
                var shade=shades.Single(w=>Frame(w)==mask[i]);
                MacPointer.CheckPinTarget(shade,peer.Id,focused.Number,samples[i],true);
            }
            return string.Join("/",windows.Select(w=>MacPointer.ScrollLayer(w,Frame(w),w!=bar)));
        }
        var levels=Layers();
        using var frame=await DesktopCapture.Grab(band,true,stop) ?? throw new IOException("No layout pixels");
        Check(Layers()==levels && frame.Width==band.Width*scale && frame.Height==band.Height*scale,
            "native screen geometry changed while sampling");
        int X(int x)=>(x-band.X)*scale;
        int Y(int y)=>(y-band.Y)*scale;
        for (int y=0;y<box.Height*scale;y++)
        for (int x=0;x<box.Width*scale;x++)
            if (frame.GetPixel(X(box.X)+x,Y(box.Y)+y)!=clean.GetPixel(x,y))
                throw new IOException($"F06-03 masked hole at {x},{y}");
        var colors=samples.Select(p=>frame.GetPixel(X(p.X),Y(p.Y))).ToArray();
        Check(colors.Distinct().Count()==1 && colors.All(c=>c.Red is >=110 and <=210 && c.Green is >=110 and <=210 &&
            c.Blue is >=110 and <=210),"expected four equal darkened white areas, found "+string.Join("/",colors));
        using var row=new SKBitmap();
        Check(frame.ExtractSubset(row,SKRectI.Create(X(expected.X+290),Y(expected.Y),400*scale,44*scale)),
            "no command pixels");
        var icons=new HashSet<string>();
        for (int n=0;n<10;n++)
        {
            using var icon=new SKBitmap();
            Check(row.ExtractSubset(icon,SKRectI.Create((n*40+8)*scale,10*scale,24*scale,24*scale)),
                "missing icon "+names[n]);
            var pixels=icon.Pixels;
            Check(pixels.Max(c=>c.Green)-pixels.Min(c=>c.Green)>40 &&
                icons.Add(string.Join(",",pixels.Select(p=>(uint)p))),"blank or duplicated icon "+names[n]);
        }
        using (var png=row.Encode(SKEncodedImageFormat.Png,100))
            File.WriteAllBytes(Path.Combine(root,"layout-commands.png"),png.ToArray());
        note($"scroll 14 controls in order, 10 rendered icons, Cmd tips, preview and copy accent, native layers={levels}, " +
            $"shade pixels={string.Join("/",colors)}, hole={box.Width*box.Height*scale*scale} exact");
        var click=new PixelPoint(box.X+10,box.Y+10);
        void Document()
        {
            guard(click);
            Check(state()==focused && MacPointer.ScrollWindowAt(click)==focused.Number,"target under the hole");
        }
        MacPointer.MacFocusMouse(5,click,Document);
        await Task.Delay(160,stop);
        MacPointer.MacFocusMouse(1,click,Document);
        MacPointer.MacFocusMouse(2,click,Document);
        var hit=focused with { Down=focused.Down+1,Up=focused.Up+1 };
        var receipt=Path.Combine(root,"layout-click");
        await Wait(()=>state()==hit && File.Exists(receipt) &&
            File.ReadAllText(receipt)==$"{hit.Up} {click.X} {click.Y}","independent click receipt");
        var close=(Button)controls[^1];
        int closed=0;
        close.Click+=(_,_)=>closed++;
        PixelPoint Center()=>close.PointToScreen(new Point(close.Bounds.Width/2,close.Bounds.Height/2));
        var point=Center();
        void CloseTarget()
        {
            stop.ThrowIfCancellationRequested();
            Check(state()==hit && point==Center() && close.IsEffectivelyVisible && close.IsEffectivelyEnabled &&
                Frame(bar)==expected && safe.Contains(point) && MacPointer.FocusGeneration()==before,"changed close target");
            MacPointer.CheckPinTarget(bar,peer.Id,focused.Number,point,false);
        }
        MacPointer.MacFocusMouse(5,point,CloseTarget);
        await Task.Delay(160,stop);
        MacPointer.MacFocusMouse(1,point,CloseTarget);
        MacPointer.MacFocusMouse(2,point,CloseTarget);
        await Wait(()=>closed==1 && !capturing && scrollController==null && !app.Windows.Any(w=>w.IsVisible),
            "close all panels");
        var final=state();
        Check(final.Down==hit.Down && final.Up==hit.Up && final.Wheel==0 &&
            MacPointer.FocusGeneration()==before,"unexpected input or export");
        note($"scroll native hole click {click} received once, unchanged document focus, close {point} once, all six windows gone");
    }
}

internal static partial class MacPointer
{
    internal static int ScrollLayer(Window host,PixelRect expected,bool through)
    {
        var native=NativeWindow(host);
        if (native==0 || Send(native,sel_registerName("isVisible"))==0 ||
            (Send(native,sel_registerName("ignoresMouseEvents"))!=0)!=through)
            throw new IOException("Missing native panel or mouse passthrough at "+expected);
        var id=Send(native,sel_registerName("windowNumber"));
        var list=CGWindowListCopyWindowInfo(1|16,0);
        if (list==0) throw new IOException("Missing window ownership data");
        try
        {
            var integer=sel_registerName("intValue");
            for (nint i=0;i<CFArrayGetCount(list);i++)
            {
                var item=CFArrayGetValueAtIndex(list,i);
                int Value(nint key)=>GetInteger(CFDictionaryGetValue(item,key),integer);
                if (Value(WindowKeys.Number)!=id) continue;
                var bounds=CFDictionaryGetValue(item,WindowKeys.Frame);
                int level=Value(WindowKeys.Layer);
                if (Value(WindowKeys.Owner)!=Environment.ProcessId || level<=0 || bounds==0 ||
                    CGRectMakeWithDictionaryRepresentation(bounds,out var box)==0) break;
                var actual=ScreenRect(box.Origin.X,box.Origin.Y,box.Size.X,box.Size.Y);
                if (actual!=expected) throw new IOException($"CGWindow frame {actual}, expected {expected}");
                return level;
            }
        }
        finally { CFRelease(list); }
        throw new IOException("Missing elevated private panel at "+expected);
    }
}
