using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    // Never retain the original turn, which also owns the screenshot attachments.
    private (string Question, string Text)? interruptedReply;

    private void ClearInterruptedReply()
    {
        interruptedReply = null;
        InterruptedReply.IsVisible = false;
        if (Transcript.ForgetExcerpt()) ShowPage(page,true);
    }

    private async void ShowInterruptedReply(object? sender, RoutedEventArgs e)
    {
        if (closed || selecting || configuring || running != null || interruptedReply is not { } snapshot) return;
        configuring = true;
        try
        {
            var title = new TextBlock { Text = snapshot.Question, FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis };
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "这是上一次中断时收到的片段。仅本窗口保留，不会随重试或追问发送。" };
            var body = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
            SaveWindow.ConfigureEditor(body);
            var previous = new Button { Content = "上一页" };
            var next = new Button { Content = "下一页" };
            var number = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var navigation = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal,
                Children = { previous, number, next } };
            var copy = new Button { Content = "复制全部片段" };
            var clear = new Button { Content = "清除片段" };
            var close = new Button { Content = "关闭", IsCancel = true };
            var actions = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right, Children = { clear, copy, close } };
            var panel = new Grid { Margin = new(18), RowSpacing = 10, RowDefinitions = new("Auto,Auto,*,Auto,Auto") };
            foreach (var control in new Control[] { title, note, body, navigation, actions })
            {
                Grid.SetRow(control, panel.Children.Count);
                panel.Children.Add(control);
            }
            var dialog = new Window { Title = "截图问答 · 未完成回答", Content = panel,
                Width = 550, Height = 430, MinWidth = 390, MinHeight = 325,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };

            // Display long fragments with the same Unicode-safe boundaries as the chat.
            var offsets = new List<int> { 0 };
            while (snapshot.Text.Length - offsets[^1] > PageSize)
                offsets.Add(PageEnd(snapshot.Text, offsets[^1]));
            int current = 0;
            void ShowFragment(int index)
            {
                current = index;
                previous.IsEnabled = index > 0;
                next.IsEnabled = index + 1 < offsets.Count;
                number.Text = $"{index + 1} / {offsets.Count}";
                int end = next.IsEnabled ? offsets[index + 1] : snapshot.Text.Length;
                body.Text = snapshot.Text[offsets[index]..end];
                body.CaretIndex = 0;
            }
            navigation.IsVisible = offsets.Count > 1;
            previous.Click += (_, _) => ShowFragment(current - 1);
            next.Click += (_, _) => ShowFragment(current + 1);
            ShowFragment(0);
            copy.Click += async (_, _) =>
            {
                try
                {
                    var clipboard = dialog.Clipboard ?? throw new IOException();
                    await clipboard.SetTextAsync(snapshot.Text);
                    note.Text = "已复制未完成的回答片段。";
                }
                catch (Exception) { note.Text = "复制失败，请选中文字后手动复制。"; }
            };
            clear.Click += (_, _) => { ClearInterruptedReply(); dialog.Close(); };
            close.Click += (_, _) => dialog.Close();
            if (editor != null) await editor.ShowSettingsDialog(dialog, this);
            else await dialog.ShowDialog(this);
        }
        catch (Exception) { if (!closed) Status.Text = "无法打开未完成回答，请稍后重试。"; }
        finally { configuring = false; if (!closed) FocusDraft(); }
    }
}
