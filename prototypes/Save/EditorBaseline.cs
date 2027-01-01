using Avalonia;
using Avalonia.Interactivity;
using SkiaSharp;
using System.Xml.Linq;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ReviewAnchor? editorAnchor;
    private bool savingBaseline;
    private Action<LegacyReview>? baselineAdded;
    private bool baselineStored;
    private byte[]? workbenchAfter;
    private DateTime? repeatedAt;
    private DateTime? baselineTime;
    private long reviewGeneration;
    private Task baselineWrites = Task.CompletedTask;
    private string storedNote = "";

    // Persist edits only when the active document is the user's saved slot.
    // Capture pixel references and metadata before yielding. A later capture
    // cannot substitute its pixels while a previous note update is queued.
    private Task SaveStoredEdits()
    {
        if (!baselineStored || !workbench || closed || savingBaseline || source == null ||
            loadingImage || suspended != null || CropLayer.IsVisible) return Task.CompletedTask;
        string note = workbenchNote?.Text ?? "";
        var current = BuildWorkbenchSeed(note);
        var previous = baselineWrites;
        var repeat = workbenchAfter;
        long generation = reviewGeneration;
        pendingArchives++;
        return baselineWrites = Commit();
        async Task Commit()
        {
            try
            {
                await previous;
                var (seed,_) = await current;
                await Task.Run(() => LegacyReview.SaveBaseline(seed,repeat,CancellationToken.None));
                if (generation == reviewGeneration) storedNote = note;
            }
            catch (Exception error)
            {
                if (!closed) Report("基准更改尚未保存。" + error.Message);
            }
            finally { FinishArchive(); }
        }
    }

    private void ResetWorkbenchReview()
    {
        reviewGeneration++;
        baselineStored = false;
        storedNote = "";
        workbenchAfter = null;
        repeatedAt = null;
        // Removing the saved slot keeps the current screenshot and its date.
        if (closed || !workbench) baselineTime = null;
        CloseComparison();
    }

    private async Task LoadReviewInWorkbench(LegacyReview item, CancellationToken stop)
    {
        if (savingBaseline || capturing || editingInk || pastingImage || loadingImage || savingImage || closed)
            throw new IOException("请先完成当前编辑。");
        long generation = reviewGeneration;
        var (seed,marks,after) = await Task.Run(item.WorkbenchData, stop);
        stop.ThrowIfCancellationRequested();
        using var image = await Task.Run(() => SKBitmap.Decode(seed.Baseline) ??
            throw new IOException("无法读取基准图片。"),stop);
        using var display = marks.Length == 0 ? null : await Task.Run(() => EditorInkRenderer.Render(image,marks),stop);
        stop.ThrowIfCancellationRequested();
        if (closed || generation != reviewGeneration || capturing || savingImage || editingInk)
            throw new IOException("工作台内容已变化，请重新选择截图。");
        ReviewAnchor? anchor = null;
        try { anchor = ReviewAnchor.Read(seed.Info,DesktopCapture.Displays(Screens,false).Areas); }
        catch (IOException) { } // A foreign monitor layout must not prevent opening the pixels.
        LoadSelection(display ?? image, display == null ? null : image, marks, null, anchor);
        if (workbenchNote != null) workbenchNote.Text = item.Note;
        baselineStored = item.Path == LegacyReview.BaselinePath;
        if (baselineStored) storedNote = item.Note;
        workbenchAfter = after;
        repeatedAt = (DateTime?)seed.Info.Element("Repeated");
        baselineTime = (DateTime?)seed.Info.Element("Captured") ?? baselineTime;
        ActivateEditor(false);
        Report(baselineStored ? "已打开本机保存的基准。" : "已打开截图。");
        if (after != null) await ShowComparison(seed.Baseline,after,marks,stop);
    }

    private async void OpenLastBaseline()
    {
        void Failed(string text)
        {
            if (closed) return;
            Report(text);
            // The welcome screen has no status row. Keep a missing or
            // damaged saved slot visible, just like the old Run dialog.
            if (workbench && source == null) ShowDesktopError(text);
        }
        try
        {
            await baselineWrites;
            if (closed) return;
            if (!File.Exists(LegacyReview.BaselinePath)) { Failed("还没有保存的基准。"); return; }
            await LoadReviewInWorkbench(LegacyReview.Inspect(LegacyReview.BaselinePath),CancellationToken.None);
        }
        catch (Exception error) { Failed("无法打开本机基准。" + error.Message); }
    }

    private async Task<(ReviewSeed Seed,PinMark[] Marks)> BuildWorkbenchSeed(string note)
    {
        if (source == null || suspended != null || CropLayer.IsVisible)
            throw new IOException("请先返回当前视图并完成裁剪。");
        // A crop must not silently store pixels outside its bounds. Preserve
        // layers only in the original coordinate system.
        bool editable = rawCrop == null && rotation == 0 && !flipX && !flipY;
        var marks = editable ? editorMarks.ToArray() : [];
        using var pixels = editable ? HoldPixels(uncropped ?? source) :
            CurrentPixels() ?? throw new IOException("无法读取当前视图。");
        PinWindow.CheckInkSize(marks);
        var info = new XElement("ReviewInfo", new XElement("Captured", baselineTime ?? DateTime.Now),
            new XElement("Note",note),new XElement("Marks",marks.Select(LegacyReview.WriteMark)));
        if (CurrentReviewAnchor() is { } anchor) info.AddFirst(anchor.Xml());
        if (repeatedAt != null) info.Add(new XElement("Repeated",repeatedAt));
        var bytes = await Task.Run(() => EditorInkRenderer.Png(pixels));
        return (new(info,bytes,new PixelSize(pixels.Width,pixels.Height)),marks);
    }

    private void RetakeOriginal() => RetakeWorkbench(true);
    private void RelocateRetake() => RetakeWorkbench(false);

    private async void RetakeWorkbench(bool samePlace)
    {
        if (closed || savingBaseline || capturing || editingInk || loadingImage || savingImage || source == null) return;
        savingBaseline = true;
        var previous = source;
        try
        {
            await baselineWrites;
            if (closed || source != previous) return;
            var (seed, marks) = await BuildWorkbenchSeed(workbenchNote?.Text ?? "");
            if (source != previous || closed || capturing) return;
            var anchor = samePlace ? CurrentReviewAnchor() ??
                ReviewAnchor.Read(seed.Info,DesktopCapture.Displays(Screens,false).Areas) : null;
            // Unlike History, the workbench has no “窗口复拍” command. Do not
            // send the user to a relink action that cannot use this binding.
            if (anchor is { NeedsWindow:true, ActiveWindow:null })
                _ = RetakePlacement.Create(seed.Size,anchor);
            if (anchor is { Backend:"window" })
                throw new IOException("该记录来自窗口共享，请使用“重新定位复拍”重新选择区域。");
            var shot = new ReviewCapture(seed,anchor) {
                Relocation = samePlace ? null : RetakePlacement.Create(seed.Size,CurrentReviewAnchor())
            };
            await Capture(review:shot);
            if (source != previous || closed) return;
            if (shot.Png == null) { Report("已取消复拍。"); return; }
            await ApplyWorkbenchRetake(previous,seed,marks,shot);
        }
        catch (ReviewAnchor.LayoutChangedException) when (samePlace)
        {
            if (!closed) Report("复拍失败。屏幕布局、缩放或截图来源已变化，请使用“重新定位复拍”。");
        }
        catch (OperationCanceledException) { if (!closed) Report("复拍已取消或超时。"); }
        catch (Exception error) { if (!closed) Report("复拍失败。" + error.Message); }
        finally { savingBaseline = false; }
    }

    private async void SaveEditorBaseline(object? sender, RoutedEventArgs args)
    {
        if (closed || savingBaseline || capturing || pinExport || editingInk || pastingImage ||
            loadingImage || savingImage || !IsEnabled || CaptureDialog != null) return;
        if (source == null) { Report("请先截图或打开图片。"); return; }
        if (CropLayer.IsVisible) { Report("请先完成或取消裁剪。"); return; }
        savingBaseline = true;
        try
        {
            var previous = source;
            await baselineWrites;
            if (closed || source != previous) return;
            var anchor = CurrentReviewAnchor();
            var note = workbenchNote != null ? workbenchNote.Text ?? string.Empty : await AskBaselineNote(anchor != null, suspended == null && editorMarks.Length > 0);
            if (closed || note == null) return;
            if (source != previous || loadingImage || capturing)
            {
                Report("当前图片已变化，请重新选择保存为基准。");
                return;
            }

            Report("正在保存对照基准…");
            pendingArchives++;
            try
            {
                if (!workbench)
                {
                    // The standalone export editor still creates a history copy.
                    // Its crop or redaction must not expose hidden source pixels.
                    using var view = CurrentPixels() ?? throw new IOException("无法读取当前视图。");
                    var taken = DateTime.Now;
                    var info = new XElement("ReviewInfo",new XElement("Captured",taken),
                        new XElement("Note",note),new XElement("Marks"));
                    if (anchor != null) info.AddFirst(anchor.Xml());
                    var entry = await Task.Run(() => LegacyReview.Store(Path.Combine(Portable.Data,"history"),
                        taken,info,EditorInkRenderer.Png(view),null,CancellationToken.None));
                    if (!closed) { Report("基准已保存到本机历史。"); baselineAdded?.Invoke(entry); }
                    return;
                }
                var (seed,marks) = await BuildWorkbenchSeed(note);
                if (closed || source != previous) return;
                byte[]? repeat = rawCrop == null && rotation == 0 && !flipX && !flipY ? workbenchAfter : null;
                if (repeat == null) seed.Info.Elements("Repeated").Remove();
                await Task.Run(() => LegacyReview.SaveBaseline(seed,repeat,CancellationToken.None));
                if (closed || source != previous) return;
                baselineStored = true;
                storedNote = note;
                baselineTime = (DateTime?)seed.Info.Element("Captured");
                Report("基准已保存在本机。下次启动可点击「打开上次基准」。");
            }
            finally { FinishArchive(); }
        }
        catch (Exception error) { if (!closed) Report("无法保存对照基准。" + error.Message); }
        finally { savingBaseline = false; }
    }
}
