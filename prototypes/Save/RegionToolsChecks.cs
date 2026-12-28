#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Globalization;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static void CheckClippedLens(Bitmap frame)
    {
        var picker = new RegionPicker(frame,_=>{}) { ink = new RegionInk(frame.PixelSize) };
        var box = new PixelRect(42,18,108,124);
        picker.ink.Load([
            new PinMark(PinTool.Magnify,0xff000000,2,[new(8,5),new(156,149)]) { Factor=3 },
            new PinMark(PinTool.Cover,0xff000000,1,[new(86,68),new(100,84)])
        ]);
        try
        {
            using var result = new MemoryStream();
            picker.RenderInk(box,picker.ink.Marks).Save(result,new PngBitmapEncoderOptions());
            using var pixels = SKBitmap.Decode(result.ToArray());
            Check(pixels.Width==108 && pixels.Height==124 && pixels.Pixels.All(p=>p!=SKColors.Red) &&
                pixels.GetPixel(48,55)==SKColors.Black,"F02-16 live 3x pixel preview after all lens edges were cropped");
        }
        finally { picker.ReleasePreview(); }
    }

    internal static RegionInk CheckToolMenu()
    {
        using var frame = new RenderTargetBitmap(new(320,200),new Vector(96,96));
        var picker = new RegionPicker(frame,_=>throw new IOException("Tool choice completed capture"))
        {
            recalled = new(0,0,320,200), regionAction = _=>{}
        };
        var menu = picker.InkChoices().OfType<MenuItem>().ToArray();
        Check(string.Join("/",menu.Select(m=>m.Header)) ==
            "调整选区/选择标注/编辑选中样式/矩形/椭圆/箭头/折线/曲线/画笔/文字/序号/高亮/马赛克/实色遮挡/聚光灯/水印/局部放大/橡皮擦/重做/清空标注" &&
            menu[0].IsChecked && !menu[2].IsEnabled,"F02-02 original complete menu order and disabled style");
        picker.ChooseAction(RegionAction.Pen);
        bool drawing = picker.inkMode && picker.ink!.Tool == PinTool.Pen;
        picker.ChooseAction(RegionAction.Pen);
        Check(drawing && !picker.inkMode && picker.recalled != null,"F02-02 repeat direct tool returns to selection");
        menu[11].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var ink = picker.ink!;
        Check(ink.Tool == PinTool.HighlightBox && ink.Begin(new(16,12)) && ink.End(new(120,92)) &&
            ink.Marks.Single().StrokeArgb == 0x5e55ff7f,"F02-11 menu creates a rectangle, default alpha 94");
        Check(picker.HandleInkKey(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape }) &&
            !picker.inkMode && picker.recalled != null && ink.Marks.Length == 1,
            "F02-02 Escape returns to selection without losing layers");
        return ink;
    }
}

