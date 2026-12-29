#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal void ExerciseTransform(List<byte[]> copied,List<byte[]> translated)
    {
        var translate=photo.Translate;
        photo=photo with {
            Copy=(_,png)=>{ copied.Add(png); return Task.CompletedTask; },
            Translate=(pin,png,language)=>{ translated.Add(png); return translate(pin,png,language); }
        };
        ChangeCrop(new PinCrop(32,16,160,320),false);
        TransformPress(Key.D3);
        TransformPress(Key.NumPad1);
        TransformPress(Key.D6);
        ResizeTo(.5/RenderScaling);
        ChangeOpacity(.5);
    }

    internal void TransformPress(Key key,KeyModifiers modifiers=0)
    {
        var press=new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=key, KeyModifiers=modifiers };
        RaiseEvent(press);
        if (!press.Handled) throw new IOException($"Unconsumed {modifiers} {key}");
    }

    internal void TransformSelect(string group,string label)
    {
        var parent=((Border)Content!).ContextMenu!.Items.OfType<MenuItem>().Single(m=>m.Header as string==group);
        var item=parent.Items.OfType<MenuItem>().Single(m=>m.Header as string==label);
        if (!item.IsEnabled) throw new IOException("Disabled "+label);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    internal (bool,bool) TransformRetention => (persisted,automatic);

    internal void CheckComposedCrop()
    {
        // Mirror a 160x320 crop horizontally, then rotate it clockwise.
        // In edge coordinates (72,56) lands at (320-(56-16),160-(72-32)).
        var raw=new PixelSize(400,360);
        var point=new MarkPoint(72,56);
        Check(effects.Crop==new PinCrop(24,208,320,160) && effects.ViewPoint(raw,point)==new Point(280,120) &&
            effects.OriginalPoint(raw,280,120)==point && marks.Single().Points[0]==new MarkPoint(60,44),
            "F04-11/12 combined crop, mirror and clockwise turn preserve mark coordinates in both directions");
        using var actual=SKBitmap.Decode(Png());
        Check(actual.Width==320 && actual.Height==160 && actual.GetPixel(280,120)==new SKColor(255,102,153) &&
            actual.GetPixel(20,20)==new SKColor(223,143,79),"F04-12 inverted crop and rotated visible mark agree");
    }
}

