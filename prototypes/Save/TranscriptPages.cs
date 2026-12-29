using System.Globalization;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private const int PageSize = 8192;
    // Earlier pages are immutable. Keep the last committed page as the
    // rollback point for a streaming answer, including a cancelled answer.
    private readonly List<string> pages = [""];
    private int committedPages = 1;
    private string committedTail = "";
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

    private void ResetTranscript()
    {
        Transcript.Reset();
        pages.Clear();
        pages.Add(committedTail = "");
        committedPages = 1;
        ShowPage(0, true);
    }

    private void DisplayTurn(string turn, bool commit = false)
    {
        Transcript.Update(turn, commit);
        bool follow = page == pages.Count - 1;
        pages.RemoveRange(committedPages - 1, pages.Count - committedPages + 1);
        string text = committedTail + turn;
        int start = 0;
        while (text.Length - start > PageSize)
        {
            int end = PageEnd(text, start);
            pages.Add(text[start..end]);
            start = end;
        }
        pages.Add(text[start..]);
        if (commit)
        {
            committedPages = pages.Count;
            committedTail = pages[^1];
        }
        ShowPage(follow ? pages.Count - 1 : Math.Min(page, pages.Count - 1), follow);
    }

    private void ShowPage(int index, bool bottom)
    {
        page = index;
        string text = pages[page];
        long start = 0;
        for (int i = 0; i < page; i++) start += pages[i].Length;
        Transcript.ShowText(text, start, bottom, page==pages.Count-1);
        Latest.IsVisible = text.Length > 0 || Transcript.HasFailure;
        PageBar.IsVisible = pages.Count > 1;
        Earlier.IsEnabled = page > 0;
        Later.IsEnabled = page + 1 < pages.Count;
        PageNumber.Text = $"{page + 1} / {pages.Count}";
    }

    private void PreviousPage(object? sender, RoutedEventArgs e) => ShowPage(Math.Max(0, page - 1), false);
    private void NextPage(object? sender, RoutedEventArgs e) => ShowPage(Math.Min(page + 1, pages.Count - 1), false);
    private void LatestPage(object? sender, RoutedEventArgs e)
    {
        Transcript.FollowLatest();
        ShowPage(pages.Count - 1, true);
    }

    private async void CopyConversation(object? sender, RoutedEventArgs e)
    {
        try
        {
            var clipboard = Clipboard ?? throw new IOException();
            await clipboard.SetTextAsync(string.Concat(pages));
            if (!closed) Status.Text = "已复制当前对话全文。";
        }
        catch (Exception) { if (!closed) Status.Text = "无法复制对话，请检查剪贴板。"; }
    }
}
