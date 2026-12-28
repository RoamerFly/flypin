using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Send routed input to the real preview and validate the generated PNG in
    // memory. Do not call the crop model's Select method or write a user file.
    internal async Task CheckSaveCrop(IClassicDesktopStyleApplicationLifetime app)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var only=Environment.GetEnvironmentVariable("FLYPIN_CROP_CASES")?.Split(',');
        foreach (string scenario in new[] { "zoom","pan","flip","rotate","combined","large" })
        {
            if (only!=null && !only.Contains(scenario)) continue;
            int width=scenario=="large" ? 5003 : 173;
            int height=scenario=="large" ? 125 : 117;
            static SKColor Pixel(int x,int y) => new((byte)x,(byte)y,(byte)(x>>8),255);
            using var input=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using (var canvas=new SKCanvas(input)) canvas.Clear(SKColors.Black);
            input.Pixels=Enumerable.Range(0,width*height).Select(i=>Pixel(i%width,i/width)).ToArray();
            var dialog=new SaveWindow { pinExport=true, ShowInTaskbar=false };
            dialog.ConfigureImageSave();
            dialog.LoadSelection(input,null,[],null,null);
            dialog.Format.SelectedIndex=0;
            using var pointer=new Pointer(512,PointerType.Mouse,true);
            void Verify(bool ok,string reason) => Check(ok,"F03-10 "+scenario+" "+reason);
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Tool(string name)=>Click(dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string==name));
            async Task Ready()
            {
                await dialog.pendingPreview.WaitAsync(timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(dialog.UpdateLayout,DispatcherPriority.Background);
                if (dialog.preview==null || dialog.encoded==null || !dialog.Save.IsEnabled)
                    throw new IOException(scenario+" no encoded image: "+dialog.Message.Text);
            }
            SaveCropOverlay Open()
            {
                Click(dialog.Crop);
                dialog.UpdateLayout();
                return dialog.saveCrop ?? throw new IOException(scenario+" crop did not open");
            }
            Visual Root() => dialog.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing preview root");
            Point Project(double x,double y)
            {
                // Calculate pointer positions in the Image's local coordinates,
                // using the visible bitmap aspect even if export aspect differs.
                var image=dialog.Preview;
                var view=dialog.preview!.PixelSize;
                double unit=Math.Min(image.Bounds.Width/view.Width,image.Bounds.Height/view.Height);
                var point=new Point(image.Bounds.Width/2+(x/dialog.OriginalWidth-.5)*view.Width*unit,
                    image.Bounds.Height/2+(y/dialog.OriginalHeight-.5)*view.Height*unit);
                return image.TranslatePoint(point,Root()) ?? throw new IOException("Missing preview image");
            }
            void Wheel(Control target,int dy) => target.RaiseEvent(new PointerWheelEventArgs(
                target,pointer,Root(),Project(dialog.OriginalWidth/2d,dialog.OriginalHeight/2d),1,new(),0,new Vector(0,dy)));
            void Drag(Control target,Point a,Point b,bool release=true)
            {
                target.RaiseEvent(new PointerPressedEventArgs(target,pointer,Root(),a,2,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                if (a!=b) target.RaiseEvent(new PointerEventArgs(PointerMovedEvent,target,pointer,Root(),b,3,
                    new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                if (release) target.RaiseEvent(new PointerReleasedEventArgs(target,pointer,Root(),b,4,
                    new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
            }
            void Expect(PixelRect box,string label)
            {
                var selected=dialog.saveCrop?.Selection;
                Verify(selected==box && dialog.CropLayer.IsVisible && !dialog.Save.IsEnabled &&
                    dialog.Crop.Content as string=="应用裁剪",$"{label} ({selected}, expected {box})");
            }
            void Draw(PixelRect box)
            {
                Drag(dialog.saveCrop!,Project(box.Right,box.Bottom),Project(box.X,box.Y));
                Expect(box,"reversed pointer selection on exact pixel edges");
            }
            SKColor Oriented(int x,int y) => scenario switch
            {
                "flip" => Pixel(width-1-x,y),
                "rotate" => Pixel(y,height-1-x),
                "combined" => Pixel(width-1-y,height-1-x),
                _ => Pixel(x,y)
            };
            async Task Confirm(PixelRect box)
            {
                Click(dialog.Crop);
                await Ready();
                using var png=SKBitmap.Decode(dialog.encoded!) ?? throw new IOException("Missing in-memory PNG");
                Verify(dialog.saveCrop==null && !dialog.CropLayer.IsVisible && dialog.Crop.Content as string=="裁剪" &&
                    dialog.previewZoom==null && dialog.previewPan==default && dialog.OutputSize()==(box.Width,box.Height) &&
                    png.Width==box.Width && png.Height==box.Height,"apply resets zoom, size and encoded dimensions");
                for (int y=0;y<png.Height;y++)
                for (int x=0;x<png.Width;x++)
                    if (png.GetPixel(x,y)!=Oriented(box.X+x,box.Y+y))
                        throw new IOException($"F03-10 {scenario} wrong source pixel at ({x},{y}) in {box}: "+
                            $"{png.GetPixel(x,y)} expected {Oriented(box.X+x,box.Y+y)}");
                Verify(true,$"all {box.Width*box.Height} PNG pixels match independently mapped source");
            }
            try
            {
                dialog.Show();
                if (scenario is "flip" or "combined") Tool("翻转");
                if (scenario is "rotate" or "combined") Tool("右转");
                if (scenario=="zoom")
                {
                    dialog.Locked.IsChecked=false;
                    dialog.PixelsWide.Value=61;
                    dialog.PixelsHigh.Value=31;
                }
                await Ready();
                if (!app.Windows.Contains(dialog)) throw new IOException("No save window");
                if (scenario=="pan")
                {
                    Wheel(dialog.PreviewArea,1);
                    var center=Project(width/2d,height/2d);
                    Drag(dialog.PreviewArea,center,center+new Vector(17,0));
                    Verify(dialog.previewPan.X>0 && dialog.previewZoom>dialog.FitScale(),"preview is enlarged and panned");
                }
                var crop=Open();
                if (scenario=="zoom")
                {
                    var bytes=dialog.encoded;
                    if (Environment.GetEnvironmentVariable("FLYPIN_CROP_FROM")=="escape")
                        Drag(crop,Project(23,14),Project(110,78));
                    else
                    {
                        Wheel(crop,-1);
                        Drag(crop,Project(-2,-1),Project(width+2,height+1));
                        Expect(new(0,0,width,height),"crop clamps outside the image while zoomed out");
                        var retry=new PixelRect(23,14,87,64);
                        Drag(crop,Project(23.93,14.2),Project(110.8,78.6));
                        Expect(retry,"fractional drag uses source pixel floor, not resized export");
                        var tap=Project(42,40);
                        Drag(crop,tap,tap);
                        Expect(retry,"a click without movement retains the existing selection");
                        Drag(crop,Project(16,15),Project(130,80),false);
                        pointer.Capture(null);
                        Expect(retry,"interrupted re-selection restores last committed rectangle");
                        Wheel(crop,1);
                        Expect(retry,"wheel preserves source rectangle");
                    }
                    Drag(crop,Project(30,27),Project(104,70),false);
                    if (pointer.Captured!=crop) throw new IOException("No active drag for Escape");
                    crop.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
                    Verify(dialog.IsVisible && dialog.saveCrop==null && pointer.Captured==null &&
                        dialog.Save.IsEnabled && dialog.encoded==bytes && dialog.OutputSize()==(61,31) &&
                        dialog.source!.Width==width && dialog.source.Height==height,
                        $"Escape during drag cancels only crop (visible={dialog.IsVisible}, overlay={dialog.saveCrop!=null}, "+
                        $"capture={pointer.Captured?.GetType().Name??"none"}, save={dialog.Save.IsEnabled}, bytes={dialog.encoded==bytes}, "+
                        $"output={dialog.OutputSize()}, source={dialog.source?.Width}x{dialog.source?.Height})");
                    crop=Open();
                }
                if (scenario=="large")
                    Verify(dialog.preview!.PixelSize.Width==4096 && dialog.OriginalWidth==5003,"downsampled preview uses source resolution");
                var keep=scenario switch
                {
                    "pan"=>new PixelRect(36,24,102,64),
                    "flip"=>new PixelRect(0,11,128,106),
                    "rotate"=>new PixelRect(116,172,1,1),
                    "combined"=>new PixelRect(11,13,106,154),
                    "large"=>new PixelRect(width-21,height-15,21,15),
                    _=>new PixelRect(4,7,169,110)
                };
                Draw(keep);
                await Confirm(keep);
                if (scenario=="combined")
                {
                    Open();
                    var next=new PixelRect(7,8,99,112);
                    Draw(next);
                    await Confirm(new PixelRect(keep.X+next.X,keep.Y+next.Y,next.Width,next.Height));
                }
            }
            finally { dialog.Close(); }
        }
    }
}
