#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckHostedPrint(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        var entry=Env("FLYPIN_PRINT_ENTRY");
        if (!(OperatingSystem.IsWindows() && Env("RUNNER_OS")=="Windows" ||
              OperatingSystem.IsMacOS() && Env("RUNNER_OS")=="macOS" && Env("CUPS_SERVER")=="/private/var/run/cupsd" &&
              Env("FLYPIN_MAC_PRINT_LOOPBACK")=="1" ||
              OperatingSystem.IsLinux() && Env("RUNNER_OS")=="Linux" && Env("CUPS_SERVER")=="/run/cups/cups.sock") ||
            Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("FLYPIN_PRINT_LOCAL")!="1" || entry is not ("selection" or "board" or "pin"))
            throw new IOException("Hosted local print entry required");
        if (app.MainWindow!=this || !workbench || app.Windows.Any(w=>w.IsVisible) ||
            canReactivate || tray!=null || registered.Count!=0 || source!=null || pins.Count!=0 ||
            printBusy || preparingPrint || TestPrintConfirmation!=null ||
            Portable.Data!=Path.Combine(Root,"env","data"))
            throw new IOException("Private idle print workbench required");

        static SKBitmap Sample(int width,int height,SKColor color)
        {
            var bitmap=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(color);
            return bitmap;
        }
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        pinSession=new PinSessionSettings(false,false);
        PinWindow? card=null;
        try
        {
            switch (entry)
            {
                case "selection":
                {
                    using var item=new SelectionDelivery(RegionAction.Print,Sample(150,100,SKColors.Blue),null,
                        [],new PixelRect(20,34,150,100),null,null);
                    await DeliverSelection(item);
                    break;
                }
                case "board":
                    Show();
                    SetSource(Sample(150,100,SKColors.Red));
                    await InkUndoCase.Until(()=>Save.IsEnabled && IsEnabled && pendingPreview.IsCompleted,
                        "print image ready",deadline.Token);
                    PreviewArea.Focus();
                    InkUndoCase.KeyPress(this,Key.P,DesktopKeys.Primary);
                    break;
                case "pin":
                {
                    using var original=Sample(100,150,SKColors.Cyan);
                    card=PinWindow.FromReview(EditorInkRenderer.Png(original),[],Report);
                    AddPin(card);
                    await InkUndoCase.Until(()=>card.IsVisible && card.Bounds.Width>0,"print pin ready",deadline.Token);
                    card.TransformSelect("更多操作","打印…");
                    break;
                }
            }
            // The external driver observes the real dialog and checks the isolated queue.
            while (printBusy || preparingPrint) await Task.Delay(50,deadline.Token);
            Check(!closed && (entry=="board" ? IsVisible : !IsVisible) && (entry!="pin" || card?.IsVisible==true),
                "F03-23 hosted "+entry+" returned to original UI");
        }
        finally { card?.ExitSession(false); }
    }
}
#endif
