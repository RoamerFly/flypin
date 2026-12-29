using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Reuse the picker's drawing model. The workbench holds a clean image and
    // document-coordinate marks; an unfinished stroke is only a visual overlay.
    private RegionInk? board;
    private PinMark[]? appliedMarks;
    private PinTool activeTool = PinTool.Select;
    private bool boardToolChosen;
    private readonly Dictionary<PinTool,Button> boardButtons = [];
    private Image? gesture;
    private BoardEraser? eraseOverlay;
    private BoardShapeGuide? shapeOverlay;
    private Bitmap? gestureBitmap;
    private TextBox? boardText;
    private MarkPoint textOrigin;
    private Window? boardPrompt;
    private bool paintQueued;
    private IPointer? drawingPointer;

    private RegionInk? ActiveBoard()
    {
        if (closed || !workbench || source == null || editingInk || loadingImage || savingImage || savingBaseline ||
            suspended != null || CropLayer.IsVisible || rawCrop != null || rotation != 0 || flipX || flipY) return null;
        if (board == null || appliedMarks != editorMarks)
        {
            board = new RegionInk(new PixelSize(source.Width,source.Height));
            board.Load(editorMarks);
            appliedMarks = editorMarks;
            board.Tool = activeTool;
        }
        return board;
    }

    private void ResetBoard()
    {
        if (boardText != null) CloseBoardText(false);
        board = null; appliedMarks = null;
        drawingPointer?.Capture(null);
        drawingPointer = null;
        ClearGesture();
    }

    private void ClearGesture()
    {
        comparisonView?.EndDraft();
        if (eraseOverlay != null) { PreviewArea.Children.Remove(eraseOverlay); eraseOverlay = null; }
        if (shapeOverlay != null) { PreviewArea.Children.Remove(shapeOverlay); shapeOverlay = null; }
        if (gesture != null) { PreviewArea.Children.Remove(gesture); gesture = null; }
        gestureBitmap?.Dispose(); gestureBitmap = null;
    }

    private double BoardScale => source == null || preview == null ? 1 :
        (previewZoom ?? FitScale()) / RenderScaling * preview.PixelSize.Width / source.Width;

    private Point BoardPosition(MarkPoint point)
    {
        double scale = BoardScale;
        return new Point(PreviewArea.Bounds.Width/2+(point.X-source!.Width/2d)*scale,
            PreviewArea.Bounds.Height/2+(point.Y-source.Height/2d)*scale)+previewPan;
    }

    // Erasing is a tentative operation. Draw its cursor and hit outlines on
    // the existing view, never another copy of the image with covers removed.
    private sealed class BoardEraser(SaveWindow owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (owner.board?.Erasing is not { } sweep || owner.source == null) return;
            var bounds = new Rect(owner.BoardPosition(new(0,0)),
                owner.BoardPosition(new(owner.source.Width,owner.source.Height)));
            using var clip = context.PushClip(bounds);
            sweep.Draw(context,owner.BoardPosition,owner.BoardPosition(new((float)sweep.Cursor.X,(float)sweep.Cursor.Y)));
        }
    }

    private sealed class BoardShapeGuide(SaveWindow owner) : Control
    {
        public override void Render(DrawingContext dc)
        {
            if (owner.board is not { } model || owner.source == null) return;
            using var clip = dc.PushClip(new Rect(owner.BoardPosition(new(0,0)),
                owner.BoardPosition(new(owner.source.Width,owner.source.Height))));
            if (model.ShapeGuide is { } guide)
                RegionInk.DrawGuide(dc,guide,owner.BoardPosition,2/owner.RenderScaling);
            else if (model.Selected>=0 && model.Preview[model.Selected].HasNodes)
                RegionInk.DrawHandles(dc,model.Preview[model.Selected].Points.Select(owner.BoardPosition).ToArray(),
                    1/owner.RenderScaling);
        }
    }

    private void DrawGesture()
    {
        bool drawingGuide=board is { Active:true, Tool:PinTool.Box or PinTool.Ellipse or PinTool.Arrow or PinTool.Mosaic
            or PinTool.Cover or PinTool.Polyline or PinTool.Curve };
        if (drawingGuide || board is { Selected:>=0 } current && current.Preview[current.Selected].HasNodes)
        {
            if (shapeOverlay == null)
            {
                shapeOverlay = new BoardShapeGuide(this) { IsHitTestVisible = false, ZIndex=1 };
                PreviewArea.Children.Add(shapeOverlay);
            }
            shapeOverlay.InvalidateVisual();
            if (drawingGuide || board?.Active!=true) return;
        }
        if (board?.Erasing != null)
        {
            if (eraseOverlay == null)
            {
                eraseOverlay = new BoardEraser(this) { IsHitTestVisible = false };
                PreviewArea.Children.Add(eraseOverlay);
            }
            eraseOverlay.InvalidateVisual();
            return;
        }
        if (paintQueued) return;
        paintQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            paintQueued = false;
            if (closed || board == null || source == null || !board.Active || board.Erasing != null ||
                board.ShapeGuide != null) return;
            try
            {
                if (comparisonView is { } split)
                {
                    split.ShowDraft(uncropped ?? source,board.Preview);
                    return;
                }
                using var pixels = RegionPicker.RenderSelection(uncropped ?? source, board.Preview);
                if (gesture == null)
                {
                    gesture = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false,
                        RenderTransformOrigin = Preview.RenderTransformOrigin, RenderTransform = previewTransform };
                    PreviewArea.Children.Add(gesture);
                }
                var previous = gestureBitmap;
                gesture.Source = gestureBitmap = CopyPreview(pixels);
                previous?.Dispose();
            }
            catch (Exception error) { board.Cancel(); ClearGesture(); Report(error.Message); }
        }, DispatcherPriority.Render);
    }

    private async void CommitBoard(bool changed) => await CommitBoardEdits(changed);

    private async Task CommitBoardEdits(bool changed)
    {
        ClearGesture();
        if (board is { Selected:>=0 } selection && selection.Marks[selection.Selected].HasNodes) DrawGesture();
        RefreshBoardButtons();
        if (!changed || board == null || editingInk || closed || source == null) return;
        var model = board;
        bool changedExclusions = workbenchAfter != null && !editorMarks.Where(m => m.Tool == PinTool.Ignore)
            .SequenceEqual(model.Marks.Where(m => m.Tool == PinTool.Ignore));
        var previousMessage = Message.Text;
        editingInk = true;
        try
        {
            await ApplyEditorInk(model.Marks);
            if (board != model) return;
            appliedMarks = editorMarks;
            if (baselineStored) await SaveStoredEdits();
            if (board == model && workbenchAfter is { } after)
            {
                if (comparisonView != null)
                {
                    var (seed,marks) = await BuildWorkbenchSeed(workbenchNote?.Text ?? "");
                    if (board == model && workbenchAfter == after && comparisonView != null)
                        await ShowComparison(seed.Baseline,after,marks,CancellationToken.None,refresh:true,
                            reportExclusions:changedExclusions);
                }
                else if (changedExclusions) await UpdateIgnoredDifferences(model,after);
            }
            if (board == model && string.IsNullOrEmpty(Message.Text) && !string.IsNullOrEmpty(previousMessage))
                Report(previousMessage);
        }
        catch (Exception error)
        {
            if (board == model) board = null;
            if (!closed) Report("无法修改标注。" + error.Message);
        }
        finally { editingInk = false; RefreshBoardButtons(); }
    }

    // Recompute only after an exclusion is added, moved, removed or undone.
    // Keep the canvas editable instead of replacing it with the split viewer.
    private async Task UpdateIgnoredDifferences(RegionInk model,byte[] after)
    {
        var active = source;
        var repeated = repeatedAt;
        bool Current() => !closed && board == model && source == active && workbenchAfter == after;
        try
        {
            var (seed,marks) = await BuildWorkbenchSeed(workbenchNote?.Text ?? "");
            if (!Current()) return;
            var count = await Task.Run(() => new ReviewDiff(seed.Baseline,after,marks,repeated,CancellationToken.None)
                .Regions([],CancellationToken.None).Length);
            if (Current()) Report(count == 0 ? "未检出显著差异。" : $"复拍图有 {count} 处变化。");
        }
        catch (Exception error) { if (Current()) Report("无法重新比较。" + error.Message); }
    }

    private MarkPoint? ToSource(Point p, bool clamp)
    {
        if (source == null || preview == null) return null;
        double scale = (previewZoom ?? FitScale()) / RenderScaling;
        if (scale <= 0 || !double.IsFinite(scale)) return null;
        var offset = p - new Point(PreviewArea.Bounds.Width/2, PreviewArea.Bounds.Height/2) - previewPan;
        double x = (offset.X / scale / preview.PixelSize.Width + .5) * source.Width;
        double y = (offset.Y / scale / preview.PixelSize.Height + .5) * source.Height;
        if (!clamp && (x<0 || y<0 || x>source.Width || y>source.Height)) return null;
        if (board?.Erasing != null) return new MarkPoint((float)x,(float)y);
        if (board?.Tool is PinTool.Box or PinTool.Ellipse or PinTool.Arrow or PinTool.Mosaic or PinTool.Cover
            or PinTool.Polyline or PinTool.Curve or PinTool.Select or PinTool.Number or PinTool.Text or PinTool.Watermark)
            return new MarkPoint(Math.Clamp((int)x,0,source.Width-1),Math.Clamp((int)y,0,source.Height-1));
        return new MarkPoint((float)Math.Clamp(x,0,source.Width),(float)Math.Clamp(y,0,source.Height));
    }

    private void SelectBoardTool(PinTool tool)
    {
        if (boardText != null) CloseBoardText(true);
        if (board?.Active == true) board.Cancel();
        ClearGesture();
        activeTool = tool;
        if (board != null)
        {
            if (board.Selected >= 0) board.SelectMark(-1);
            board.Tool = tool;
        }
        IndicateBoardTool(tool);
        RefreshBoardButtons();
        PreviewArea.Cursor = tool == PinTool.Select ? Cursor.Default : new Cursor(StandardCursorType.Cross);
        Report(tool switch
        {
            PinTool.Select => "单击选择标注，拖动可移动；选中折线后可拖动节点。",
            PinTool.Polyline or PinTool.Curve => "单击添加节点，双击、右键或 Enter 完成，Esc 取消。",
            PinTool.Text => "点击图像输入文字",
            PinTool.Number => "单击添加序号",
            PinTool.Ignore => "拖动框选要忽略的动态区域",
            PinTool.Erase => "单击擦除标注，拖动可擦除多项，按 Esc 取消本次擦除。",
            PinTool.Spotlight => "拖动框选需要保留亮度的区域。",
            PinTool.Watermark => "单击图像以放置半透明文字水印。",
            PinTool.Magnify => "拖动绘制放大框，默认将框中心放大两倍。",
            _ => "拖动绘制" + boardButtons[tool].Content
        });
        PreviewArea.Focus();
    }

    private async void ClearBoardMarks()
    {
        if (ActiveBoard() is not { } ink) return;
        if (ink.Active || ink.DrawingPath) CancelBoardStroke(ink);
        if (!ink.Clear()) return;
        await CommitBoardEdits(true);
        if (!closed && board == ink && editorMarks.Length == 0)
            Report("标注已清空，按 Ctrl+Z 可恢复。");
    }

    private async void OpenBoardText(MarkPoint point, Point position, string? existing = null)
    {
        if (boardText!=null || board==null) return;
        if (existing!=null) { EditBoardStyle(); return; }
        var model=board;
        textOrigin=point;
        var field=boardText=new TextBox();
        try
        {
            var dialog=boardPrompt=AnnotationPrompt(field,model.Tool==PinTool.Watermark);
            bool accepted=await ShowCapturableDialog<bool>(dialog,this);
            if (boardText==field) CloseBoardText(accepted && !closed && board==model);
        }
        catch (Exception error)
        {
            if (boardText==field) CloseBoardText(false);
            if (!closed) Report(error.Message);
        }
    }

    private void CloseBoardText(bool accept)
    {
        if (boardText is not { } field) return;
        var dialog=boardPrompt;
        boardText=null;
        boardPrompt=null;
        if (dialog?.IsVisible==true) dialog.Close(false);
        if (!closed && IsVisible) PreviewArea.Focus();
        if (!accept || board==null || string.IsNullOrWhiteSpace(field.Text)) return;
        bool ok=board.AddText(textOrigin,field.Text);
        if (!ok) Report("文字过长或无法放置。");
        CommitBoard(ok);
    }

    private void BoardDown(object? sender, PointerPressedEventArgs e)
    {
        if (!boardToolChosen || drawingPointer != null) return;
        var pos = e.GetPosition(PreviewArea);
        if (boardText != null) return;
        if (ActiveBoard() is not { } ink || ToSource(pos,false) is not { } p) return;
        var state = e.GetCurrentPoint(PreviewArea).Properties;
        if (state.IsRightButtonPressed && ink.DrawingPath)
        {
            CommitBoard(ink.FinishPath()); e.Handled = true; return;
        }
        if (!state.IsLeftButtonPressed) return;
        PreviewArea.Focus();
        if (ink.IsPathTool)
        {
            ink.AddNode(p);
            if (e.ClickCount >= 2) CommitBoard(ink.FinishPath());
            else { ink.PreviewNode(p); DrawGesture(); }
        }
        else if (ink.Tool is PinTool.Text or PinTool.Watermark) OpenBoardText(p,pos);
        else
        {
            if (!ink.Begin(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt), e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                BoardScale, pixelEndpoints:true)) { ClearGesture(); RefreshBoardButtons(); return; }
            if (e.ClickCount == 2 && ink.Selected >= 0 && ink.Marks[ink.Selected].Label is { } label &&
                ink.Marks[ink.Selected].Tool is PinTool.Text or PinTool.Watermark)
            {
                ink.Cancel();
                OpenBoardText(p,pos,label.Text);
            }
            else
            {
                drawingPointer = e.Pointer;
                drawingPointer.Capture(PreviewArea);
                if (ink.Erasing != null) DrawGesture();
            }
        }
        e.Handled = true;
    }

    private void BoardMove(object? sender, PointerEventArgs e)
    {
        if (board == null || !board.Active || ToSource(e.GetPosition(PreviewArea),true) is not { } p) return;
        if (board.DrawingPath) board.PreviewNode(p);
        else if (drawingPointer != e.Pointer || !board.Move(p,e.KeyModifiers.HasFlag(KeyModifiers.Shift))) return;
        DrawGesture();
        e.Handled = true;
    }

    private void BoardUp(object? sender, PointerReleasedEventArgs e)
    {
        if (drawingPointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        var pos = ToSource(e.GetPosition(PreviewArea),true);
        drawingPointer = null;
        e.Pointer.Capture(null);
        if (board != null && pos is MarkPoint point) CommitBoard(board.End(point,e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
        else ClearGesture();
        e.Handled = true;
    }

    private void CancelBoardStroke(RegionInk model)
    {
        var pointer = drawingPointer;
        drawingPointer = null;
        model.Cancel();
        if (model.Selected >= 0) model.SelectMark(-1);
        pointer?.Capture(null);
        ClearGesture();
        RefreshBoardButtons();
    }

    private void BoardKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || boardText != null || workbenchNote?.IsKeyboardFocusWithin == true ||
            comparisonPanel?.IsKeyboardFocusWithin == true || ActiveBoard() is not { } ink) return;
        var mods = e.KeyModifiers;
        if (OperatingSystem.IsMacOS() && mods.HasFlag(KeyModifiers.Meta))
            mods = (mods & ~KeyModifiers.Meta) | KeyModifiers.Control;
        if (ink.DrawingPath && (mods == KeyModifiers.Control && e.Key == Key.Z ||
            mods == KeyModifiers.None && e.Key == Key.Back))
        {
            ink.PopNode();
            if (ink.DrawingPath) DrawGesture(); else ClearGesture();
            e.Handled = true;
            return;
        }
        if ((ink.Active || ink.DrawingPath) &&
            (mods == KeyModifiers.Control && e.Key is Key.Z or Key.Y ||
             mods == (KeyModifiers.Control|KeyModifiers.Shift) && e.Key == Key.Z))
            CancelBoardStroke(ink);
        switch ((mods,e.Key))
        {
            case (KeyModifiers.Control,Key.Z): CommitBoard(ink.Undo()); break;
            case (KeyModifiers.Control,Key.Y): CommitBoard(ink.Redo()); break;
            case (KeyModifiers.Control | KeyModifiers.Shift,Key.Z): ClearBoardMarks(); break;
            case (KeyModifiers.None,Key.Delete or Key.Back): CommitBoard(ink.Delete()); break;
            case (KeyModifiers.None,Key.Enter) when ink.DrawingPath: CommitBoard(ink.FinishPath()); break;
            case (KeyModifiers.None,Key.Escape):
                if (ink.Active || ink.DrawingPath || ink.Selected >= 0) CancelBoardStroke(ink);
                else SelectBoardTool(PinTool.Select);
                break;
            case (KeyModifiers.None,Key.Left) when ink.Selected>=0: CommitBoard(ink.Nudge(-1,0)); break;
            case (KeyModifiers.None,Key.Right) when ink.Selected>=0: CommitBoard(ink.Nudge(1,0)); break;
            case (KeyModifiers.None,Key.Up) when ink.Selected>=0: CommitBoard(ink.Nudge(0,-1)); break;
            case (KeyModifiers.None,Key.Down) when ink.Selected>=0: CommitBoard(ink.Nudge(0,1)); break;
            default: return;
        }
        e.Handled = true;
    }

    private void BindBoard(WrapPanel tools)
    {
        PreviewArea.Focusable = true;
        PreviewArea.AddHandler(PointerPressedEvent,BoardDown,RoutingStrategies.Tunnel);
        PreviewArea.AddHandler(PointerMovedEvent,BoardMove,RoutingStrategies.Tunnel);
        PreviewArea.AddHandler(PointerReleasedEvent,BoardUp,RoutingStrategies.Tunnel);
        PreviewArea.PointerCaptureLost += (_,e) =>
        {
            if (drawingPointer != e.Pointer) return;
            drawingPointer = null; board?.Cancel(); ClearGesture(); RefreshBoardButtons();
        };
        Deactivated += (_,_) =>
        {
            if (drawingPointer?.Captured == PreviewArea) drawingPointer.Capture(null);
        };
        AddHandler(KeyDownEvent,BoardKey,RoutingStrategies.Tunnel);
        Button Add(string name, Action action)
        {
            var b = WorkbenchButton(name,action);
            b.Margin = new Thickness(2);
            b.Padding = new Thickness(12,0);
            b.FontSize = 12;
            b.Height = 30;
            b.Focusable = false;
            tools.Children.Add(b);
            return b;
        }
        foreach (var (name,tool) in new[] {
            ("选择",PinTool.Select), ("箭头",PinTool.Arrow), ("折线",PinTool.Polyline), ("曲线",PinTool.Curve),
            ("矩形",PinTool.Box), ("文字",PinTool.Text), ("椭圆",PinTool.Ellipse), ("画笔",PinTool.Pen),
            ("序号",PinTool.Number), ("高亮",PinTool.HighlightBox), ("马赛克",PinTool.Mosaic), ("实色遮挡",PinTool.Cover),
            ("忽略差异区域",PinTool.Ignore), ("橡皮擦",PinTool.Erase), ("聚光灯",PinTool.Spotlight),
            ("水印",PinTool.Watermark), ("局部放大",PinTool.Magnify) })
            boardButtons.Add(tool,Add(name,()=>SelectBoardTool(tool)));
        void Command(string name,Action click) => boardCommands.Add(name,Add(name,click));
        Command("编辑样式", EditBoardStyle);
        Command("删除选中",()=>CommitBoard(ActiveBoard()?.Delete()==true));
        Command("撤销标注",()=>CommitBoard(ActiveBoard()?.Undo()==true));
        Command("重做",()=>CommitBoard(ActiveBoard()?.Redo()==true));
        Command("清空标注",ClearBoardMarks);
    }
}
