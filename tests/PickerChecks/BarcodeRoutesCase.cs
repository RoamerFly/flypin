#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using ZXing;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckBarcodeRoutes(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || canReactivate || tray != null || registered.Count != 0 ||
            IsVisible || source != null || pins.Count != 0 ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires a detached workbench and empty isolated data");
        string[] all = ["workbench","pin","appearance"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_BARCODE_ROUTES")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated barcode route");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(26));
        var token = deadline.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);

        static SKBitmap Sample(string? value)
        {
            const int side = 240;
            var bitmap = new SKBitmap(side,side,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(SKColors.White);
            if (value == null) return bitmap;
            var qr = new ZXing.QrCode.QRCodeWriter().encode(value,BarcodeFormat.QR_CODE,side,side);
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                    if (qr[x,y]) bitmap.SetPixel(x,y,SKColors.Black);
            return bitmap;
        }

        async Task Review(Window owner,string? payload,string action)
        {
            await Wait(() => owner.OwnedWindows.OfType<BarcodeWindow>().Any(w => w.IsVisible),action+" barcode window");
            var dialog = owner.OwnedWindows.OfType<BarcodeWindow>().Single(w => w.IsVisible);
            try { await dialog.VerifyBarcodeRoute(owner,payload,action,token); }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await Wait(() => !owner.OwnedWindows.Contains(dialog) && owner.IsEnabled &&
                !settingsCaptures.Any(entry => entry.Dialog == dialog),action+" returned to owner");
        }

        foreach (string route in routes)
        {
            if (route == "appearance")
            {
                Show();
                try
                {
                    foreach (bool pin in new[] { false,true })
                    {
                        using var sample = Sample("FlyPin-Sample");
                        var dialog = new BarcodeWindow(SKImage.FromBitmap(sample),pin);
                        var shown = dialog.ShowDialog(this);
                        try { await dialog.CheckBarcodeLook(pin,token); }
                        finally { if (dialog.IsVisible) dialog.Close(); }
                        await shown.WaitAsync(token);
                    }
                }
                finally { Hide(); }
                continue;
            }
            if (route == "workbench")
            {
                Show();
                try
                {
                    await Wait(() => IsVisible && ClientSize.Width > 100,"workbench layout");
                    foreach (var value in new string?[] { "FlyPin-Workbench-18",null })
                    {
                        using var sample = Sample(value);
                        LoadSelection(sample,null,[],null,null);
                        await pendingPreview.WaitAsync(token);
                        var button = workbenchCommands["识别二维码 / 条码"];
                        button.BringIntoView();
                        await Wait(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                            button.Bounds.Width > 0,"workbench barcode command");
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Review(this,value,value == null ? "blank" : "copy");
                    }
                }
                finally { Hide(); }
                continue;
            }

            pinSession = new PinSessionSettings(false,false);
            foreach (var value in new string?[] { "FlyPin-Pin-20",null })
            {
                using var sample = Sample(value);
                var pin = new PinWindow(CopyPreview(sample),Report);
                AddPin(pin);
                try
                {
                    await Wait(() => pin.IsVisible && pin.ClientSize.Width > 100,"pin layout");
                    await Task.Delay(150,token);
                    var initial = (pin.Position,pin.ClientSize);
                    var view = (Control)pin.Content!;
                    var menu = view.ContextMenu!;
                    var group = menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "识别");
                    var code = PinRecognition(pin,"二维码 / 条码");
                    string[] choices = value == null ? ["确定"] : ["否","是"];
                    foreach (string choice in choices)
                    {
                        menu.Open(view);
                        try
                        {
                            await Wait(() => menu.IsOpen && group.Bounds.Width > 0,"pin context menu");
                            group.IsSubMenuOpen = true;
                            await Wait(() => group.IsSubMenuOpen && code.IsEffectivelyEnabled &&
                                code.IsEffectivelyVisible && code.Bounds.Width > 0,"pin barcode command");
                            code.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        }
                        finally { if (menu.IsOpen) menu.Close(); }
                        await Review(pin,value,choice);
                        await Task.Delay(100,token);
                        Evidence.Check(pin.IsVisible && pins.Single() == pin && initial == (pin.Position,pin.ClientSize),
                            $"F07-20 {choice} keeps original pin, position and size {initial}");
                    }
                }
                finally { pin.ExitSession(false); }
            }
        }
    }
}

