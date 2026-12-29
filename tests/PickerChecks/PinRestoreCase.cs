#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Exercise the real Wayland input-region requests and UI commands. No
    // global input, tray installation or claim about physical click delivery.
    internal async Task CheckPinRestore(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!DesktopCapture.UsesPortal || !HasWaylandWindow || app.MainWindow != this || IsVisible ||
            canReactivate || tray != null || pins.Count != 0 || groupWindow != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated Wayland desktop");
        string[] all = ["tray","groups"];
        var parts = Environment.GetEnvironmentVariable("FLYPIN_PIN_RESTORE")?.Split(',') ?? all;
        if (parts.Except(all).Any() || parts.Distinct().Count() != parts.Length)
            throw new ArgumentException("Unknown Wayland pin restore route");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        Task Wait(Func<bool> ready,string reason) => InkUndoCase.Until(ready,reason,timeout.Token);
        PinWindow Open(SKColor color,int opacity)
        {
            using var pixels = new SKBitmap(180,126,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(color);
            var pin = new PinWindow(CopyPreview(pixels),Report);
            AddPin(pin);
            pin.ApplyPreferences(pinSession with { PinOpacity = opacity });
            return pin;
        }
        foreach (var part in parts)
        {
            try
            {
                var first = Open(SKColors.Teal,74);
                var second = Open(SKColors.Gold,82);
                await Wait(() => pins.All(pin => pin.IsVisible && pin.Bounds.Width > 0),"pin surfaces");
                if (first.DisplayTitle != second.DisplayTitle) throw new IOException("Need two identical pin titles");
                var before = (first.Position,second.Position);
                var menu = part == "tray" ? BuildClassicTrayMenu() : null;
                NativeMenuItem Item(string title) => menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == title);
                const string single = "退出单张贴图的鼠标穿透", batch = "退出全部贴图的鼠标穿透";
                NativeMenuItem[] Choices() => Item(single).Menu!.Items.OfType<NativeMenuItem>().ToArray();
                if (menu != null && (Item(single).IsVisible || Item(batch).IsVisible))
                    throw new IOException("Unexpected recovery command without a passing pin");
                InkUndoCase.KeyPress(first,Key.P);
                InkUndoCase.KeyPress(second,Key.P);
                if (first.IsHitTestVisible || second.IsHitTestVisible || first.Opacity != .5 || second.Opacity != .5)
                    throw new IOException("Wayland input-region request failed: "+Message.Text);
                if (part == "tray")
                {
                    var clicked = typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
                        .Single(m => m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal));
                    await Wait(() => Item(single).IsVisible && Item(batch).IsVisible && Choices().Length == 2,
                        "cached tray menu did not add both pins");
                    var choices = Choices();
                    Check(choices[0].Header == "1 · "+first.DisplayTitle && choices[1].Header == "2 · "+second.DisplayTitle,
                        "F04-15 Wayland tray distinguishes equal pin titles in group order");
                    clicked.Invoke(choices[0],null);
                    await Wait(() => first.IsHitTestVisible && Choices().Length == 1,"single tray recovery");
                    Check(first.Opacity == .74 && !second.IsHitTestVisible && second.Opacity == .5 &&
                        Choices()[0].Header == choices[1].Header && Item(batch).IsVisible &&
                        first.IsVisible && second.IsVisible && before == (first.Position,second.Position),
                        "F04-15 single tray command restores only the requested pin without a client-side move");
                    first.ExitSession(false);
                    await Wait(() => pins.Count == 1 && Choices().Single().Header == "1 · "+second.DisplayTitle,
                        "tray did not follow surviving pin");
                    clicked.Invoke(choices[0],null);
                    await Dispatcher.UIThread.InvokeAsync(() => { },DispatcherPriority.Background);
                    Check(!second.IsHitTestVisible && second.Opacity == .5,
                        "F04-15 stale tray command cannot target a replacement at the same index");
                    clicked.Invoke(Item(batch),null);
                    await Wait(() => second.IsHitTestVisible && !Item(single).IsVisible && !Item(batch).IsVisible,
                        "batch recovery");
                    Check(second.Opacity == .82 && second.IsVisible && Choices().Length == 0,
                        "F04-15 existing batch action restores remaining opacity and clears the cached submenu");
                }
                else
                {
                    InkUndoCase.KeyPress(this,Key.G,KeyModifiers.Control);
                    Button[] Buttons() => groupWindow?.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Content as string == "退出鼠标穿透").ToArray() ?? [];
                    await Wait(() => groupWindow?.IsVisible == true && Buttons().Length == 2,"Ctrl+G pin recovery");
                    Buttons()[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(() => second.IsHitTestVisible && Buttons().Length == 1,"second pin recovery");
                    Check(!first.IsHitTestVisible && first.Opacity == .5 && second.Opacity == .82 &&
                        first.IsVisible && second.IsVisible && before == (first.Position,second.Position),
                        "F04-15 Ctrl+G without a tray restores only the second pin and preserves visibility");
                    Buttons()[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(() => first.IsHitTestVisible && Buttons().Length == 0,"final pin recovery");
                    Check(first.Opacity == .74 && second.Opacity == .82 && pins.Count == 2 && tray == null,
                        "F04-15 group commands disappear after restoration, physical click routing not measured");
                }
            }
            finally
            {
                groupWindow?.Close();
                refreshTrayPassThrough = null;
                foreach (var pin in pins.ToArray()) pin.ExitSession(false);
                await Dispatcher.UIThread.InvokeAsync(() => { },DispatcherPriority.Background);
            }
        }
    }
}
#endif
