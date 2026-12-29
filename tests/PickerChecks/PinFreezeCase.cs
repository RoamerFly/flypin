#if CLASSIC_NATIVE
using Avalonia.Automation;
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
    internal async Task CheckPinFreeze(IClassicDesktopStyleApplicationLifetime app)
    {
        if ((Environment.GetEnvironmentVariable("FLYPIN_PIN_FREEZE")??"restore")!="restore")
            throw new ArgumentException("Unknown GIF restoration case");
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || closedPins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires fresh isolated pin profile");
        pinSession=new PinSessionSettings(false,false);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,limit.Token);

        // A pair of solid 128 x 80 frames gives the restored pin room to draw.
        // GIF LZW uses a clear code before each literal so codes stay 3 bits.
        string path=Path.Combine(Root,"restore-frames.gif");
        using (var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
        {
            output.Write(Convert.FromHexString("47494638396180005000800000FF000000FF00"));
            void Frame(string delay,string quartet)
            {
                output.Write(Convert.FromHexString("21F90400"+delay+"00002C00000000800050000002"));
                byte[] four=Convert.FromHexString(quartet);
                for (int y=0;y<80;y++)
                {
                    output.WriteByte(96);
                    for (int i=0;i<32;i++) output.Write(four);
                }
                output.Write([1,5,0]);
            }
            Frame("0A00","044110");  // red
            Frame("D007","0CC330");  // green
            output.WriteByte(0x3B);
        }
        try
        {
            var opened=await PinWindow.LoadPicture(path,Report,()=>closed) ?? throw new IOException("No GIF");
            AddPin(opened);
            await Wait(()=>opened.MediaSecondFrame,"second GIF frame");
            opened.TransformPress(Key.Space);
            opened.TransformPress(Key.Escape);
            await Wait(()=>pins.Count==0 && closedPins.Count==1,"GIF did not reach the closed queue");
            File.Delete(path);
            ReopenByKey();
            var restored=pins.Single();
            await Wait(()=>restored.IsVisible && app.Windows.Contains(restored) && restored.MediaStillPaused,
                "reopen did not keep the selected paused frame");
            using var frame=SKBitmap.Decode(restored.Png());
            Check(!File.Exists(path) && closedPins.Count==0 && restored!=opened && frame is { Width:128,Height:80 } &&
                frame.GetPixel(64,40)==SKColors.Lime && frame.GetPixel(4,4)==SKColors.Lime,
                "F04-33 Esc, remove the only source, Ctrl+3 restores green second frame rather than red first frame");
            await restored.FinishFrozenAnnotation(limit.Token);
        }
        finally
        {
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        }
    }
}

internal sealed partial class PinWindow
{
    internal async Task FinishFrozenAnnotation(CancellationToken token)
    {
        TransformPress(Key.F);
        TransformPress(Key.Space);
        await InkUndoCase.Until(()=>Editing && PictureBounds().Width>0 && palette?.Child!=null,"frozen editor",token);
        TransformPress(Key.D6);
        using (var input=new InkEditInput((Grid)preview!.Parent!,OnPin))
            input.Drag(30,20,88,58);
        var done=palette!.Child!.GetVisualDescendants().OfType<Button>()
            .Single(b=>AutomationProperties.GetName(b)=="完成   空格");
        done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        byte[] result=Png();
        using var marked=SKBitmap.Decode(result);
        using var source=SKBitmap.Decode(Png(source:true));
        Check(!Editing && !palette.IsOpen && animation==null && marks is [{Tool:PinTool.Cover}] &&
            source.GetPixel(64,40)==SKColors.Lime && marked.GetPixel(4,4)==SKColors.Lime &&
            marked.GetPixel(64,40)!=SKColors.Lime && marked.GetPixel(64,40)==new SKColor(marks[0].Color),
            "F04-33 freeze restored frame, drag solid cover and finish: marked pixels and source layer remain distinct");
        File.WriteAllBytes(Path.Combine(Root,"frozen-marked.png"),result);
    }
}
#endif
