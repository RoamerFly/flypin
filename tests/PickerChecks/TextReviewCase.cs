#if CLASSIC_NATIVE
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
    internal async Task CheckTextReview(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || IsVisible || tray != null || canReactivate || registered.Count != 0 ||
            source != null || OcrWindow.pinReadFixture != null || OcrWindow.previewTransferFixture != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires isolated workbench and fresh review data");
        var cases = (Environment.GetEnvironmentVariable("FLYPIN_TEXT_REVIEW") ?? "edit,busy,rotation")
            .Split(',').SelectMany(id => id == "rotation" ? new[] { "left","right" } : new[] { id }).ToArray();
        if (cases.Except(["edit","busy","left","right"]).Any() || cases.Distinct().Count() != cases.Length)
            throw new ArgumentException("Unknown or repeated review case");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var fixtures = Environment.GetEnvironmentVariable("FLYPIN_TEXT_FIXTURES") ??
            Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ?? Path.Combine("tests","fixtures","ocr");
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        Show();
        try
        {
            await Wait(() => IsVisible && ClientSize.Width > 100,"workbench opened");
            var command = workbenchCommands["识别图片文字"];
            var opened = new List<Window>();
            using var observe = Window.WindowOpenedEvent.AddClassHandler<Window>((window,_) =>
            {
                if (window is OcrWindow or SaveWindow or OcrTableWindow) opened.Add(window);
            },RoutingStrategies.Direct | RoutingStrategies.Bubble);
            foreach (var id in cases)
            {
                var transfer = new ReviewSink();
                OcrWindow.previewTransferFixture = transfer.Adapter;
                int reads = 0;
                if (id == "busy")
                {
                    // Occupancy and replacement use a held result, independent
                    // of the component bundle. The other cases run real OCR.
                    OcrWindow.pinReadFixture = (_,_,_) => { reads++; return Task.FromResult("校对前的文字"); };
                    var sample = new SKBitmap(240,100,SKColorType.Bgra8888,SKAlphaType.Premul);
                    sample.Erase(SKColors.White);
                    SetSource(sample);
                }
                else
                {
                    OcrWindow.pinReadFixture = null;
                    using var upright = SKBitmap.Decode(Path.Combine(fixtures,"baseline.png"))
                        ?? throw new IOException("Missing baseline.png");
                    if (id == "edit") SetSource(upright.Copy());
                    else
                    {
                        var tilted = new SKBitmap(upright.Height,upright.Width,SKColorType.Bgra8888,SKAlphaType.Premul);
                        // The branch names refer to the button that corrects the tilt.
                        for (int y=0; y<upright.Height; y++)
                            for (int x=0; x<upright.Width; x++)
                                if (id == "left") tilted.SetPixel(upright.Height-1-y,x,upright.GetPixel(x,y));
                                else tilted.SetPixel(y,upright.Width-1-x,upright.GetPixel(x,y));
                        SetSource(tilted);
                    }
                }
                await pendingPreview.WaitAsync(token);
                var original = source ?? throw new IOException("Missing workbench snapshot");
                var pixels = original.Bytes;
                int originalTurn = rotation;
                opened.Clear();
                command.BringIntoView();
                await Wait(() => command.IsEffectivelyEnabled && command.IsEffectivelyVisible &&
                    command.Bounds.Width > 0,"workbench text command");
                command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(() => OwnedWindows.OfType<OcrWindow>().Any(w => w.IsVisible),id+" workbench review");
                var dialog = OwnedWindows.OfType<OcrWindow>().Single(w => w.IsVisible);
                try
                {
                    await dialog.Reading.WaitAsync(token);
                    dialog.UpdateLayout();
                    if (id == "edit")
                        Check(dialog.Name == "ocrResult" && dialog.IsDialog && dialog.Owner == this &&
                            settingsCaptures.Any(s => s.Dialog == dialog) && opened.SequenceEqual([dialog]) &&
                            !app.Windows.OfType<SaveWindow>().Any(w => w != this && w.IsVisible),
                            "F07-06 workbench opens a single modal text review directly, no image save window");
                    await dialog.ReviewTextCase(id,transfer,token);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
                await Wait(() => IsEnabled && !settingsCaptures.Any(s => s.Dialog == dialog),id+" release review");
                Check(opened.SequenceEqual([dialog]) && source == original && original.Bytes.SequenceEqual(pixels) &&
                    rotation == originalTurn && (id != "busy" || reads == 1),
                    (id is "left" or "right" ? "F07-07 " : id == "busy" ? "F07-05 " : "F07-06 ")+id+
                    " keeps workbench pixels and original orientation, no extra windows or recognition retry");
            }
        }
        finally
        {
            OcrWindow.pinReadFixture = null;
            OcrWindow.previewTransferFixture = null;
            Hide();
        }
    }

    internal sealed class ReviewSink
    {
        internal bool Locked, Replace;
        internal int Writes, Reads;
        internal string Content = "保留原内容";
        internal OcrTextTransfer Adapter => new(value =>
        {
            Writes++;
            if (Locked) throw new IOException("occupied");
            Content = value;
            return Task.CompletedTask;
        },() =>
        {
            Reads++;
            if (Replace) Content = "另一程序的新内容";
            return Task.FromResult<string?>(Content);
        });
        internal string? Paste()
        {
            // An independent text receiver, never a system clipboard consumer.
            var receiver = new TextBox { AcceptsReturn=true };
            receiver.SelectedText = Content;
            return receiver.Text;
        }
    }
}

