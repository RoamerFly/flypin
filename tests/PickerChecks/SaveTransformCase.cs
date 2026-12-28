using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckSaveTransform(IClassicDesktopStyleApplicationLifetime app)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var only=Environment.GetEnvironmentVariable("FLYPIN_TRANSFORM_CASES")?.Split(',');
        const int w=113,h=67;
        SKColor[] colors=[SKColors.Red,SKColors.Green,SKColors.Blue,SKColors.Yellow];
        using var raw=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.White);
        raw.SetPixel(0,0,colors[0]);
        raw.SetPixel(w-1,0,colors[1]);
        raw.SetPixel(w-1,h-1,colors[2]);
        raw.SetPixel(0,h-1,colors[3]);
        raw.SetPixel(24,19,SKColors.Magenta);
        foreach (string scenario in new[] { "zoom","turn","flip","turn-flip","flip-turn","restore" })
        {
            if (scenario=="restore" && OperatingSystem.IsWindows()) continue;
            if (only!=null && !only.Contains(scenario)) continue;
            PinMark[] marks=scenario=="restore"
                ? [new(PinTool.Cover,0xff000000,4,[new(13,12),new(40,36)])] : [];
            using var input=RegionPicker.RenderSelection(raw,marks);
            var dialog=new SaveWindow { pinExport=true, ShowInTaskbar=false };
            dialog.ConfigureImageSave();
            dialog.LoadSelection(input,marks.Length==0 ? null : raw,marks,null,null);
            dialog.Format.SelectedIndex=0;
            using var pointer=new Pointer(532,PointerType.Mouse,true);
            string code=scenario switch { "zoom"=>"F03-08", "restore"=>"F03-11", _=>"F03-09" };
            void Verify(bool success,string description) => Check(success,$"{code} {scenario} {description}");
            void Tool(string name)
            {
                var button=dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==name);
                if (!button.IsEffectivelyEnabled) throw new IOException($"Disabled tool {name}");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            async Task Ready()
            {
                await dialog.pendingPreview.WaitAsync(timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(dialog.UpdateLayout,DispatcherPriority.Background);
                if (dialog.preview==null || dialog.encoded==null || !dialog.Save.IsEnabled || !app.Windows.Contains(dialog))
                    throw new IOException($"{scenario} missing preview or export {dialog.Message.Text}");
            }
            var area=dialog.PreviewArea;
            Visual Root()=>dialog.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing preview root");
            Point At()=>area.TranslatePoint(new Point(area.Bounds.Width*.37,area.Bounds.Height*.41),Root()) ??
                throw new IOException("Detached preview");
            void Wheel(double amount)=>area.RaiseEvent(new PointerWheelEventArgs(
                area,pointer,Root(),At(),1,new(),0,new Vector(0,amount)));
            bool Scale(double ratio) =>
                Math.Abs(dialog.previewTransform.Matrix.M11-ratio)<1e-8 &&
                Math.Abs(dialog.previewTransform.Matrix.M22-ratio)<1e-8;
            bool Fitted()=>Scale(1) && dialog.previewPan==default && dialog.previewZoom==null;
            // Expected order is explicit, clockwise starting at top left.
            // Never use the product's transformation matrix to derive these pixels.
            void Expect(string step,string expected,bool portrait)
            {
                var size=portrait ? (h,w) : (w,h);
                using var stream=new MemoryStream();
                if (dialog.Preview.Source is not Bitmap shown) throw new IOException("Missing displayed image");
                shown.Save(stream,new PngBitmapEncoderOptions());
                using var view=SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("Invalid displayed pixels");
                using var png=SKBitmap.Decode(dialog.encoded!) ?? throw new IOException("Invalid export PNG");
                foreach (var image in new[] { view,png })
                {
                    SKColor[] corners=[image.GetPixel(0,0),image.GetPixel(image.Width-1,0),
                        image.GetPixel(image.Width-1,image.Height-1),image.GetPixel(0,image.Height-1)];
                    string actual=string.Concat(corners.Select(color=>Array.IndexOf(colors,color)));
                    string destination=image==view ? "preview" : "PNG";
                    Verify(actual==expected && (image.Width,image.Height)==size && dialog.OutputSize()==size && Fitted(),
                        $"{step} {destination} corners {actual} expected {expected} at {size}, fit reset");
                    if (expected=="0123")
                        Verify(image.Pixels.SequenceEqual(input.Pixels),$"{step} {destination} pixel-perfect round trip");
                }
            }
            try
            {
                dialog.Show();
                if (scenario=="zoom")
                {
                    dialog.Locked.IsChecked=false;
                    dialog.PixelsWide.Value=79;
                    dialog.PixelsHigh.Value=43;
                }
                await Ready();
                if (scenario=="zoom")
                {
                    var original=dialog.encoded!.ToArray();
                    var request=dialog.pendingPreview;
                    bool Unchanged()=>dialog.OutputSize()==(79,43) && dialog.pendingPreview==request &&
                        dialog.encoded!=null && dialog.encoded.SequenceEqual(original) && dialog.Save.IsEnabled;
                    Wheel(.25);
                    Verify(Scale(1.2) && dialog.previewPan==default,"fractional wheel advances one centered step");
                    Wheel(-4);
                    Verify(Scale(1),"large wheel event also changes one step");
                    Wheel(1);
                    double fit=dialog.FitScale();
                    area.MaxWidth=area.Bounds.Width*.65;
                    area.MaxHeight=area.Bounds.Height*.65;
                    dialog.UpdateLayout();
                    Verify(dialog.FitScale()<fit && Scale(1.2),"zoom remains relative to fit after resizing");
                    for (int i=0;i<15;i++) Wheel(1);
                    Verify(Scale(8),"upper bound 8x");
                    var start=At();
                    var end=start+new Vector(17,-11);
                    area.RaiseEvent(new PointerPressedEventArgs(area,pointer,Root(),start,2,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                    area.RaiseEvent(new PointerEventArgs(PointerMovedEvent,area,pointer,Root(),end,3,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                    area.RaiseEvent(new PointerReleasedEventArgs(area,pointer,Root(),end,4,
                        new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                    Verify(dialog.previewPan.X>0 && dialog.previewPan.Y<0 && Unchanged(),"detail pan preserves encoded bytes");
                    Tool("适应窗口");
                    Verify(Fitted() && Unchanged(),"fit recenters without re-encoding");
                    for (int i=0;i<12;i++) Wheel(-1);
                    Verify(Scale(.25) && Unchanged(),"lower bound 0.25x");
                    Tool("适应窗口");
                    Verify(Fitted() && Unchanged(),"fit after zoom-out keeps custom dimensions and encoded bytes");
                }
                else if (scenario=="restore")
                {
                    Verify(input.GetPixel(24,19)==SKColors.Black && raw.GetPixel(24,19)==SKColors.Magenta,
                        "opaque mark hides distinctive source pixel");
                    Tool("裁剪");
                    dialog.saveCrop!.Select(new(6,7),new(70,42));
                    Tool("应用裁剪");
                    await Ready();
                    Verify(dialog.OutputSize()==(64,35),"crop applied before reset");
                    Tool("右转");
                    Tool("翻转");
                    dialog.PixelsWide.Value=29;
                    await Ready();
                    Wheel(1);
                    Tool("还原");
                    await Ready();
                    Expect("restore composited input","0123",false);
                }
                else
                {
                    (string Tool,string Order,bool Portrait)[] sequence=scenario switch
                    {
                        "turn"=>[("右转","3012",true),("右转","2301",false),("右转","1230",true),("右转","0123",false)],
                        "flip"=>[("翻转","1032",false),("翻转","0123",false)],
                        "turn-flip"=>[("右转","3012",true),("翻转","0321",true)],
                        _=>[("翻转","1032",false),("右转","2103",true)]
                    };
                    foreach (var step in sequence)
                    {
                        dialog.PixelsWide.Value=41;
                        Wheel(1);
                        Tool(step.Tool);
                        await Ready();
                        Expect(step.Tool,step.Order,step.Portrait);
                    }
                }
            }
            finally { dialog.Close(); }
        }
    }
}
