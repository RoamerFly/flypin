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
    internal async Task CheckRecognitionLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || tray!=null || IsVisible || canReactivate || registered.Count!=0 ||
            source!=null || questions!=null || LanguageService.Vision!=null ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached editor with a fresh isolated data directory required");
        string[] all=["grid","preview","options"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECOGNITION_LAYOUT")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unknown or repeated recognition layout case");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        if (routes.Contains("grid"))
        {
            var narrow=new TableResult([["项目","数量"],["样本","17"]],[]);
            var wide=new TableResult(Enumerable.Range(1,24).Select(row =>
                Enumerable.Range(1,11).Select(col=>$"{row}·{col}").ToArray()).ToArray(),[]);
            int turn=0;
            var window=new OcrTableWindow(narrow,(_,_)=>++turn==1 ? Task.FromResult(wide) :
                Task.FromException<TableResult>(new IOException("没有可用的新表格")));
            try { window.Show(); await window.CheckGridHeadings(limit.Token); }
            finally { window.Close(); }
        }
        if (routes.Contains("options"))
        {
            var dialog=new RecordingOptions(new RecordingAvailability(true,null,null,null,null,null),
                new PixelRect(0,0,240,128),Root,false,true,false,true,true,null,[]);
            try
            {
                dialog.Show();
                await InkUndoCase.Until(()=>dialog.IsVisible && dialog.Bounds.Height>300,"recording options",limit.Token);
                Button Command(string name)=>dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Name==name);
                var start=Command("start");
                var cancel=Command("cancel");
                Check(RecordingHeaderMatches(dialog,"录制选项",455,365) && Math.Abs(dialog.ClientSize.Height-406)<1.6 &&
                    start.IsEffectivelyVisible && start.TranslatePoint(default,dialog) is { Y:>346 and <350 } &&
                    cancel.IsEffectivelyVisible && cancel.TranslatePoint(default,dialog) is { Y:>346 and <350 },
                    "F09-05 recording banner adds 41px above the unchanged 455x365 client");
                await Snap(dialog,"options-banner");
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await InkUndoCase.Until(()=>!dialog.IsVisible,"dismiss options",limit.Token);
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }
        if (routes.Contains("preview"))
        {
            var chat=new QuestionWindow(this);
            try { chat.Show(); await chat.CheckLastCapture(limit.Token); }
            finally { chat.Close(); }
        }
    }
}

