using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal void CheckClassicView(Action<bool,string> check, PixelRect area)
    {
        check(Topmost && shadowEnabled && doubleClickCloses &&
            (DesktopCapture.UsesPortal || picture!.PointToScreen(default) == area.Position),
            $"selection position, topmost and defaults ({picture!.PointToScreen(default)} / {area.Position})");
        ResizeTo(.6);
        ChangeOpacity(.5);
        var before = (zoom,normalOpacity);
        ToggleOriginalView();
        check(zoom == 1 / RenderScaling && normalOpacity == 1,"middle button original view");
        ToggleOriginalView();
        check((zoom,normalOpacity) == before,"middle button restores zoom and opacity");
        ChangeEffect(0);
        check(normalOpacity == defaultOpacity,"zero restores default opacity");
        ResizeTo(1 / RenderScaling);
        PopulateGroups();
        check(groupsItem.Items.Count >= 3,"pin group commands");
    }
}

public partial class SaveWindow
{
    private async Task CheckClassicPin(string output)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var report = new StreamWriter(Path.Combine(output,"classic-pin.txt")) { AutoFlush = true };
        void Check(bool condition, string text)
        {
            report.WriteLine((condition ? "PASS " : "FAIL ") + text);
            if (!condition) throw new IOException(text);
        }
        async Task Until(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(20,limit.Token);
        }
        static void Press(Window target,Key key, KeyModifiers modifiers = KeyModifiers.None) =>
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,Key = key,KeyModifiers = modifiers });
        ConfigureWorkbench();
        using var original = new SKBitmap(240,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        original.Erase(SKColors.White);
        PinMark[] annotations = [new(PinTool.Arrow,0xffcd392d,5,[new(10.5f,15),new(180,90)]),
            new(PinTool.Ignore,0xff4682b4,3,[new(15,40),new(50,60)])];
        var monitor = Screens.Primary ?? Screens.All.FirstOrDefault()
            ?? throw new IOException("No connected output for pin position check.");
        var screen = monitor.WorkingArea.Width > 0 ? monitor.WorkingArea : monitor.Bounds;
        var area = new PixelRect(screen.X+110,screen.Y+90,original.Width,original.Height);
        PinSelection(original,area,annotations,null);
        var pin = pins.Single();
        await Until(() => pin.IsVisible && pin.Bounds.Width > 0);
        pin.CheckClassicView(Check,area);
        var painted = pin.Png();
        Press(pin,Key.H);
        Check(pin.Png().SequenceEqual(pin.Png(true)) && !pin.Png().SequenceEqual(painted),"hide annotations only");
        Press(pin,Key.H);
        Press(pin,Key.Space);
        Press(pin,Key.Z,KeyModifiers.Control | KeyModifiers.Shift);
        Check(pin.Png().SequenceEqual(pin.Png(true)), "floating ink bar and clear");
        Press(pin,Key.Z,KeyModifiers.Control);
        Check(pin.Png().SequenceEqual(painted),"editable undo");
        Press(pin,Key.Space);
        Press(pin,Key.T);
        Check(!pin.Topmost,"T toggles topmost");
        Press(pin,Key.S,KeyModifiers.Control);
        await Until(()=>pinEditor?.IsVisible == true);
        Check(pinEditor!.Title == "保存图片" && !pin.HasStoredCopy,"Ctrl+S opens image save without changing session");
        pinEditor.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>pinEditor == null);
        Press(pin,Key.L);
        Press(pin,Key.Escape);
        Check(pin.IsVisible,"lock guards close");
        Press(pin,Key.L);
        Press(pin,Key.Escape);
        await Until(()=>pins.Count == 0);
        RestoreLastPin();
        pin = pins.Single();
        Check(!pin.Topmost && pin.Png().SequenceEqual(painted),"reopen keeps topmost and layers");
        pin.Close();
        using var visible = EditorInkRenderer.Render(original,annotations);
        LoadSelection(visible,original,annotations,null,null);
        workbenchNote!.Text = "first";
        SaveEditorBaseline(this,new RoutedEventArgs());
        await Until(()=>!savingBaseline);
        Check(File.Exists(LegacyReview.BaselinePath),"baseline written");
        workbenchNote.Text = "second";
        SaveEditorBaseline(this,new RoutedEventArgs());
        await Until(()=>!savingBaseline);
        var latest = LegacyReview.Inspect(LegacyReview.BaselinePath);
        var data = latest.WorkbenchData();
        Check(latest.Note == "second" && data.Marks.Length == 2 && data.Marks[0].Points[0].X == 10.5f,
            "single baseline preserves note, marks, ignore box and sub-pixel coordinates");
        var home = Path.Combine(Portable.Data,"history");
        await LegacyReview.Store(home,DateTime.Now,data.Seed.Info,data.Seed.Baseline,data.Seed.Baseline,limit.Token);
        ShowReviewHistory();
        var window = reviewHistory!;
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(b=>b.Name=="records");
        var preview = window.GetVisualDescendants().OfType<Image>().Single(i=>i.Name=="preview");
        await Until(()=>list.SelectedIndex == 0 && preview.Source != null && list.IsEnabled);
        Check(list.Bounds.Width < preview.Bounds.Width,"history list and side preview");
        Press(window,Key.Enter);
        await Until(()=>reviewHistory == null);
        Check(pins.Count == 0 && editorMarks.Length == 2 && comparisonPanel != null &&
            workbenchNote.Text == "second","Enter opens editable history and inline retake slider");
        ResetWorkbenchReview();
    }
}
