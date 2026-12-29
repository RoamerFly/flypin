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
    // 5aa87bb Workbench.cs Canvas.OnPaint draws each half of a draft
    // against its own frame. Inspect the visible pixels BEFORE button-up.
    internal async Task CheckWorkbenchPreview(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || !workbench || canReactivate ||
            IsVisible || source!=null || tray!=null || registered.Count!=0)
            throw new IOException("Detached workbench required");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = deadline.Token;
        const int width=320, height=180;
        using var original = new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
        original.Erase(new SKColor(214,238,219));
        using var latest = new SKBitmap(original.Info);
        latest.Erase(new SKColor(23,49,93));
        var mark = new PinMark(PinTool.Cover,0xff9a387b,3,[new(40,116),new(72,148)]);
        using var marked = RegionPicker.RenderSelection(original,[mark]);
        LoadSelection(marked,original,[mark],null,null);
        Show();
        try
        {
            await pendingPreview.WaitAsync(token);
            var (seed,marks) = await BuildWorkbenchSeed("");
            var shot = new ReviewCapture(seed,null);
            shot.Capture(latest,new PixelRect(0,0,1280,800),new PixelSize(1280,800),new PixelRect(150,80,width,height));
            await ApplyWorkbenchRetake(source!,seed,marks,shot);
            var split = comparisonView ?? throw new IOException("Comparison did not open");
            await InkUndoCase.Until(()=>split.Bounds.Width>100 && PreviewArea.GetPresentationSource()!=null,
                "Split not arranged",token);
            using var mouse = new ShapePointer(PreviewArea,BoardPosition);
            async Task<SKBitmap> Frame(string label)
            {
                await Snap(this,label);
                return SKBitmap.Decode(Path.Combine(Root,label+".png"));
            }
            SKColor Pixel(SKBitmap frame,int x,int y)
            {
                var p = PreviewArea.TranslatePoint(BoardPosition(new(x,y)),this)!.Value;
                return frame.GetPixel((int)p.X,(int)p.Y);
            }
            void Choose(PinTool tool) => boardButtons[tool].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task WaitDraft(string name) => await InkUndoCase.Until(
                ()=>split.Previewing && !paintQueued,name+" / "+Message.Text,token);

            using var start = await Frame("comparison-before-drag");
            var left = Pixel(start,67,47);
            var right = Pixel(start,247,47);
            var cover = Pixel(start,56,132);
            bool SameFrames(SKBitmap image) => left!=right && Pixel(image,67,47)==left &&
                Pixel(image,247,47)==right && Pixel(image,160,74)==Pixel(start,160,74);
            bool Untouched() => editorMarks is [{Tool:PinTool.Cover}] && editorMarks[0]==mark &&
                source!.GetPixel(56,132)==new SKColor(mark.Color) &&
                source.GetPixel(240,132)==original.GetPixel(240,132) &&
                comparisonView==split && workbenchAfter==shot.Png && board?.CanUndo==false;
            Choose(PinTool.Pen);
            mouse.Start(42,87,275,87);
            await WaitDraft("pen");
            using var pen = await Frame("comparison-pen-held");
            Check(SameFrames(pen) && Pixel(pen,67,87)!=Pixel(start,67,87) &&
                Pixel(pen,247,87)!=Pixel(start,247,87) && Untouched(),
                "F02-21 held pen crosses divider with both sources, orange highlight and committed layer intact");
            InkUndoCase.KeyPress(PreviewArea,Key.Escape);
            Check(!split.Previewing && drawingPointer==null && Untouched(),
                "F02-21 cancelled pen frees the draft before another gesture");

            Choose(PinTool.Select);
            mouse.Start(56,132,247,132);
            await WaitDraft("move");
            using var move = await Frame("comparison-move-held");
            Check(SameFrames(move) && Pixel(move,56,132)==left && Pixel(move,247,132)==cover &&
                Pixel(move,67,87)==Pixel(start,67,87) && Untouched(),
                "F02-21 tentative move restores left pixels and paints only the new position on the right");
            InkUndoCase.KeyPress(PreviewArea,Key.Escape);
            using var cancelled = await Frame("comparison-cancelled");
            Check(SameFrames(cancelled) && Pixel(cancelled,56,132)==cover &&
                Pixel(cancelled,247,132)==Pixel(start,247,132) && !split.Previewing && drawingPointer==null &&
                Untouched() && app.Windows.All(w=>!w.IsVisible || w==this),
                "F02-21 Esc restores both sides with no new layer, history entry or window");
        }
        finally { Hide(); }
    }
}
#endif