internal sealed partial class BarcodeWindow
{
    private bool WorkbenchFooterAligned()
    {
        // The row origin, body height and 10 DIP inset each round to device
        // pixels. At 125% the 291 DIP dialog can use all three half pixels.
        if (copy.Parent is not Grid body || body.Margin != new Thickness(10) ||
            body.TranslatePoint(default,this) is not { } origin) return false;
        var inset = (ClientSize.Height - origin.Y - body.Bounds.Height)*RenderScaling;
        return Math.Abs(inset - body.Margin.Bottom*RenderScaling) <= 1.501 &&
            Math.Abs(copy.Bounds.Bottom - body.Bounds.Height)*RenderScaling <= 1.001;
    }

    internal async Task CheckBarcodeLook(bool pin,CancellationToken token)
    {
        await InkUndoCase.Until(()=>reading.IsCompleted && copy.IsEffectivelyVisible &&
            copy.Bounds.Width>0 && (pin ? ClientSize.Height<210 : ClientSize.Height>=249),"barcode appearance",token);
        await Task.Delay(150,token);
        bool Primary(Button b) => Application.Current?.TryGetResource("FlyPinMint",ActualThemeVariant,out var mint)==true &&
            mint is Avalonia.Media.ISolidColorBrush wanted && b.Background is Avalonia.Media.ISolidColorBrush actual &&
            actual.Color==wanted.Color && !b.Classes.Contains("accent");
        bool CloseTo(double x,double target)=>Math.Abs(x-target)*RenderScaling<=1.01;
        Point PositionOf(Control item)=>item.TranslatePoint(default,this) ?? throw new IOException("No layout");
        if (!pin)
        {
            Evidence.Check(Primary(copy) && CloseTo(mode.Bounds.Height,34) && CloseTo(status.Bounds.Height,25) &&
                WorkbenchFooterAligned(),
                $"F07-18 themed footer {copy.Background}, mode {mode.Bounds.Size}, format {status.Bounds.Size}, {ClientSize}");
            await Evidence.Snap(this,"look-workbench");
            return;
        }
        Evidence.Check(!CanResize && !ShowInTaskbar && Primary(copy) && copy.IsDefault && dismiss.IsCancel &&
            !dismiss.IsDefault && CloseTo(ClientSize.Width,410) && CloseTo(copy.Bounds.Width,85) &&
            CloseTo(dismiss.Bounds.Width,76) && CloseTo(copy.Bounds.Height,33) && CloseTo(dismiss.Bounds.Height,33) &&
            PositionOf(copy).X>PositionOf(dismiss).X && !text.IsVisible && prompt.Text=="FlyPin-Sample\n\n复制识别结果？",
            $"F07-20 compact message, No then Yes, {ClientSize} {dismiss.Bounds.Size} {copy.Bounds.Size} {copy.Background}");
        await Evidence.Snap(this,"look-confirm");
        PresentResult(new Result(string.Concat(Enumerable.Repeat("第一行内容 FlyPin ",200)),null,[],BarcodeFormat.QR_CODE));
        await InkUndoCase.Until(()=>CloseTo(ClientSize.Height,296),"long barcode height cap",token);
        UpdateLayout();
        Evidence.Check(prompt.Bounds.Height>ClientSize.Height && PositionOf(copy).Y+copy.Bounds.Height<=ClientSize.Height,
            "F07-20 scrollable long result keeps the actions visible at the height cap");
        PresentResult(null);
        await InkUndoCase.Until(()=>ClientSize.Height<=125 && dismiss.IsDefault && dismiss.Bounds.Width>=84,
            "short no-code height",token);
        Evidence.Check(Primary(dismiss) && !copy.IsVisible && dismiss.IsCancel && CloseTo(dismiss.Bounds.Width,85),
            "F07-20 compact empty dialog retains one primary default/cancel button");
        await Evidence.Snap(this,"look-no-code");
    }
    internal async Task VerifyBarcodeRoute(Window owner,string? expected,string action,CancellationToken token)
    {
        var writes = new List<string>();
        TestBarcodeCopy = value => { writes.Add(value); return writes.Single(); };
        await InkUndoCase.Until(() => IsVisible && reading.IsCompleted && mode.IsEnabled &&
            !string.IsNullOrEmpty(status.Text) && ClientSize.Width > 0,action+" decode",token);
        await reading.WaitAsync(token);
        UpdateLayout();
        bool found = expected != null;
        bool pinned = owner is PinWindow;
        string id = pinned ? "F07-20" : "F07-18";
        Evidence.Check(Owner == owner && fromPin == pinned && writes.Count == 0 &&
            text.Text == (expected ?? "") && text.IsReadOnly && copy.IsEnabled == found &&
            (found ? result?.BarcodeFormat == BarcodeFormat.QR_CODE : result == null),
            $"{id} {action} decodes actual {(found ? "QR" : "blank")} with no automatic copy");
        if (!pinned)
        {
            var point = copy.TranslatePoint(new Point(),this)!.Value;
            Evidence.Check(Title == "条码内容" && Math.Abs(ClientSize.Width-460)*RenderScaling<=1 &&
                Math.Abs(ClientSize.Height-291)*RenderScaling<=1 &&
                this.GetVisualDescendants().OfType<AuroraSky>().Any(s=>s.IsEffectivelyVisible && Math.Abs(s.Bounds.Height-41)*RenderScaling<1.1) &&
                this.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="条码内容" && t.IsEffectivelyVisible && t.Bounds.Height>0) &&
                mode.TranslatePoint(default,this) is { Y:>49 and <53 } &&
                mode.IsEffectivelyVisible && text.IsEffectivelyVisible && status.IsEffectivelyVisible &&
                status.Text == (found ? "QR_CODE" : "未识别到匹配的二维码或条码") &&
                !prompt.IsVisible && !dismiss.IsVisible && copy.IsEffectivelyVisible && (string?)copy.Content == "复制内容" &&
                Math.Abs(copy.Bounds.Height-38) < 1.1 && Math.Abs(copy.Bounds.Width-ClientSize.Width+20) < 1.1 &&
                WorkbenchFooterAligned(),
                $"F07-18 {action} workbench format, text and bottom button {copy.Bounds.Size} at {point} in {ClientSize}, body {(copy.Parent as Grid)?.Bounds}, local {copy.Bounds}, mode {mode.TranslatePoint(default,this)}, scale {RenderScaling}, window {Width}x{Height}, {Title}, {status.Text}");
            if (!found) return;
            await Evidence.Snap(this,"barcode-workbench");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Evidence.Check(IsVisible && writes.Count == 1 && writes[0] == expected && status.Text!.StartsWith("已复制"),
                "F07-18 copied exact QR text once to memory and retained result");
            return;
        }
        Evidence.Check(Title == "识别" && !mode.IsVisible && dismiss.IsEffectivelyVisible && dismiss.IsEnabled &&
            !text.IsVisible && prompt.IsVisible == found && copy.IsVisible == found &&
            (found ? prompt.Text == expected+"\n\n复制识别结果？" && (string?)copy.Content == "是" && (string?)dismiss.Content == "否"
                : status.IsEffectivelyVisible && status.Text == "未识别到二维码或条码。" && (string?)dismiss.Content == "确定"),
            $"F07-20 {action} pin confirmation choices");
        if (action == "否") await Evidence.Snap(this,"barcode-pin");
        var button = action == "是" ? copy : dismiss;
        if (button.Content as string != action) throw new IOException("Unexpected pin confirmation action");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await InkUndoCase.Until(() => closed && !IsVisible,action+" closes pin prompt",token);
        Evidence.Check(action == "是" ? writes.Count == 1 && writes[0] == expected : writes.Count == 0,
            $"F07-20 {action} memory copies={writes.Count}");
    }
}
#endif
