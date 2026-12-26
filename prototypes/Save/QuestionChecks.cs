using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private static void CheckTiles(bool vertical, int length)
    {
        const int width = 32;
        using var image = vertical ? new SKBitmap(width,length) : new SKBitmap(length,width);
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint())
        {
            for (int i = 0; i < length; i++)
            {
                paint.Color = new SKColor((byte)(i % 251), (byte)(i / 251), 137);
                if (vertical) canvas.DrawRect(0,i,width,1,paint);
                else canvas.DrawRect(i,0,1,width,paint);
            }
        }
        var photo = ChatImage.Encode(image);
        int span = Math.Min(length, 2048 + 7 * 1952);
        if (photo.Vertical != vertical || photo.Tiles.Count > 8) throw new IOException("Incorrect strip layout");
        int next = 0;
        foreach (string url in photo.Tiles)
        {
            using var tile = SKBitmap.Decode(Convert.FromBase64String(url.Split(',')[1]));
            int size = vertical ? tile.Height : tile.Width;
            if (size != Math.Min(2048,span-next)) throw new IOException("Incorrect tile size");
            if (span == length)
                for (int i = 0; i < size; i++)
                {
                    var pixel = vertical ? tile.GetPixel(7,i) : tile.GetPixel(i,7);
                    var expected = vertical ? image.GetPixel(7,next+i) : image.GetPixel(next+i,7);
                    if (pixel != expected) throw new IOException("Incorrect tile ordering");
                }
            next += size - 96;
        }
        if (next+96 != span) throw new IOException("Incomplete strip");
    }

    internal async Task CheckDialogs()
    {
        foreach (bool vertical in new[] { true, false })
            foreach (int length in new[] { 2048, 2049, 4317, 20000 }) CheckTiles(vertical,length);
        const string text = "第一张图\n第二张图";
        if (pending.Count != 1) throw new IOException("Original image missing");
        Draft.Text = text;
        AddCurrent(null, new RoutedEventArgs());
        Configure(null, new RoutedEventArgs());
        await Task.Delay(250);
        var setup = OwnedWindows.Single(w => w.IsVisible);
        if (setup.Title != "问答模型连接") throw new IOException("Missing model connection dialog");
        setup.Close();
        await Task.Delay(180);
        if (configuring || connection != null || Draft.Text != text || pending.Count != 2)
            throw new IOException("Dialog cancellation changed draft or connection");

        foreach (bool confirm in new[] { false, true })
        {
            StartOver(null, new RoutedEventArgs());
            await Task.Delay(250);
            var dialog = OwnedWindows.Single(w => w.IsVisible);
            if (dialog.Title != "新对话") throw new IOException("Missing reset confirmation");
            dialog.Close(confirm);
            await Task.Delay(180);
            if (configuring || (confirm ? !string.IsNullOrEmpty(Draft.Text) || pending.Count != 0 :
                Draft.Text != text || pending.Count != 2))
                throw new IOException("Unexpected reset result");
        }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyQuestions(string output)
    {
        var original = source;
        var name = Stem.Text;
        AskImage(null, new RoutedEventArgs());
        var window = questions ?? throw new IOException("No chat");
        try
        {
            await Task.Delay(350);
            AskImage(null, new RoutedEventArgs());
            if (questions != window || !window.IsVisible) throw new IOException("Lost chat");
            await window.CheckDialogs();
        }
        finally { window.Close(); }
        if (questions != null || source != original || Stem.Text != name)
            throw new IOException("Question changed image editor");
        File.WriteAllText(Path.Combine(output,"questions.txt"), "PASS two attachments, model cancel, draft, reset cancel and confirm, eight strip layouts");
    }
}
