using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;
using System.Text.Json;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckChatWorkflow(string directory, CancellationToken stop)
    {
        string previous = Portable.Data;
        string data = Directory.CreateDirectory(Path.Combine(directory, Guid.NewGuid().ToString("N"))).FullName;
        const string old = "先列出结果。", current = "使用简体中文。";
        File.WriteAllText(Path.Combine(data, "settings.xml"),
            $"<Preferences><ChatInstructions>{old}</ChatInstructions></Preferences>");
        try
        {
            Portable.Data = data;
            var chat = new QuestionWindow(this);
            chat.Show();
            try { await chat.CheckQueuedInstructions(old, current, stop); }
            finally { chat.Close(); }
            var next = new QuestionWindow(this);
            next.Show();
            try { next.CheckRememberedInstructions(current); }
            finally { next.Close(); }
            if (File.Exists(Path.Combine(data, "question-instructions.txt")) ||
                HistorySettings.LegacyValue(data, "ChatInstructions") != old || CaptureDialog != null)
                throw new IOException("Instruction cleanup changed the legacy profile or left a capture handler");
            return "manual legacy rules, queued screenshot instructions, single system message, reset, opt-in and forget";
        }
        finally { Portable.Data = previous; }
    }
}

public partial class QuestionWindow
{
    internal async Task CheckQueuedInstructions(string old, string current, CancellationToken stop)
    {
        if (instructions.Length != 0 || instructionsRemembered || connection != null)
            throw new IOException("Unconfirmed legacy instructions or connection");
        ClearImages();
        using var sample = new SKBitmap(32, 16);
        sample.Erase(SKColors.Teal);
        AttachSelection(sample);
        Draft.Text = "第一张";
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Rules);
        var modal = OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
        var body = (StackPanel)modal.Content!;
        var buttons = body.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        Click(buttons.Single(b => Equals(b.Content, "载入旧版要求")));
        if (body.Children.OfType<TextBox>().Single().Text != old || instructions.Length != 0)
            throw new IOException("Legacy rules not staged for review");
        Click(buttons.Single(b => Equals(b.Content, "应用")));
        while (configuring) await Task.Delay(15, stop);
        if (instructions != old || File.Exists(InstructionsFile) || pending.Count != 1 || Draft.Text != "第一张")
            throw new IOException("Session rules changed draft or leaked to disk");
        QueueDraft(null, new());
        ApplyInstructions(current, true);
        AttachSelection(sample);
        Draft.Text = "第二张";
        QueueDraft(null, new());
        if (queue.Count != 2 || !instructionsRemembered) throw new IOException("Missing queued turn");

        // Inspect the exact pre-transport message builder. Never connect to a service.
        int index = 0;
        foreach (var turn in queue)
        {
            string rule = index == 0 ? old : current;
            var user = ChatClient.User(turn.Prompt, turn.Images.Select(pair => pair.Data).ToArray());
            var request = BuildRequest(turn, user);
            var messages = JsonSerializer.SerializeToElement(request.Messages);
            if (messages.GetArrayLength() != 2 + 2 * index || messages[0].GetProperty("role").GetString() != "system" ||
                messages[0].GetProperty("content").GetString() != rule ||
                messages[1 + 2 * index].GetProperty("content")[1].GetProperty("type").GetString() != "image_url" ||
                request.Characters != turn.Cost + history.Sum(h => h.Cost) ||
                turn.Cost != turn.Prompt.Length + turn.Images.Single().Data.EncodedLength + rule.Length)
                throw new IOException("Queued instructions, image ordering or context budget changed");
            history.Add(new Exchange(user, new { role = "assistant", content = "好" }, turn.Cost - rule.Length + 1));
            index++;
        }
        Click(Reset);
        OwnedWindows.OfType<Window>().Single(w => w.Title == "新对话").Close(true);
        while (configuring) await Task.Delay(15, stop);
        if (instructions != current || queue.Count != 0 || history.Count != 0)
            throw new IOException("New conversation lost instructions or retained messages");
    }

    internal void CheckRememberedInstructions(string expected)
    {
        if (instructions != expected || !instructionsRemembered)
            throw new IOException("Remembered instructions not restored");
        ApplyInstructions("", false);
        if (instructions.Length != 0 || instructionsRemembered)
            throw new IOException("Forgotten instructions still active");
    }
}
