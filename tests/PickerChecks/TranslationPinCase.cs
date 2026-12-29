#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTranslationPin(IClassicDesktopStyleApplicationLifetime app)
    {
        if ((Environment.GetEnvironmentVariable("FLYPIN_TRANSLATION_PIN") ?? "copy")!="copy")
            throw new ArgumentException("Unknown translation pin case");
        if (!workbench || IsVisible || canReactivate || tray!=null || source!=null || pins.Count!=0 ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Detached translation test profile required");

        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var provider=new TextFixtures.Provider();
        using var offline=new HttpClient(provider);
        var language=LanguageService.Current;
        var fullscreen=translationFullscreen;
        var session=pinSession;
        var output=testCaptureOutput;
        try
        {
            LanguageService.Current=new LanguageService(false,3,"offline","mock") { Transport=offline };
            translationFullscreen=()=>false;
            pinSession=new PinSessionSettings(false,false);
            testCaptureOutput=_=>throw new IOException("Unexpected capture copy");
            using var frame=new SKBitmap(480,240,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(SKColors.Orange);
            SelectionDelivery? pending=null;
            await UseSelection(frame,new PixelRect(80,100,480,240),new PixelRect(20,30,320,120),
                null,false,null,directAction:RegionAction.Translate,deliver:d=>pending=d).WaitAsync(stop.Token);
            using var selection=pending ?? throw new IOException("No translation handoff");
            await DeliverSelection(selection).WaitAsync(stop.Token);
            await InkUndoCase.Until(()=>pins.Count==1 && pins.Single().IsVisible &&
                pins.Single().ClientSize.Width>0,"translated selection",stop.Token);
            var pin=pins.Single();
            string expected="Alpha ja"+Environment.NewLine+"Beta";
            Check(provider.Targets.SequenceEqual(["ja"]) && pin.Translation==expected && !IsVisible &&
                pin.Name=="translationPin" && pin.TrayTitle=="译文贴图" &&
                (DesktopCapture.UsesPortal ? pin.Title?.StartsWith("FlyPin 贴图 · ")==true : pin.Title=="译文贴图") &&
                app.Windows.Contains(pin) && !app.Windows.Any(w=>w.IsVisible && w.Title=="截图翻译"),
                "F08-02 selection creates a named translation card with the two offline lines");
            await pin.CheckTranslationViewCopy(expected,stop.Token);
        }
        finally
        {
            testCaptureOutput=output;
            pinSession=session;
            translationFullscreen=fullscreen;
            LanguageService.Current=language;
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }
}

internal sealed partial class PinWindow
{
    internal async Task CheckTranslationViewCopy(string expected,CancellationToken token)
    {
        var shell=(Border)Content!;
        var body=shell.Child!;
        var menu=shell.ContextMenu!;
        object? received=null;
        int deliveries=0;
        bool clicked=false;
        var previousPhoto=photo;
        var previousText=textCopyFixture;
        var previousMove=TestMoveRequest;
        // Bind both destinations before routing input. A second delivery, even
        // of the other type, must not silently replace the first one.
        textCopyFixture=value=>{ received=value; deliveries++; };
        photo=photo with { Copy=(sender,png)=>
        {
            if (sender!=this) throw new IOException("Wrong image sender");
            received=png.ToArray();
            deliveries++;
            return Task.CompletedTask;
        }};
        TestMoveRequest=e=>{ clicked=e.ClickCount==1; e.Handled=true; };
        try
        {
            UpdateLayout();
            using var input=new InkEditInput(body,p=>new Point(p.X,p.Y));
            int x=(int)(body.Bounds.Width/2), y=(int)(body.Bounds.Height/2);
            input.Click(x,y);
            using var pointer=new Pointer(956,PointerType.Mouse,true);
            var wheel=new PointerWheelEventArgs(body,pointer,this,new Point(x,y),4,new(),0,new Vector(0,10));
            body.RaiseEvent(wheel);
            Check(clicked && wheel.Handled && Math.Abs(zoom*RenderScaling-2)<.001 && deliveries==0,
                "F08-02 click and wheel enlarge the translated selection to 200% without copying");
            var key=new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.C,KeyModifiers=KeyModifiers.Control };
            body.RaiseEvent(key);
            Check(key.Handled && deliveries==1 && received is string text && text==expected,
                "F08-02 Ctrl+C from the card surface delivers exact multiline text only");

            UpdateLayout();
            input.Click(x,y,right:true);
            await InkUndoCase.Until(()=>menu.IsOpen,"translation right click",token);
            var items=menu.Items.OfType<MenuItem>().ToArray();
            var copy=items.First();
            var image=items.Single(i=>i.Header as string=="复制当前图像");
            await InkUndoCase.Until(()=>copy.IsEffectivelyVisible && image.IsEffectivelyVisible,
                "translation menu commands",token);
            Check(copy.Header as string=="复制译文" && copy.IsEnabled && image.IsEnabled &&
                copy.InputGesture?.Key==Key.C &&
                copy.InputGesture.KeyModifiers==(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control) &&
                image.InputGesture==null && deliveries==1,
                "F08-02 visible menu gives only its leading translation command the copy shortcut");
            image.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (menu.IsOpen) menu.Close();
            if (deliveries!=2 || received is not byte[] bytes ||
                !bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}))
                throw new IOException("Expected one PNG from the image command");
            using var decoded=SKBitmap.Decode(bytes) ?? throw new IOException("Invalid translated PNG");
            using var card=SKBitmap.Decode(Png()) ?? throw new IOException("Invalid translation surface");
            if (card.Width!=320 || card.Height!=120 || decoded.Width!=640 || decoded.Height!=240)
                throw new IOException($"Unexpected view {card.Width}x{card.Height} -> {decoded.Width}x{decoded.Height}");
            int glyphs=0;
            var background=card.GetPixel(0,0);
            for (int row=0;row<decoded.Height;row++)
            for (int column=0;column<decoded.Width;column++)
            {
                var pixel=decoded.GetPixel(column,row);
                if (pixel!=card.GetPixel(column/2,row/2))
                    throw new IOException($"Translated card pixel mismatch at {column},{row}");
                if (pixel!=background) glyphs++;
            }
            File.WriteAllBytes(Path.Combine(Root,"translated-view.png"),bytes);
            Check(background!=SKColors.Orange && glyphs>100 && IsVisible,
                "F08-02 right-click image pastes only a 640x240 PNG, every pixel matches the enlarged translation");
        }
        finally
        {
            if (menu.IsOpen) menu.Close();
            TestMoveRequest=previousMove;
            textCopyFixture=previousText;
            photo=previousPhoto;
        }
    }
}
#endif
