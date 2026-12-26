using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    internal async Task CheckDialogs()
    {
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
        File.WriteAllText(Path.Combine(output,"questions.txt"), "PASS two attachments, model cancel, draft, reset cancel and confirm");
    }
}
