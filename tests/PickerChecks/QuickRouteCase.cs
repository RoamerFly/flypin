using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private Action<string>? testRevealFile;

    internal async Task CheckQuickRoutes(IClassicDesktopStyleApplicationLifetime app)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=stop.Token;
        var folder=Path.Combine(Root,"快捷 保存 #1");
        var relative=Path.GetRelativePath(AppContext.BaseDirectory,folder);
        Check(!Path.IsPathRooted(relative),"F03-19 fixture on same volume");
        string? located=null;
        testRevealFile=path=>located=path;
        var fill=new SKColor(56,74,98);
        var mask=new PinMark(PinTool.Cover,0xffca2430,4,[new(40,34),new(60,54)]);
        var options=new QuickOptions(relative,"快捷_$$%%_%width%x%height%.png",false,false);
        var fixedDate=new DateTime(2026,1,2,3,4,5);
        var defaults=QuickOptions.Read();
        Check(defaults==QuickOptions.Defaults && defaults.Folder=="" &&
            defaults.Name(2,3,fixedDate)=="FlyPin_2026-01-02_03-04-05.png" &&
            options.DirectoryPath()==folder,"F03-19 desktop + timestamp defaults; application-relative directory");
        async Task Wait(Func<bool> ready,string label)
        {
            for(int n=0;n<260 && !ready();n++) await Task.Delay(20,token);
            if (!ready()) throw new IOException(label+" "+Message.Text+" "+string.Join(",",
                app.Windows.Where(w=>w.IsVisible).Select(w=>w.Title)));
        }
        void KeySave(Control c)
        {
            var e=new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.S,
                KeyModifiers=KeyModifiers.Shift|(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control) };
            c.RaiseEvent(e);
            Check(e.Handled,"F03-19 consumed quick save on "+c.GetType().Name);
        }
        Window? Find(string title)=>app.Windows.FirstOrDefault(w=>w.Title==title && w.IsVisible);
        static void Click(Window window,string caption)=>window.GetVisualDescendants().OfType<Button>()
            .Single(b=>b.Content as string==caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static SKBitmap Solid(SKColor c,int w=240,int h=120)
        {
            var bitmap=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(c);
            return bitmap;
        }
        var selected=Environment.GetEnvironmentVariable("FLYPIN_QUICK_CASES")?.Split(',') ??
            ["selector","board","sheet","retry","pin"];
        if (selected.Except(["selector","board","sheet","retry","pin"]).Any()) throw new IOException("Unknown case");
        var previous=Solid(SKColors.Gold);
        SetSource(previous);
        testCaptureTray=true;
        testCaptureSource=(_,_)=>Task.FromResult<SKBitmap?>(Solid(fill,1200,800));
        try
        {
            if (selected.Contains("selector"))
            {
                foreach (var route in new[]{"quick-key","quick-more"})
                {
                    (options with { Notify=route=="quick-key" }).Store();
                    ActivateDesktop(DesktopAction.Capture);
                    await Wait(()=>Find("选择截图区域")?.ClientSize.Width>300,"selector missing");
                    var host=Find("选择截图区域")!;
                    await Task.Delay(110,token);
                    var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                    var box=await picker.ExerciseDelivery(host,route,false,token);
                    string path=Path.Combine(folder,"快捷_$%_520x240"+(route=="quick-key"?"":"_1")+".png");
                    await Wait(()=>!capturing && !savingImage && File.Exists(path),route);
                    using var image=SKBitmap.Decode(path);
                    Check(!host.IsVisible && !IsVisible && source==previous && pinEditor==null &&
                        image.Width==box.Width && image.Height==box.Height && image.GetPixel(1,1)==fill &&
                        Enumerable.Range(116,9).Any(y=>image.GetPixel(260,y)!=fill),
                        "F03-19 "+route+" annotated pixels, escaped variables, conflict suffix, no save page or draft replacement");
                    if (route=="quick-key")
                    {
                        Check(quickNotice?.IsVisible==true && quickLocation==path,"F03-20 notify from hidden host");
                        ((Button)quickNotice!.Content!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(located==path && quickNotice==null && !IsVisible,"F03-20 click passes exact existing item to system reveal");
                    }
                    else Check(quickNotice==null && quickLocation==null && !IsVisible,"F03-20 silent second output");
                }
            }
            if (selected.Intersect(["board","sheet","retry"]).Any())
            {
                Show();
                await Wait(()=>Save.IsEnabled && IsVisible,"workbench");
                await ApplyEditorInk([mask]);
                await Wait(()=>Save.IsEnabled && !editingInk,"ink");
                if (selected.Contains("board"))
                {
                    Directory.CreateDirectory(folder);
                    string path=Path.Combine(folder,"快捷_$%_240x120.png");
                    File.WriteAllText(path,"prior content");
                    (options with { Overwrite=true }).Store();
                    KeySave(this);
                    await Wait(()=>!savingImage && new FileInfo(path).Length>30,"overwrite");
                    using var saved=SKBitmap.Decode(path);
                    Check(!File.Exists(Path.Combine(folder,"快捷_$%_240x120_1.png")) &&
                        saved.GetPixel(50,44)==source!.GetPixel(50,44) && saved.GetPixel(50,44)!=SKColors.Gold &&
                        saved.GetPixel(8,8)==SKColors.Gold && pinEditor==null,"F03-19 workbench overwrites exact file with visible mark");
                }
                if (selected.Contains("sheet"))
                {
                    using var repeat=Solid(SKColors.CadetBlue);
                    workbenchAfter=EditorInkRenderer.Png(repeat);
                    repeatedAt=DateTime.Now;
                    workbenchNote!.Text="这是复拍说明";
                    (options with { Template="对照.png" }).Store();
                    string path=Path.Combine(folder,"对照.png");
                    KeySave(this);
                    await Wait(()=>File.Exists(path) && !savingImage,"sheet");
                    using var sheet=SKBitmap.Decode(path);
                    Check(sheet.Width==516 && sheet.Height>182 &&
                        sheet.GetPixel(62,76)==source!.GetPixel(50,44) && sheet.GetPixel(314,76)==source.GetPixel(50,44) &&
                        sheet.GetPixel(82,102)!=sheet.GetPixel(334,102) && pinEditor==null,
                        "F03-19 review sheet has two different frames with matching masks and caption space");
                    workbenchAfter=null;
                    repeatedAt=null;
                }
                if (selected.Contains("retry"))
                {
                    string blocked=Path.Combine(Root,"占用");
                    File.WriteAllText(blocked,"keep");
                    (options with { Folder=blocked,Template="重试.png" }).Store();
                    KeySave(this);
                    await Wait(()=>Find("快速保存失败")!=null,"retry dialog");
                    Click(Find("快速保存失败")!,"更改设置并重试");
                    await Wait(()=>Find("快速保存设置")!=null,"settings");
                    var settings=Find("快速保存设置")!;
                    settings.GetVisualDescendants().OfType<TextBox>().Single(b=>b.Text==blocked).Text=relative;
                    var expected=source!.GetPixel(50,44);
                    SetSource(Solid(SKColors.MediumPurple,75,80));
                    Click(settings,"保存设置");
                    var path=Path.Combine(folder,"重试.png");
                    await Wait(()=>File.Exists(path) && !savingImage,"retry write");
                    using var retry=SKBitmap.Decode(path);
                    Check(retry.Width==240 && retry.GetPixel(50,44)==expected && retry.GetPixel(1,1)==SKColors.Gold &&
                        File.ReadAllText(blocked)=="keep" && source!.Width==75 && pinEditor==null,
                        "F03-20 settings retry saved original marked pixels despite the live document changing");
                }
                Hide();
            }
            if (selected.Contains("pin"))
            {
                using var original=Solid(SKColors.LightBlue);
                var pin=PinWindow.FromReview(EditorInkRenderer.Png(original),[mask],Report);
                AddPin(pin);
                try
                {
                    await Task.Delay(120,token);
                    (options with { Template="贴图_%width%x%height%_%uuid%.png" }).Store();
                    var (_,_,size)=pin.ExportSnapshot(PinOutput.View);
                    KeySave(pin);
                    string pattern=$"贴图_{size.Width}x{size.Height}_*.png";
                    await Wait(()=>!savingImage && Directory.Exists(folder) && Directory.GetFiles(folder,pattern).Length==1,"pin output");
                    var path=Directory.GetFiles(folder,pattern).Single();
                    using var result=SKBitmap.Decode(path);
                    Check(!IsVisible && pinEditor==null && pin.IsVisible && result.Width==size.Width && result.Height==size.Height &&
                        result.GetPixel(size.Width*50/240,size.Height*44/120)!=result.GetPixel(4,4) &&
                        Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).Split('_').Last(),"N",out _),
                        "F03-19 pin current view with mark, native output size, UUID and no save dialog");
                }
                finally { pin.ExitSession(false); }
            }
        }
        finally
        {
            testRevealFile=null;
            pendingSelection?.Cancel();
            testCaptureSource=null;
            testCaptureTray=null;
        }
    }
}
