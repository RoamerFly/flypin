#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    // Use the same visible palette as a pointer user. A group button can
    // represent a different tool after a previous selection in that group.
    internal void ClickPinTool(PinTool requested)
    {
        if (!Editing || palette?.Child == null) throw new IOException("Expected a visible pin palette");
        var buttons = palette.Child.GetVisualDescendants().OfType<Button>().ToArray();
        var name = InkIcons[requested].Name;
        var direct = buttons.SingleOrDefault(b => AutomationProperties.GetName(b) == name);
        if (direct != null) direct.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else buttons.Where(b => b.ContextMenu != null).SelectMany(b => b.ContextMenu!.Items.OfType<MenuItem>())
            .Single(m => Equals(m.Header,name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (tool != requested) throw new IOException("Palette did not select " + name);
    }

    internal async Task ExerciseEditorKeys(string branch)
    {
        TransformPress(Key.Space);
        await UntilText(() => Editing && palette?.Child?.Bounds.Width > 0,"annotation palette");
        ClickPinTool(PinTool.Arrow);
        var savedMarks = marks;
        if (branch == "effects")
        {
            TransformPress(Key.D1);
            Check(effects.Rotation == 1 && SnapshotSize == new PixelSize(246,384),
                "F04-12 editing D1 rotates the image, not the active tool");
            TransformPress(Key.NumPad2);
            TransformPress(Key.D3);
            TransformPress(Key.NumPad4);
            Check(effects.Rotation == 2 && !effects.Mirror,"F04-12 editing keypad and main mirrors compose");
            TransformPress(Key.D5);
            TransformPress(Key.NumPad6);
            TransformPress(Key.D7);
            Check(effects.Gray && effects.Inverse && effects.Brightness == 1,"F04-12 editing color keys");
            TransformPress(Key.NumPad8);
            Check(effects.Brightness == 0 && tool == PinTool.Arrow,"F04-12 keypad 8 leaves arrow selected");
            TransformPress(Key.D0);
            Check(effects == default && marks == savedMarks && Editing && tool == PinTool.Arrow,
                "F04-13 editing reset retains layers and selected tool");
            TransformPress(Key.R);
            Check(effects.Crop is { Width: >0, Height: >0 } && Editing,"F04-11 editing R crops");
            TransformPress(Key.R);
            Check(effects.Crop == null && marks == savedMarks,"F04-11 editing R restores original extent");
            return;
        }

        bool above = Topmost;
        TransformPress(Key.T);
        Check(Topmost != above && tool == PinTool.Arrow,"F04-05 T changes window level while editing");
        TransformPress(Key.T);
        TransformPress(Key.L);
        var position = Position;
        TransformPress(Key.Right);
        Check(locked && Position == position && tool == PinTool.Arrow,"F04-14 editing lock suppresses move");
        TransformPress(Key.L);
        if (!DesktopCapture.UsesPortal)
        {
            var right = new PixelPoint(position.X+1,position.Y);
            TransformPress(Key.Right);
            await UntilText(() => Position == right,"editing one step right");
            TransformPress(Key.Left);
            await UntilText(() => Position == position,"editing one step left");
            Check(!locked && Position == position,"F04-07 editing arrows return to original position");
        }
        TransformPress(Key.F2);
        Window? TitlePrompt() => OwnedWindows.OfType<Window>().SingleOrDefault(w => w.Title=="设置标题" && w.IsVisible);
        await UntilText(() => TitlePrompt() != null,"editing F2");
        var dialog = TitlePrompt()!;
        dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = "标注中";
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilText(() => TrayTitle == "标注中" && !dialog.IsVisible,"editing title applied");
        Check(Editing && !locked && Topmost == above && marks == savedMarks && tool == PinTool.Arrow,
            "F04-27 editing F2 retains the annotation palette and original marks");
    }
}

public partial class SaveWindow
{
    internal async Task CheckPinEditorKeys(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray != null ||
            pins.Count != 0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a detached workbench with fresh isolated data");
        string[] all = ["effects","window"];
        var selected = Environment.GetEnvironmentVariable("FLYPIN_PIN_EDITOR_KEYS")?.Split(',') ?? all;
        if (selected.Length == 0 || selected.Except(all).Any()) throw new ArgumentException("Unknown editor key case");
        pinSession = new PinSessionSettings(false,false);
        using var sample = new SKBitmap(384,246,SKColorType.Bgra8888,SKAlphaType.Premul);
        sample.Erase(SKColors.CadetBlue);
        foreach (string branch in selected)
        {
            var mark = new PinMark(PinTool.Box,0xff127833,3,[new(22,17),new(82,56)]);
            var pin = PinWindow.FromReview(EditorInkRenderer.Png(sample),[mark],Report);
            try
            {
                AddPin(pin);
                await UntilText(() => pin.IsVisible && app.Windows.Contains(pin) && pin.Bounds.Width > 0,"visible pin");
                await pin.ExerciseEditorKeys(branch);
            }
            finally { pin.ExitSession(false); }
        }
    }
}
#endif