internal sealed partial class OcrWindow
{
    internal async Task ReviewTextCase(string id,SaveWindow.ReviewSink sink,CancellationToken token)
    {
        static void Click(Button button)
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new IOException("Unavailable text command "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Send()
        {
            Click(copy);
            await InkUndoCase.Until(() => !copying,"copy completion",token);
        }
        if (id is "left" or "right")
        {
            var button = id == "left" ? left : rotate;
            int turn = id == "left" ? 3 : 1;
            if (rotation != 0 || retryOcr.IsVisible) throw new IOException("Initial rotation "+rotation+" "+Notice);
            var first = Reading;
            Click(button);
            await Reading.WaitAsync(token);
            Check(Reading != first && rotation == turn && Result == "FLYPIN 6789" && !editor.IsReadOnly &&
                !retryOcr.IsVisible && left.IsEnabled && rotate.IsEnabled && sink.Writes == 0,
                "F07-07 "+button.Content+" one click corrects tilted baseline using packaged OCR: "+Result+" / "+Notice);
            return;
        }
        if (id == "busy")
        {
            const string edited = "保留改字\n重试";
            editor.Text = edited;
            editor.SelectionStart = editor.SelectionEnd = 0;
            sink.Locked = true;
            Click(copy);
            Check(copying && editor.IsReadOnly && !copy.IsEnabled && !left.IsEnabled && !rotate.IsEnabled &&
                !exportText.IsEnabled && !Notice.StartsWith("已复制"),"F07-05 locked transfer freezes editing and stale success");
            await InkUndoCase.Until(() => !copying,"exhaust busy retries",token);
            bool Retained() => IsVisible && !editor.IsReadOnly && copy.IsEnabled && exportText.IsEnabled &&
                left.IsEnabled && rotate.IsEnabled && Result.ReplaceLineEndings("\n") == edited && Title == Notice;
            Check(Retained() && Notice.Contains("剪贴板正忙") && sink.Writes == 20 && sink.Reads == 0 &&
                sink.Content == "保留原内容","F07-05 sustained occupancy exhausts retries, preserves edits and prior content");
            sink.Locked = false;
            sink.Replace = true;
            await Send();
            Check(Retained() && Notice.Contains("剪贴板内容已变化") && sink.Writes == 21 && sink.Reads == 1 &&
                sink.Content == "另一程序的新内容","F07-05 replacement after write is not overwritten or reported as a success");
            sink.Replace = false;
            await Send();
            Check(Retained() && Notice == "已复制识别文字" && sink.Writes == 22 && sink.Reads == 2 &&
                sink.Paste()?.ReplaceLineEndings("\n") == edited,"F07-05 explicit retry transfers the retained draft");
            return;
        }

        var bar = this.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == "ocrBar");
        Check(Math.Abs(ClientSize.Width - 610)*RenderScaling<=1.001 &&
            Math.Abs(ClientSize.Height - 471)*RenderScaling<=1.001 && !Topmost && Title == "图片转文字 · 可编辑" && Notice == Title &&
            editor is { Name:"ocrText", IsReadOnly:false, AcceptsReturn:true, AcceptsTab:false } &&
            Result == "FLYPIN 6789" && sink.Writes == 0 && bar.Children.SequenceEqual([copy,exportText,left,rotate]) &&
            bar.Children.OfType<Button>().Select(b => b.Content as string)
                .SequenceEqual(["复制文字","导出文档…","左转 90° 重识","右转 90° 重识"]) &&
            bar.Children.Select(b => b.Width).SequenceEqual([104d,115d,126d,126d]) &&
            bar.Children.All(b => b.Height == 37 && b.Bounds.Y == copy.Bounds.Y && b.Bounds.Width > 0),
            "F07-06 610x471 editable workbench review and 1.0.1 footer, offline text "+Result+" / "+Notice+
            $" {ClientSize}, {Topmost}, {Title}, {editor.Name}, {sink.Writes}, "+
            string.Join(" ",bar.Children.OfType<Button>().Select(b=>$"{b.Content} {b.Width}x{b.Height} {b.Bounds}")));
        editor.Focus();
        editor.SelectionStart = Result.Length-1;
        editor.SelectionEnd = Result.Length;
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent,Text = "验" });
        Check(Result == "FLYPIN 678验","F07-06 routed input edits the recognized final character");
        editor.SelectionStart = Result.Length-1;
        editor.SelectionEnd = Result.Length;
        await Send();
        Check(sink.Writes == 1 && sink.Reads == 1 && sink.Paste() == "验" && IsVisible,
            "F07-08 workbench edited character pastes alone in isolated receiver");
        editor.SelectionStart = editor.SelectionEnd = 0;
        await Send();
        Check(sink.Writes == 2 && sink.Reads == 2 && sink.Paste() == "FLYPIN 678验" &&
            Title == "已复制识别文字" && !editor.IsReadOnly && IsVisible,
            "F07-06/08 clearing selection pastes full edited text and keeps review open");
        await Snap(this,"workbench-text-review");
    }
}
#endif
