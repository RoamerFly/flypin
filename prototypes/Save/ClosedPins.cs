using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private Layout? reopenLayout;
    internal Action? RememberClosed;
    internal sealed record ReopenData(byte[]? Pixels, bool Gif, string? Text, string[]? Files,
        byte[] Placement, byte[]? Ink)
    {
        internal long Bytes => (Pixels?.LongLength ?? 0) + (Text?.Length ?? 0)*2L +
            (Files?.Sum(path => 2L*path.Length) ?? 0) + Placement.Length + (Ink?.Length ?? 0);
    }

    private ReopenData SnapshotForReopen(Avalonia.PixelPoint position)
    {
        var layout = CurrentLayout(position) with { GroupHidden = false };
        // A transformed text/color card also has a rendered bitmap. The text
        // remains its sole source, with the transform stored in the layout.
        return new(animation?.Bytes ?? (bitmap != null && original == null ? Png(source:true) : null),animation != null,original,paths,
            JsonSerializer.SerializeToUtf8Bytes(layout),
            marks.Length == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(new InkData(marks,inkHidden)));
    }

    internal ReopenData? CloseRecord() => exiting || IsLive || waitingForLive || RememberClosed == null
        ? null : SnapshotForReopen(Position);

    internal static PinWindow Reopen(ReopenData saved,Action<string> report,Func<string[],Task> expand)
    {
        PinWindow pin;
        if (saved.Text != null) pin = new PinWindow(saved.Text,report);
        else if (saved.Files != null) pin = new PinWindow(saved.Files,report,expand);
        else if (saved.Gif)
        {
            var frames = GifFrames.Open(saved.Pixels!) ?? throw new IOException("无法恢复动图。");
            try { pin = new PinWindow(frames.Decode(0),report,frames:frames); }
            catch { frames.Dispose(); throw; }
        }
        else
        {
            using var input = new MemoryStream(saved.Pixels!,false);
            pin = new PinWindow(new Bitmap(input),report);
        }
        try
        {
            pin.reopenLayout = JsonSerializer.Deserialize<Layout>(saved.Placement);
            if (saved.Ink != null && JsonSerializer.Deserialize<InkData>(saved.Ink) is { } ink)
                pin.PaintInk(ink.Marks,ink.Hidden);
            return pin;
        }
        catch { pin.ExitSession(false); throw; }
    }
}

public partial class SaveWindow
{
    private readonly List<PinWindow.ReopenData> closedPins = [];

    private void RememberClosedPins(IEnumerable<PinWindow> targets)
    {
        if (closed || batchingCloses) return;
        RememberClosedRecords(targets.Select(pin => (pin.CloseRecord(), pin.IsTemporary)));
    }

    private void RememberClosedRecords(IEnumerable<(PinWindow.ReopenData? Record, bool Temporary)> records)
    {
        var next = closedPins.ToList();
        var temporary = sessionOnly.ToHashSet();
        foreach (var (record, transient) in records)
        {
            if (record == null) continue;
            if (!ClosedPinStore.Fits([record]))
            {
                Report("这张贴图超过最近关闭记录限制，未加入恢复队列。");
                continue;
            }
            PinWindow.ValidateReopenData(record);
            next.Add(record);
            if (transient || !pinSession.RestoreSession) temporary.Add(record);
            while (!ClosedPinStore.Fits(next))
            {
                temporary.Remove(next[0]);
                next.RemoveAt(0);
            }
        }
        // Publish once, before any of the source windows can delete its saved copy.
        CommitClosedPins(next, temporary);
    }

    private void RestoreLastPin()
    {
        if (closedPins.Count == 0) { Report("没有可恢复的最近关闭贴图。"); return; }
        try
        {
            var last = closedPins[^1];
            var pin = PinWindow.Reopen(last, Report, ExpandImages);
            bool temporary = sessionOnly.Contains(last);
            if (temporary) pin.MakeTemporary();
            AddPin(pin);
            try
            {
                if (pinSession.RestoreSession && !temporary && !pin.HasStoredCopy)
                    throw new IOException("无法写入贴图自动副本。");
                CommitClosedPins(closedPins.Take(closedPins.Count - 1).ToList(), sessionOnly.ToHashSet());
            }
            catch
            {
                pin.CancelReopen();
                throw;
            }
        }
        catch (Exception error) { Report("恢复贴图失败，已保留最近关闭记录。" + error.Message); }
    }

    private async void CloseAllPins()
    {
        if (pins.Count == 0) return;
        var targets = pins.ToArray();
        try
        {
            if (AskOnClose)
            {
                var confirm = new Window { Title = "关闭全部贴图", Width = 340, SizeToContent = SizeToContent.Height,
                    CanResize = false,WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
                var accept = new Button { Content = "全部关闭" };
                cancel.Click += (_,_) => confirm.Close(false);
                accept.Click += (_,_) => confirm.Close(true);
                confirm.Content = new StackPanel { Margin = new(20), Spacing = 16, Children = {
                    new TextBlock { Text = $"关闭全部 {targets.Length} 张贴图？" },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { cancel,accept } }
                }};
                if (!await ShowSettingsDialog(confirm, this) || closed) return;
            }
            targets = targets.Where(pins.Contains).ToArray();
            RememberClosedPins(targets);
            batchingCloses = true;
            try
            {
                foreach (var pin in targets)
                    if (pins.Contains(pin)) pin.CloseApproved();
            }
            finally { batchingCloses = false; }
        }
        catch (Exception error) { Report("关闭贴图失败。" + error.Message); }
    }
}