public partial class SaveWindow
{
    internal async Task VerifyRegionTools(string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app ||
            !Path.GetFullPath(Portable.Data).StartsWith(Path.GetFullPath(output)+Path.DirectorySeparatorChar))
            throw new IOException("Private desktop and test storage required");
        Show();
        var size = new PixelSize(320,200);
        using var page = new SKBitmap(320,200,SKColorType.Bgra8888,SKAlphaType.Premul);
        page.Erase(SKColors.White);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        async Task Until(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(10,stop.Token);
        }
        static void Drag(RegionInk model,PinTool tool,MarkPoint a,MarkPoint b)
        {
            model.Tool = tool;
            if (!model.Begin(a) || !model.End(b)) throw new IOException("Cannot draw " + tool);
        }
        static void Select(RegionInk model,MarkPoint p)
        {
            model.Tool = PinTool.Select;
            if (!model.Begin(p)) throw new IOException("Selection failed at " + p);
            model.End(p);
        }
        static T Field<T>(Window owner,string id) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().Single(x=>x.Name == id);
        static void Input(Window window,string name,string value) => Field<TextBox>(window,name).Text = value;
        static void Click(Window window,string name) => Field<Button>(window,name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Style(RegionInk model,Action<Window> change,bool accept = true,string? snap = null)
        {
            var before = model.Marks;
            var editing = EditAnnotationStyle(this,model,()=>true);
            Window? Modal() => app.Windows.FirstOrDefault(w=>w.Title=="编辑标注" && w.IsVisible);
            await Until(()=>Modal()!=null || editing.IsCompleted);
            var dialog = Modal() ?? throw new IOException("No style dialog");
            dialog.UpdateLayout();
            change(dialog);
            if (snap != null) await Snap(dialog,snap);
            Click(dialog,accept ? "applyMarkStyle" : "cancelMarkStyle");
            if (dialog.IsVisible)
                throw new IOException("Style rejected: "+string.Join(", ",dialog.GetVisualDescendants()
                    .OfType<TextBlock>().Where(t=>t.IsVisible).Select(t=>t.Text)));
            if (await editing != accept || (model.Marks == before) == accept)
                throw new IOException("Style transaction");
        }

        var highlight = RegionPicker.CheckToolMenu();
        using (var painted = RegionPicker.RenderSelection(page,highlight.Marks))
        {
            var pixel = painted.GetPixel(23,84);
            Check(pixel.Red is >= 191 and <= 193 && pixel.Green==255 && pixel.Blue is >= 207 and <= 209 &&
                  painted.GetPixel(125,85)==SKColors.White,"F02-11 opposite corner filled without spilling past rectangle");
        }
        Select(highlight,new(37,70));
        await Style(highlight,d =>
        {
            if (d.GetVisualDescendants().OfType<TextBox>().Any(t=>t.Name=="markWidth"))
                throw new IOException("Fill should not expose line width");
            Input(d,"markColor","#0033CC");
        });
        Check(highlight.Marks[0].StrokeArgb==0x5e0033cc,"F02-11 custom fill preserved transparency");

        var settings = DesktopTheme.Appearance;
        try
        {
            DesktopTheme.Appearance = new();
            var tool = new RegionInk(size);
            int WidthFor(PinTool choice) { tool.Tool = choice; return tool.Width; }
            Check(WidthFor(PinTool.Box)==5 && WidthFor(PinTool.Arrow)==8 && WidthFor(PinTool.Pen)==62 &&
                WidthFor(PinTool.Mosaic)==28 && tool.Color==0xffd84a2f && tool.TextSize==16.603f,
                "F02-04 new layer defaults including fractional font size");
            tool.Tool = PinTool.Text;
            tool.AddText(new(35,22),"样例");
            DesktopTheme.Appearance = new(InkArgb:unchecked((int)0xff187453),ArrowWidth:7,PenWidth:9,
                BoxWidth:3,MosaicSize:11,TextPixels:24.25f);
            var next = new RegionInk(size) { Tool=PinTool.Pen };
            Check(next.Width==9 && next.Color==0xff187453 && next.TextSize==24.25f &&
                tool.Marks[0].Label!.EffectiveSize==16.603f && tool.Marks[0].Color==0xffd84a2f,
                "F02-04 changed preferences only affect new marks");
        }
        finally { DesktopTheme.Appearance = settings; }

        var pen = new RegionInk(size) { Tool=PinTool.Pen };
        Drag(pen,PinTool.Pen,new(60,70),new(60,70));
        pen.Width = 7;
        pen.Begin(new(150,40));
        pen.Move(new(151,41));
        pen.Move(new(264,41));
        pen.End(new(264,260));
        using (var painted = RegionPicker.RenderSelection(page,pen.Marks))
        {
            var dot = new SKColor(0xffd84a2f);
            Check(painted.GetPixel(60,70)==dot && painted.GetPixel(86,70)==dot &&
                painted.GetPixel(86,95)==SKColors.White && painted.GetPixel(222,41)==dot &&
                painted.GetPixel(264,199)==dot && pen.Marks[1].Points[^1].Y==200,
                "F02-07 round single-click pen, short segment, fast corner and clipped endpoint");
        }

        var numbers = new RegionInk(size);
        foreach (int x in new[] {40,100,160}) Drag(numbers,PinTool.Number,new(x,60),new(x,60));
        Select(numbers,new(100,60));
        Check(numbers.Delete() && numbers.Marks[1].Label is { Text:"2",Size:14 } &&
            numbers.Undo() && numbers.Marks[2].Label?.Text=="3","F02-10 deletion and undo renumber with original 14px badges");
        Select(numbers,new(100,60));
        await Style(numbers,d=>
        {
            Field<ComboBox>(d,"markSequence").SelectedIndex = 1;
            Field<ComboBox>(d,"markShape").SelectedIndex = 2;
            Input(d,"markSize","21");
        });
        var badge = numbers.Marks[1];
        var rotated = badge with { Label = badge.Label! with { Orientation = 1 } };
        var corners = rotated.SelectionPoints();
        Check(badge.Label is { Text:"B", Shape:2,Size:21 } && numbers.Marks[0].Label!.Text=="1" &&
            corners[0].X+corners[1].X==200 && corners[0].Y+corners[1].Y==120,
            "F02-10 style scoped to selected badge and rotation keeps the center fixed");

        var lights = new RegionInk(size);
        Drag(lights,PinTool.Spotlight,new(25,25),new(145,145));
        Drag(lights,PinTool.Spotlight,new(100,100),new(170,170));
        using (var painted = RegionPicker.RenderSelection(page,lights.Marks))
            Check(painted.GetPixel(120,110)==SKColors.White && painted.GetPixel(167,165)==SKColors.White &&
                painted.GetPixel(5,5).Red==107,"F02-14 intersecting spotlights preserve union, outside dimmed once");
        Select(lights,new(151,155));
        if (lights.CanEditStyle || !lights.Nudge(90,0)) throw new IOException("Cannot move second spotlight");
        using (var moved = RegionPicker.RenderSelection(page,lights.Marks))
            Check(moved.GetPixel(158,155).Green==107 && moved.GetPixel(238,145)==SKColors.White && lights.Undo(),
                "F02-14 move and undo preserve other spotlight");

        var watermark = new RegionInk(size) { Tool = PinTool.Watermark };
        if (!watermark.AddText(new(42,54),"sample") || watermark.Marks[0].Label is not { Opacity:45,Size:20 })
            throw new IOException("Watermark defaults");
        Select(watermark,new(44,56));
        await Style(watermark,d=>Input(d,"markOpacity","82"),false);
        Check(watermark.Marks[0].Label!.Opacity==45,"F02-15 45 percent watermark retained after cancel");
        await Style(watermark,d=>
        {
            Input(d,"markOpacity","37");
            Input(d,"markSize",19.37m.ToString(CultureInfo.CurrentCulture));
            Input(d,"markText","FlyPin 37");
            Input(d,"markColor","#187453");
        },snap:"watermark-style");
        watermark.Nudge(10,2);
        var marked = watermark.Marks[0];
        using (var clear = new SKBitmap(320,200,SKColorType.Bgra8888,SKAlphaType.Premul))
        {
            clear.Erase(SKColors.Transparent);
            using var rendered = RegionPicker.RenderSelection(clear,watermark.Marks);
            Check(marked.Label is { Text:"FlyPin 37",Opacity:37,EffectiveSize:19.37f } && marked.Points[0].X==52 &&
                rendered.Pixels.Max(p=>p.Alpha) is >= 90 and <= 96,
                "F02-15/18 custom opacity, fractional size, changed text, move and rendered alpha");
        }

        var arrows = new RegionInk(size);
        Drag(arrows,PinTool.Arrow,new(15,25),new(111,25));
        Drag(arrows,PinTool.Arrow,new(40,99),new(203,99));
        Select(arrows,new(70,99));
        var first = arrows.Marks[0];
        await Style(arrows,d=>
        {
            Input(d,"markWidth","7");
            Input(d,"markColor","#167AC1");
            Field<ComboBox>(d,"markArrow").SelectedIndex=2;
        });
        Check(arrows.Marks[0]==first && arrows.Marks[1] is { Color:0xff167ac1, Width:7, ArrowStyle:2 } &&
            arrows.Undo() && arrows.Marks[1].ArrowStyle==0,"F02-18 color, width and arrow style applied in one reversible edit");

        using var raw = new SKBitmap(120,80,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Blue);
        raw.SetPixel(58,38,SKColors.Red);
        var lens = new RegionInk(new(120,80));
        Drag(lens,PinTool.Magnify,new(0,0),new(120,80));
        Select(lens,new(70,35));
        Check(lens.Marks.Single().Factor==2,"F02-16 lens default 2x");
        await Style(lens,d=>Input(d,"markFactor","5"));
        foreach (PinTool mask in new[] { PinTool.Mosaic,PinTool.Cover })
        {
            var redaction = new PinMark(mask,0xff000000,24,[new(48,28),new(72,52)]);
            PinMark[] stack = [lens.Marks[0],redaction];
            using var preview = RegionPicker.RenderSelection(raw,stack);
            using var rendered = EditorInkRenderer.Render(raw,stack);
            Check(stack[0].Factor==5 && rendered.Pixels.SequenceEqual(preview.Pixels) &&
                rendered.Pixels.All(c=>c!=SKColors.Red) && raw.GetPixel(58,38)==SKColors.Red,
                $"F02-16 5x edge lens keeps {mask} active in preview and output");
        }

        // The comparison engine groups horizontally in 20px rows. These
        // changes span two such rows (70..79 and 80..99).
        var after = page.Copy();
        using (after)
        {
            using (var canvas = new SKCanvas(after))
            using (var paint = new SKPaint { Color=SKColors.Black }) canvas.DrawRect(new SKRect(100,70,132,100),paint);
            SetSource(page.Copy());
            workbenchAfter = EditorInkRenderer.Png(after);
            repeatedAt = DateTime.Now;
        }
        baselineStored = true;
        SelectBoardTool(PinTool.Ignore);
        var model = ActiveBoard() ?? throw new IOException("Ignore tool unavailable");
        model.Load([marked]);
        Drag(model,PinTool.Ignore,new(16,70),new(68,118));
        await CommitBoardEdits(true);
        Check(Message.Text?.Contains("2 处变化")==true && model.Marks[^1].Color==0xff4682b4,
            "F02-23 ignore elsewhere leaves the dynamic area detectable");
        Select(model,new(16,81));
        if (model.CanEditStyle || !model.Nudge(80,-6)) throw new IOException("Ignore area selection");
        await CommitBoardEdits(true);
        Check(Message.Text=="未检出显著差异。","F02-23 moving dashed area recomputes changes without reopening comparison");
        await CommitBoardEdits(model.Undo());
        Check(Message.Text?.Contains("2 处变化")==true,"F02-23 undo immediately updates comparison");
        await CommitBoardEdits(model.Redo());
        var saved = LegacyReview.Inspect(LegacyReview.BaselinePath);
        await LoadReviewInWorkbench(saved,stop.Token);
        Check(editorMarks[0].Label is { EffectiveSize:19.37f,Opacity:37 } &&
            editorMarks[1].Tool==PinTool.Ignore && comparisonPanel!=null && Message.Text!.Contains("未检出显著差异"),
            "F02-15/23 reopened local baseline preserves fractional watermark and moved exclusion");
        CloseComparison();

        SetSource(raw.Copy());
        await ApplyEditorInk([new PinMark(PinTool.Cover,0xff000000,5,[new(48,28),new(72,52)])]);
        using var flattened = CurrentPixels() ?? throw new IOException("Current view missing");
        if (!HandleInkShortcut(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.E,
            KeyModifiers=KeyModifiers.Control|KeyModifiers.Alt })) throw new IOException("Editable shortcut missing");
        await Until(()=>pinEditor is { IsVisible:true } || !editingInk);
        var export = pinEditor ?? throw new IOException("No editable output: "+Message.Text);
        try
        {
            if (export.editableBytes == null) throw new IOException("Editable bytes missing");
            string copy = Path.Combine(output,"explicit.flypin");
            File.WriteAllBytes(copy,export.editableBytes);
            var document = LegacyReview.OpenPin(copy,false);
            using var editable = SKBitmap.Decode(document.Original);
            Check(export.LayerNotice.IsVisible && export.LayerNotice.Text!.Contains("完整原图") &&
                flattened.GetPixel(58,38)==SKColors.Black && export.source!.GetPixel(58,38)==SKColors.Black &&
                editable.GetPixel(58,38)==SKColors.Red && document.Marks.Single().Tool==PinTool.Cover,
                "F02-25 only explicit editable document contains source, preview is masked and warning visible");
        }
        finally { export.Close(); }
        await Until(()=>!editingInk);
        await VerifyRegionDetails(output);
    }

    private async Task VerifyRegionDetails(string output)
    {
        using var raw = new SKBitmap(180,160,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.White);
        raw.SetPixel(90,73,SKColors.Red);
        using var frame = CopyPreview(raw);
        RegionPicker.CheckClippedLens(frame);
        var model = new RegionInk(frame.PixelSize) { Tool=PinTool.Text };
        model.AddText(new(6,8),"Sample");
        model.Tool = PinTool.Select;
        model.Begin(new(8,10));
        model.End(new(8,10));
        var initial = model.Marks;
        var editing = EditAnnotationStyle(this,model,()=>true);
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app)
            throw new IOException("Desktop required for annotation style check");
        var window = app.Windows.Single(w=>w.Title=="编辑标注" && w.IsVisible);
        await Task.Delay(80);
        T Field<T>(string id) where T:Control => window.GetVisualDescendants().OfType<T>().Single(c=>c.Name==id);
        void Click(string id) => Field<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        InputSize(129);
        Click("applyMarkStyle");
        Check(window.IsVisible && model.Marks==initial,"F02-18 out-of-range text size keeps original transaction open");
        void InputSize(decimal number) => Field<TextBox>("markSize").Text = number.ToString(CultureInfo.CurrentCulture);
        InputSize(17.875m);
        Click("chooseMarkColor");
        var popup = (Flyout)Field<Button>("chooseMarkColor").GetValue(FlyoutBase.AttachedFlyoutProperty)!;
        await Task.Delay(65);
        var sliders = ((StackPanel)popup.Content!).GetVisualDescendants().OfType<Slider>().ToArray();
        if (!popup.IsOpen || sliders.Length!=3) throw new IOException("RGB picker not visible");
        sliders[0].Value=24; sliders[1].Value=113; sliders[2].Value=165;
        popup.Hide();
        Click("applyMarkStyle");
        Check(await editing && model.Marks[0].Color==0xff1871a5,"F02-18 visible RGB channels update selected text color");
        using var composed = EditorInkRenderer.Render(raw,model.Marks);
        var document = new PinDocument(EditorInkRenderer.Png(raw),model.Marks,false,default,1);
        var file = Path.Combine(output,"fractional.flypin");
        File.WriteAllBytes(file,LegacyReview.EncodePin(EditorInkRenderer.Png(composed),document));
        var reopened = LegacyReview.OpenPin(file,false);
        Check(reopened.Marks[0].Label is { EffectiveSize:17.875f,Size:18 },
            "F02-04/25 editable JSON preserves subpixel size and compatible integer field");
    }
}
#endif
