using Avalonia;
using Avalonia.Controls;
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

    internal async Task CheckPortalAttachments()
    {
        const string text = "继续截图，保留草稿";
        Draft.Text = text;
        for (int step = 0; step < 4; step++)
        {
            bool received = false;
            await CollectScreenshot(size =>
            {
                received = true;
                return step == 2 ? null : new PixelRect(3,4,30,16);
            });
            if (!IsVisible || selecting || Draft.Text != text || received != (step >= 2) ||
                pending.Count != (step == 3 ? 2 : 1))
                throw new IOException($"Question recovery failed at portal step {step}");
            if (step == 1 && Status.Text?.Contains("未完成") != true)
                throw new IOException("Invalid portal response was silently accepted");
        }
        var uri = pending[1].Data.Tiles.Single();
        using var image = SKBitmap.Decode(Convert.FromBase64String(uri.Split(',')[1]));
        if (image.Width != 30 || image.Height != 16)
            throw new IOException("Pending image does not match portal selection");
        Console.WriteLine("PASS Wayland question decline, invalid URI, cancelled selection and retry 30x16");
    }

    private async Task CheckQueue()
    {
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_QUEUE_PORT"), out var port) || port == 0)
            throw new IOException("Missing private queue test endpoint");
        connection = ChatConnection.Create($"http://127.0.0.1:{port}/questions", "fixture", "");
        Draft.Text = "问一";
        var result = SubmitAsync();
        Draft.Text = "问二";
        AddCurrent(null, new RoutedEventArgs());
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = "问三";
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = "独立草稿";
        await result.WaitAsync(TimeSpan.FromSeconds(12));
        if (messages.Count != 2 || queue.Count != 2 || queue.Peek().Text != "问二" ||
            !Skip.IsVisible || Draft.Text != "独立草稿" || Status.Text?.Contains("503") != true)
            throw new IOException("Queue did not preserve its failed head");
        await SubmitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        if (queue.Count != 0 || messages.Count != 6 || Skip.IsVisible || Draft.Text != "独立草稿" ||
            !transcript.Contains("答四")) throw new IOException("Queue did not drain exactly once");
        connection = null;
        messages.Clear();
        Transcript.Text = transcript = "";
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

        await CheckQueue();
        QueueDraft(null, new RoutedEventArgs());
        Draft.Text = text;
        AddCurrent(null, new RoutedEventArgs());
        AddCurrent(null, new RoutedEventArgs());
        foreach (bool confirm in new[] { false, true })
        {
            StartOver(null, new RoutedEventArgs());
            await Task.Delay(250);
            var dialog = OwnedWindows.Single(w => w.IsVisible);
            if (dialog.Title != "新对话") throw new IOException("Missing reset confirmation");
            dialog.Close(confirm);
            await Task.Delay(180);
            if (configuring || queue.Count != (confirm ? 0 : 1) || (confirm ? !string.IsNullOrEmpty(Draft.Text) || pending.Count != 0 :
                Draft.Text != text || pending.Count != 2))
                throw new IOException("Unexpected reset result");
        }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyQuestionPortal()
    {
        AskImage(null, new RoutedEventArgs());
        var window = questions ?? throw new IOException("No chat");
        try
        {
            await Task.Delay(300);
            await window.CheckPortalAttachments();
        }
        finally { window.Close(); }
    }

    internal async Task VerifyQuestions(string output)
    {
        InstallTray();
        var first = tray;
        InstallTray();
        if (first == null || first != tray || !first.IsVisible || first.Icon == null ||
            TrayIcon.GetIcons(Application.Current!)?.Single() != first ||
            first.Menu?.Items.Count(i => i is not NativeMenuItemSeparator) != 6)
            throw new IOException($"Tray registration failed. Visible={first?.IsVisible}, icon={first?.Icon != null}, items={first?.Menu?.Items.Count}, attached={TrayIcon.GetIcons(Application.Current!)?.Count}");
        int snapshots = 0;
        CaptureDialog = () => snapshots++;
        try
        {
            DispatchTray(() => snapshots += 10);
            DispatchTray(() => ActivateEditor(true), true);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            if (snapshots != 1) throw new IOException("Unexpected modal capture routing");
        }
        finally { CaptureDialog = null; }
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
        File.WriteAllText(Path.Combine(output,"questions.txt"), "PASS two attachments, model cancel, draft, reset cancel and confirm, eight strip layouts, PASS tray registration and modal capture routing");
    }
}