internal sealed partial class OcrTableWindow
{
    internal async Task CheckGridHeadings(CancellationToken token)
    {
        Task Until(Func<bool> state,string name)=>InkUndoCase.Until(state,name,token);
        await Until(()=>grid.Bounds.Height>0 && grid.IsVisible,"attached table");
        var viewport=grid.GetVisualAncestors().OfType<ScrollViewer>().First();
        var first=fields[new(0,0,1,1)];
        var second=fields[new(1,0,1,1)];
        Border Caption(int row,int col)=>grid.Children.OfType<Border>().Single(control=>
            Grid.GetRow(control)==row && Grid.GetColumn(control)==col);
        await Until(()=>viewport.Viewport.Width>450 && first.Bounds.Width>180 &&
            Math.Abs(first.Bounds.Width+second.Bounds.Width+52-viewport.Viewport.Width)<2,"narrow sheet fills viewport");
        Check(Caption(0,1).Child is TextBlock { Text:"列 1" } && Caption(0,2).Child is TextBlock { Text:"列 2" } &&
            Caption(2,0).Child is TextBlock { Text:"2" } && Math.Abs(Caption(2,0).Bounds.Width-52)<1.1 &&
            !explicitSelection && fields.Values.All(f=>!f.Classes.Contains("selectedCell")) &&
            TextFor(CopyArea(),"\n")=="项目\t数量\n样本\t17","F07-13 two numbered columns, row header and initial clear selection");
        await Snap(this,"table-headers");
        using var mouse=new Pointer(712,PointerType.Mouse,true);
        var point=second.TranslatePoint(new Point(8,8),this)!.Value;
        second.RaiseEvent(new PointerPressedEventArgs(second,mouse,this,point,1,
            new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
        second.RaiseEvent(new PointerReleasedEventArgs(second,mouse,this,point,2,
            new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
        Check(!first.Classes.Contains("selectedCell") && second.Classes.Contains("selectedCell") &&
            TextFor(CopyArea())=="数量","F07-16 visual selection excludes the row and column headers");
        var rotate=this.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ocrRight");
        rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Reading.WaitAsync(token);
        await Until(()=>viewport.Extent.Width>viewport.Viewport.Width+120 &&
            viewport.Extent.Height>viewport.Viewport.Height+140,"wide sheet has both scroll axes");
        viewport.Offset=new Vector(110,120);
        await Until(()=>rowNumbers.X>100 && columnNames.Y>110,"header follows both scroll offsets");
        UpdateLayout();
        Point At(Control c)=>c.TranslatePoint(default,viewport)!.Value;
        Check(Math.Abs(At(Caption(4,0)).X)<2 && Math.Abs(At(Caption(0,4)).Y)<2 &&
            Math.Abs(At(Caption(0,0)).X)<2 && Math.Abs(At(Caption(0,0)).Y)<2 &&
            fields.Values.All(f=>f.Bounds.Width>70) && !explicitSelection,
            "F07-13 horizontal and vertical scroll preserve column and row labels, minimum column width and corner");
        await Snap(this,"table-headers-scroll");
        rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Reading.WaitAsync(token);
        Check(fields.Count==0 && grid.Children.Count==0 && !selected.IsEffectivelyEnabled && !export.IsEffectivelyEnabled &&
            notice.Text=="没有可用的新表格","F07-07 failed rotation cannot export prior sheet");
    }
}

public partial class QuestionWindow
{
    internal async Task CheckLastCapture(CancellationToken token)
    {
        Task Until(Func<bool> state,string name)=>InkUndoCase.Until(state,name,token);
        await Until(()=>IsVisible && !configuring && Draft.Bounds.Width>200,"visible draft");
        if (connection!=null || queue.Count!=0 || running!=null) throw new IOException("Offline chat required");
        Draft.Text="未发文字";
        using var shot=new SKBitmap(220,116,SKColorType.Bgra8888,SKAlphaType.Premul);
        shot.Erase(SKColors.Teal);
        AttachSelection(shot);
        await Until(()=>CapturePreview.IsEffectivelyVisible && LastImage.Bounds.Width>50,"first screenshot caption");
        Check(queue.Count==1 && pending.Count==0 && LastImage.Source is Avalonia.Media.Imaging.Bitmap first &&
            first.PixelSize==new PixelSize(110,58) && !ReferenceEquals(first,queue.Peek().Images[0].Preview) &&
            CaptureCaption.Text=="截图 1 · 220 × 116" && !RemovePasted.IsVisible && !DraftPictures.IsVisible &&
            Draft.Text=="未发文字","F08-10 bottom thumbnail is independent of the queued turn and draft");
        await Snap(this,"ask-last-shot");
        Skip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>OwnedWindows.Any(w=>w.IsVisible && w.Title=="移除首条"),"confirm skip");
        var dialog=OwnedWindows.Single(w=>w.IsVisible && w.Title=="移除首条");
        dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="移除")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>queue.Count==0 && !configuring,"turn released");
        Check(LastImage.Source!=null && CapturePreview.IsVisible && connection==null && running==null,
            "F08-12 releasing the queue item does not release its bottom thumbnail");
        await Snap(this,"ask-released-shot");
        using var second=new SKBitmap(128,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        second.Erase(SKColors.Coral);
        AttachSelection(second);
        Check(CaptureCaption.Text=="截图 2 · 128 × 80","F08-12 last-shot number advances across skipped turns");
        if (!Attach(shot,pasted:true)) throw new IOException("Cannot stage a synthetic pasted image");
        var draft=pending.Single();
        AttachSelection(second);
        Check(queue.Count==2 && pending.Single()==draft && Draft.Text=="未发文字" && DraftPictures.IsVisible &&
            RemovePasted.IsVisible && RemovePasted.IsEnabled && LastImage.Source==null && !CapturePreview.IsVisible,
            "F08-15 pasted draft wins the preview slot over a new screenshot");
        RemovePasted.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(LastImage.Source==null && !CapturePreview.IsVisible && pending.Count==0,
            "F08-15 removing draft does not resurface a previous capture");
        ClearConversation();
        AttachSelection(second);
        Check(CaptureCaption.Text=="截图 1 · 128 × 80" && queue.Count==1 && running==null,
            "F08-23 new conversation resets the screenshot number without sending");
        ClearConversation();
        Check(LastImage.Source==null && !CapturePreview.IsVisible && string.IsNullOrEmpty(CaptureCaption.Text),
            "F08-23 new conversation clears the bottom thumbnail and caption");
    }
}
#endif
