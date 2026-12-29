using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal async Task CheckCard(string file, string command, int? submenuCount = null, int? index = null)
    {
        await Task.Delay(100);
        var menu = ((Border)Content!).ContextMenu!;
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == command);
        if (submenuCount != null && item.Items.Count < submenuCount || index != null && selected != index ||
            !menu.Items.OfType<MenuItem>().Any(i => i.Header as string == "复制当前图像") ||
            !menu.Items.OfType<MenuItem>().Any(i => i.Header as string == "当前图像另存为…"))
            throw new IOException("Incomplete card actions or wrong selected file");
        var (png,_,size) = ExportSnapshot(PinOutput.View);
        using var pixels = SKBitmap.Decode(png);
        if (size.Width != pixels.Width || size.Height != pixels.Height || pixels.GetPixel(25,25).Alpha == 0)
            throw new IOException("Card export was empty or changed size");
        await File.WriteAllBytesAsync(file,png);
    }

    internal bool PlayingGif(bool? playing) => playing.HasValue ?
        animation != null && paused != playing.Value : animation == null && editInk?.IsVisible == true;
}

public partial class SaveWindow
{
    private async Task CheckCardsAndJoin(string folder)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var report = new StreamWriter(Path.Combine(folder,"classic-cards.txt")) { AutoFlush = true };
        void Check(bool condition, string text)
        {
            report.WriteLine((condition ? "PASS " : "FAIL ") + text);
            if (!condition) throw new IOException(text);
        }
        static void KeyPress(Window target,Key key) => target.RaiseEvent(
            new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,Key = key });
        string PathFor(string name) => Path.Combine(folder,name);
        string Make(string name,int width,int height,SKColor color)
        {
            using var pixels = new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(color);
            using var png = pixels.Encode(SKEncodedImageFormat.Png,100);
            File.WriteAllBytes(PathFor(name),png.ToArray());
            return PathFor(name);
        }
        ConfigureWorkbench();
        var text = new PinWindow("FlyPin 图文\n第一行 123",Report);
        AddPin(text);
        await text.CheckCard(PathFor("text.png"),"复制原文");
        Check(text.SnapshotSize.Width is >= 160 and <= 592 && text.SnapshotSize.Height >= 84, "text card, original text command, image export");
        using (var pixels = SKBitmap.Decode(PathFor("text.png")))
        {
            SKColor background = pixels.GetPixel(9,58);
            int Count(int top) => Enumerable.Range(top,22).Sum(y => Enumerable.Range(16,pixels.Width-32)
                .Count(x => pixels.GetPixel(x,y) != background));
            Check(Count(51)>20 && Count(75)>20,"multiline text both rows visible");
        }
        text.Close();
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_CARD_TEXT") == "1") return;
        var color = new PinWindow("#248A79A0",Report);
        AddPin(color);
        await color.CheckCard(PathFor("color.png"),"复制色值",7);
        Check(color.SnapshotSize == new PixelSize(346,288),"color card, seven value menu entries, image export");
        color.Close();
        string a = Make("宽.png",42,17,SKColors.Red), b = Make("高.png",19,35,SKColors.Blue);
        var file = new PinWindow([a,b,folder,PathFor("text.png"),PathFor("color.png"),PathFor("missing.txt"),a],Report,ExpandImages);
        AddPin(file);
        KeyPress(file,Key.End);
        await file.CheckCard(PathFor("page-2.png"),"文件操作",8,6);
        Check(file.SnapshotSize == new PixelSize(420,112),"seven-item card, last page size and file actions");
        KeyPress(file,Key.PageUp);
        await file.CheckCard(PathFor("page-1.png"),"文件操作",8,0);
        Check(file.SnapshotSize == new PixelSize(420,352),"page up selects first of six, missing file row and export");
        KeyPress(file,Key.PageDown);
        file.Close();
        RestoreLastPin();
        await pins.Single().CheckCard(PathFor("reopened.png"),"文件操作",8,6);
        Check(pins.Single().SnapshotSize.Height == 112,"page down and restored selection");
        pins.Single().Close();
        string animated = PathFor("two.gif"), broken = PathFor("broken.png");
        File.WriteAllBytes(broken,[1,2,3]);
        File.WriteAllBytes(animated,Convert.FromHexString("47494638396102000100800000FF000000FF00" +
            "21F904000A0000002C0000000002000100000202040A00" +
            "21F904000A0000002C00000000020001000002024C0A003B"));
        await PinBatch([a,animated,broken],3);
        Check(pins.Count == 2 && Message.Text?.Contains("broken.png") == true,"batch image and GIF, failed filename");
        var gif = pins[1];
        Check(gif.PlayingGif(true),"animated GIF starts playing");
        KeyPress(gif,Key.Space);
        File.Delete(animated);
        gif.Close();
        RestoreLastPin();
        gif = pins[1];
        Check(gif.PlayingGif(false),"paused GIF reopens without the source");
        KeyPress(gif,Key.F);
        Check(gif.PlayingGif(null),"freeze enables still-image annotation");
        foreach (var pin in pins.ToArray()) pin.Close();
        var big = new PinWindow.ReopenData(new byte[ClosedPinStore.MaxBytes+10],false,null,null,[1],null);
        Check(ClosedPinStore.Fits([big]) && !ClosedPinStore.Fits([big,big]),"single-image capacity exception only");
        using (var one = JoinOriginals([a],false)) Check(one.Width == 42 && one.Height == 17,"one image untouched");
        using (var across = JoinOriginals([a,b],true))
            Check(across.Width == 61 && across.Height == 35 && across.GetPixel(41,16) == SKColors.Red &&
                across.GetPixel(42,16) == SKColors.Blue && across.GetPixel(41,17) == SKColors.White,
                "horizontal, no gap, white padding");
        string edge = Make("limit.png",32000,1,SKColors.White);
        try { using var tooLarge = JoinOriginals([edge,b],true); throw new InvalidOperationException("Oversize image allowed"); }
        catch (IOException) { Check(true,"32000 px edge limit"); }
        var session = JoinSelection([a,b]);
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Desktop lifetime required");
        while (!desktop.Windows.Any(w => w.IsVisible && w.Title == "多图拼接")) await Task.Delay(20,limit.Token);
        var question = desktop.Windows.Single(w => w.IsVisible && w.Title == "多图拼接");
        question.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "是")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await session.WaitAsync(limit.Token);
        Check(source is { Width:42,Height:52 } && source.GetPixel(0,16) == SKColors.Red &&
            source.GetPixel(0,17) == SKColors.Blue && source.GetPixel(19,17) == SKColors.White && workbench,
            "vertical confirmation opens native-size workbench, white padding");
    }
}
