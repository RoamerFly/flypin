using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Diagnostics;
using System.Globalization;

namespace FlyPin.Desktop;

// Use DesktopCase on a private desktop. No desktop pixels or clipboard data
// are read. The only image is a synthetic 1024 × 640 frame.
public partial class SaveWindow
{
    internal async Task<string> RunDesktopCase(string directory, CancellationToken token)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Desktop lifetime missing");
        static void Check(bool ok,string detail)
        {
            if (!ok) throw new IOException(detail);
        }
        Window Dialog(string name) => desktop.Windows.Single(w => w.IsVisible && w.Title == name);
        static T Field<T>(Window dialog,string id) where T : Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == id);
        static void Click(Window dialog,string id) => Field<Button>(dialog,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Hide();
        var request = DelayedCapture.Choose(this,token);
        await Task.Delay(80,token);
        var setup = Dialog("自定义截图");
        Check(!IsVisible && setup.Owner != this && !setup.ShowInTaskbar && !setup.CanResize,"hidden workspace became visible");
        Check(!Field<Button>(setup,"copyCustomCapture").IsEnabled,"free capture offered direct copy");
        var placement = Field<ComboBox>(setup,"capturePlacement");
        Field<ComboBox>(setup,"capturePresets").SelectedIndex = 3;
        var width = Field<TextBox>(setup,"captureWidth");
        var height = Field<TextBox>(setup,"captureHeight");
        Check(placement.SelectedIndex == 1 && width.Text == "1280" && height.Text == "720","size preset");
        Click(setup,"swapDimensions");
        Check(width.Text == "720" && height.Text == "1280","swap dimensions");
        placement.SelectedIndex = 2;
        var display = desktop.Windows.First().Screens.Primary!.Bounds;
        var x = Field<TextBox>(setup,"captureX");
        var y = Field<TextBox>(setup,"captureY");
        x.Text = (display.X+40).ToString(CultureInfo.InvariantCulture);
        y.Text = (display.Y+40).ToString(CultureInfo.InvariantCulture);
        width.Text = "320";
        height.Text = "160";
        Field<CheckBox>(setup,"captureRatio").IsChecked = true;
        var delay = Field<TextBox>(setup,"captureDelay");
        delay.Text = "61";
        Click(setup,"beginCustomCapture");
        Check(!request.IsCompleted && setup.GetVisualDescendants().OfType<TextBlock>().Any(t =>
            t.Text?.Contains("按 F1 框选") == true && t.IsVisible),"invalid delay must keep draft and offer error capture");
        delay.Text = "0";
        Click(setup,"captureDelayMore");
        Click(setup,"captureDelayMore");
        Click(setup,"beginCustomCapture");
        var selected = await request.WaitAsync(token);
        Check(!IsVisible && selected is { Direct:false, Remembered:true, Plan.Seconds:0.2m, Plan.LockRatio:true,
            Plan.Width:320, Plan.Height:160 },"staged selection and saved 0.2 second delay");
        request = DelayedCapture.Choose(this,token);
        await Task.Delay(40,token);
        setup = Dialog("自定义截图");
        Check(Field<TextBox>(setup,"captureWidth").Text == "320" && Field<Button>(setup,"copyCustomCapture").IsEnabled,
            "custom placement not restored");
        Click(setup,"copyCustomCapture");
        var direct = await request.WaitAsync(token);
        Check(!IsVisible && direct?.Direct == true && direct.Plan == selected!.Plan,"direct request or hidden launch");
        request = DelayedCapture.Choose(this,token);
        await Task.Delay(40,token);
        setup = Dialog("自定义截图");
        Field<TextBox>(setup,"captureWidth").Text = "999";
        Click(setup,"cancelCustomCapture");
        Check(await request.WaitAsync(token) == null && CapturePlan.Read(Portable.Data).Width == 320,"cancel changed settings");
        var wait = DelayedCapture.Wait(3,token);
        await Task.Delay(50,token);
        var clock = Dialog("延时截图");
        Check(clock.Topmost && !clock.ShowInTaskbar && clock.Width <= 230 && clock.Height <= 60,"countdown window");
        clock.RaiseEvent(new KeyEventArgs { Key = Key.Escape, RoutedEvent = KeyDownEvent });
        Check(!await wait.WaitAsync(token),"countdown ignored Escape");
        var timer = Stopwatch.StartNew();
        Check(await DelayedCapture.Wait(.2m,token) && timer.ElapsedMilliseconds >= 185,"tenths countdown expired early");
        Check(await DelayedCapture.Wait(0,token) && !desktop.Windows.Any(w => w.Title == "延时截图"),"zero delay kept timer");
        await RegionPicker.CheckStagedCustom(desktop,token);
        Check(!IsVisible,"capture exposed hidden document");
        return "F01-32 tray anchor, custom dialog, presets / swap, invalid delay, persistence, countdown, cancellation, initial toolbar and ratio";
    }
}

internal sealed partial class RegionPicker
{
    internal static async Task CheckStagedCustom(IClassicDesktopStyleApplicationLifetime desktop, CancellationToken token)
    {
        using var frame = new SKBitmap(1024,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        RegionAction? chosen = null;
        var seed = new PixelRect(100,95,320,160);
        var result = Select(frame,new PixelRect(0,0,1024,640),initial:seed,lockRatio:true,revoked:token,
            action: value => chosen = value);
        Window? Host() => desktop.Windows.SingleOrDefault(w => w.IsVisible && w.Title == "选择截图区域");
        while (Host() == null && !result.IsCompleted) await Task.Delay(20,token);
        var host = Host() ?? throw new IOException("No staged selection");
        var picker = host.GetVisualDescendants().OfType<RegionPicker>().Single();
        if (picker.recalled != seed || picker.Child?.IsVisible != true || !picker.CanChooseAction)
            throw new IOException("Initial selection is missing the toolbar");
        host.RaiseEvent(new KeyEventArgs { Key = Key.Down, KeyModifiers = KeyModifiers.Control, RoutedEvent = KeyDownEvent });
        host.RaiseEvent(new KeyEventArgs { Key = Key.Enter, RoutedEvent = KeyDownEvent });
        var box = await result.WaitAsync(token);
        if (chosen != RegionAction.Copy || box?.Size != new PixelSize(322,161))
            throw new IOException("Lock ratio or Enter failed for staged image");
    }
}