public partial class SaveWindow
{
    internal async Task CheckPinTransform(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached workbench and fresh isolated data required");
        string[] all=["combine","read","copy","save","quick"];
        var selected=Environment.GetEnvironmentVariable("FLYPIN_PIN_TRANSFORM")?.Split(',') ?? all;
        if (selected.Length==0 || selected.Except(all).Any()) throw new ArgumentException("Unknown pin case");
        using var sample=new SKBitmap(400,360,SKColorType.Bgra8888,SKAlphaType.Premul);
        var ground=new SKColor(32,112,176);
        sample.Erase(ground);
        for(int y=-9;y<10;y++) for(int x=-9;x<10;x++)
        {
            sample.SetPixel(120+x,264+y,new SKColor(255,255,255,128));
            sample.SetPixel(160+x,76+y,SKColors.Transparent);
        }
        var ink=new PinMark(PinTool.Cover,0xff009966,4,[new(60,44),new(84,68)]);
        var pin=PinWindow.FromReview(EditorInkRenderer.Png(sample),[ink],Report);
        var copied=new List<byte[]>();
        var inputs=new List<byte[]>();
        pinSession=new PinSessionSettings(false,false);
        AddPin(pin);
        await Task.Delay(90);
        pin.ExerciseTransform(copied,inputs);
        var previous=LanguageService.Current;
        var fullscreen=translationFullscreen;
        var handler=new Provider();
        using var offline=new HttpClient(handler);
        LanguageService.Current=new LanguageService(false,2,"offline","mock") { Transport=offline };
        translationFullscreen=()=>false;
        int reads=0;
        static bool RecognitionPixels(SKBitmap shot)=>shot.Width==320 && shot.Height==160 &&
            shot.GetPixel(280,120)==new SKColor(0,153,102) && shot.GetPixel(20,20)==new SKColor(32,112,176) &&
            shot.GetPixel(72,72).Alpha==128;
        static bool VisiblePixels(SKBitmap shot)
        {
            if (shot.Width!=160 || shot.Height!=80) return false;
            var marked=shot.GetPixel(140,60);
            return marked.Alpha==128 && marked.Red==255 && Math.Abs(marked.Green-102)<=1 &&
                Math.Abs(marked.Blue-153)<=1 && shot.GetPixel(36,36).Alpha==64 && shot.GetPixel(130,16).Alpha==0;
        }
        bool OriginalPixels(SKBitmap shot)=>shot.Width==400 && shot.Height==360 && shot.GetPixel(72,56)==ground &&
            shot.GetPixel(120,264).Alpha==128 && shot.GetPixel(160,76).Alpha==0;
        OcrWindow.pinReadFixture=(image,turns,cancel)=>
        {
            cancel.ThrowIfCancellationRequested();
            using var data=image.Encode(SKEncodedImageFormat.Png,100);
            using var pixels=SKBitmap.Decode(data);
            reads++;
            return Task.FromResult(turns==0 && RecognitionPixels(pixels) ? "原色样片 101" : "wrong image");
        };
        string folder=Directory.CreateDirectory(Path.Combine(Root,"pin-output")).FullName;
        try
        {
            if (selected.Contains("combine")) pin.CheckComposedCrop();
            if (selected.Contains("read"))
            {
                pin.TransformPress(Key.C,KeyModifiers.Shift);
                await UntilText(()=>pin.OwnedWindows.OfType<OcrWindow>().Any(w=>w.IsVisible),"pin OCR");
                var ocr=pin.OwnedWindows.OfType<OcrWindow>().Single();
                await ocr.Reading;
                Check(ocr.Result=="原色样片 101" && reads==1 && ocr.IsVisible && pin.IsVisible,
                    "F04-17 Shift+C OCR editor gets native cropped pixels, visible marks, no display filters or opacity");
                ocr.Close();
                foreach (var lang in new[]{"en","fr","en"})
                {
                    int count=pins.Count;
                    if (lang=="fr") pin.TransformSelect("翻译为","法语");
                    else pin.TransformPress(Key.Q,KeyModifiers.Control);
                    await UntilText(()=>pins.Count==count+1,"translated pin "+lang);
                    using var passed=SKBitmap.Decode(inputs.Last());
                    Check(RecognitionPixels(passed) && handler.Targets.Last()==lang &&
                        pins[^1].Translation?.Contains("Alpha "+lang)==true && pins[^1].IsVisible && pin.IsVisible &&
                        LanguageService.Current.Language==2 && !File.Exists(Path.Combine(Portable.Data,LanguageService.ChoicesFile)),
                        "F04-17 same input to translation, visible card "+lang+" with default unchanged");
                }
                Check(handler.Targets.SequenceEqual(["en","fr","en"]) && inputs.Count==3,"F04-17 temporary target expires after one action");
            }
            if (selected.Contains("copy"))
            {
                pin.TransformPress(Key.C,KeyModifiers.Control);
                pin.TransformSelect("图像处理","复制原图");
                Check(copied.Count==2,"F04-18 two output requests to isolated image receiver");
                File.WriteAllBytes(Path.Combine(folder,"view.png"),copied[0]);
                File.WriteAllBytes(Path.Combine(folder,"original.png"),copied[1]);
                using var current=SKBitmap.Decode(copied[0]);
                using var original=SKBitmap.Decode(copied[1]);
                Check(VisiblePixels(current) && OriginalPixels(original),
                    "F04-18 view is a 160x80 half-opacity inverted crop with a mark; original is unmodified 400x360");
            }
            if (selected.Contains("save"))
            {
                pin.TogglePersistence();
                foreach(bool raw in new[]{false,true})
                {
                    if (raw) pin.TransformSelect("图像处理","原图另存为…");
                    else pin.TransformPress(Key.S,KeyModifiers.Control);
                    await UntilText(()=>pinEditor?.IsVisible==true,"pin save window");
                    var page=pinEditor!;
                    await page.pendingPreview;
                    Check(page.classicImageSave && page.Title=="保存图片" && page.Owner==pin && !IsVisible &&
                        app.Windows.OfType<SaveWindow>().Count(w=>w.IsVisible)==1 &&
                        page.Stem.Text==(raw?"贴图原图":"贴图") && page.source!=null &&
                        (raw?OriginalPixels(page.source):VisiblePixels(page.source)) &&
                        page.OutputSize()==(raw?(400,360):(160,80)),
                        "F04-19 classic save uses exact "+(raw?"original":"view")+" source, size and name");
                    page.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
                    await UntilText(()=>pinEditor==null,"cancel pin save");
                    Check(pin.IsVisible && pin.TransformRetention==(true,false) && page.exportedPath==null &&
                        !page.IsVisible,"F04-19 Escape leaves explicit pin retention unchanged");
                }
            }
            if (selected.Contains("quick"))
            {
                var retained=pin.TransformRetention;
                new QuickOptions(folder,"快存_%width%x%height%.png",false,false).Store();
                string path=Path.Combine(folder,"快存_160x80.png");
                pin.TransformPress(Key.S,KeyModifiers.Control|KeyModifiers.Shift);
                await UntilText(()=>File.Exists(path) && !savingImage,"quick view");
                using var pixels=SKBitmap.Decode(path);
                Check(VisiblePixels(pixels) && pin.IsVisible && !IsVisible && pin.TransformRetention==retained &&
                    pinEditor==null && !quickBusy,"F04-19 quick save matches rendered view and never opens an editor");
            }
        }
        finally
        {
            OcrWindow.pinReadFixture=null;
            translationFullscreen=fullscreen;
            LanguageService.Current=previous;
            pinEditor?.Close();
            foreach(var item in pins.ToArray()) item.ExitSession(false);
        }
    }
}
#endif
