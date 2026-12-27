using System.Globalization;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private const int PageSize = 8192;
    private readonly List<int> pageStarts = [0];
    private string pageContent = "";
    private int page;

    private static int PageEnd(string text, int start)
    {
        int limit = start + PageSize;
        int newline = text.LastIndexOf('\n', limit - 1, PageSize / 4);
        if (newline >= start) return newline + 1;
        // Without a nearby line break, keep emoji and combining marks together.
        int end = start;
        while (end < limit)
        {
            int next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (next > limit && end > start) break;
            end = next;
        }
        return end;
    }

    private void Display(string value)
    {
        bool follow = page == pageStarts.Count - 1;
        // An append can only reflow the final page. Rebuild after rollback or reset.
        if (!value.StartsWith(pageContent, StringComparison.Ordinal))
            pageStarts.RemoveRange(1, pageStarts.Count - 1);
        pageContent = value;
        while (value.Length - pageStarts[^1] > PageSize)
            pageStarts.Add(PageEnd(value, pageStarts[^1]));
        ShowPage(follow ? pageStarts.Count - 1 : Math.Min(page, pageStarts.Count - 1), follow);
    }

    private void ShowPage(int index, bool bottom)
    {
        page = index;
        int end = page + 1 < pageStarts.Count ? pageStarts[page + 1] : pageContent.Length;
        string text = pageContent[pageStarts[page]..end];
        if (Transcript.Text != text || bottom && Transcript.CaretIndex != text.Length)
        {
            Transcript.Text = text;
            Transcript.CaretIndex = bottom ? text.Length : 0;
        }
        PageBar.IsVisible = pageStarts.Count > 1;
        Earlier.IsEnabled = page > 0;
        Latest.IsEnabled = Later.IsEnabled = page + 1 < pageStarts.Count;
        PageNumber.Text = $"{page + 1} / {pageStarts.Count}";
    }

    private void PreviousPage(object? sender, RoutedEventArgs e) => ShowPage(Math.Max(0, page - 1), false);
    private void NextPage(object? sender, RoutedEventArgs e) => ShowPage(Math.Min(page + 1, pageStarts.Count - 1), false);
    private void LatestPage(object? sender, RoutedEventArgs e) => ShowPage(pageStarts.Count - 1, true);

    private async void CopyConversation(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = Clipboard ?? throw new IOException();
            await clipboard.SetTextAsync(pageContent);
            if (!closed) Status.Text = "已复制当前对话全文。";
        }
        catch (Exception) { if (!closed) Status.Text = "无法复制对话，请检查剪贴板。"; }
    }
}
