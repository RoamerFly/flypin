#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckLiveCueWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow != this || !workbench || IsVisible || closed || capturing || editingVideo ||
            canReactivate || tray != null || registered.Count != 0 || source != null ||
            Portable.Data != Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected isolated Windows workbench");
        await LiveCueWinCase.Run();
    }
}

// Only two windows on the private, non-input desktop. No recorder, input
// sampler, keyboard registration or screen read is involved.
internal static class LiveCueWinCase
{
    private const int Extended = -20, NoActivate = 0x08000000, PassThrough = 0x20, Layered = 0x80000;
    [DllImport("user32")] private static extern int GetWindowLongW(nint window,int index);

    private static int Style(Window window) => window.TryGetPlatformHandle() is { HandleDescriptor:"HWND",Handle:var hwnd }
        && hwnd != 0 ? GetWindowLongW(hwnd,Extended) : throw new IOException("Missing cue fixture HWND");

    private static SKBitmap Pixels(Image image)
    {
        if (image.Source is not Bitmap bitmap) throw new IOException("Missing bitmap for " + image.Name);
        using var stream = new MemoryStream();
        bitmap.Save(stream,new PngBitmapEncoderOptions());
        return SKBitmap.Decode(stream.ToArray()) ?? throw new IOException("Cannot decode " + image.Name);
    }

    internal static async Task Run()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var controller = new Window {
            Width=160, Height=36, Position=new PixelPoint(40,220), WindowStartupLocation=WindowStartupLocation.Manual,
            CanResize=false, ShowActivated=false, ShowInTaskbar=false, Focusable=false, Topmost=true,
            Content=new TextBlock { Text="录制控制条" }
        };
        Win32Properties.AddWindowStylesCallback(controller,static (style,extended) => (style,extended | (uint)NoActivate));
        controller.WindowDecorations = WindowDecorations.None;
        var board = new RecordingInkBoard(320,160,_ => throw new IOException("Live cue published a pen layer"),
            new PixelRect(40,40,320,160),1);
        Image Plane(string name) => board.GetVisualDescendants().OfType<Image>().Single(image => image.Name == name);
        bool EmptyHistory() => !board.HasMarks && !board.CanUndo && !board.CanRedo;
        bool Passive() => !controller.IsActive && !board.IsActive && !board.ShowActivated && !board.IsHitTestVisible &&
            (Style(controller) & NoActivate) != 0 && (Style(board) & (NoActivate | PassThrough | Layered)) ==
                (NoActivate | PassThrough | Layered);
        try
        {
            controller.Show();
            var clock = Stopwatch.StartNew();
            Check(board.ShowLiveCue(controller,new PixelPoint(64,52),false,null) && board.IsVisible,
                "F09-14 synthetic primary click opens the live cue surface");
            var click = Plane("liveClick");
            var command = Plane("liveCommand");
            var first = click.Source;
            long keyStart = clock.ElapsedMilliseconds;
            Check(command.Source == null && board.ShowLiveCue(controller,null,false,"Ctrl + C") &&
                first != null && ReferenceEquals(first,click.Source) && command.Source != null && Passive() && EmptyHistory(),
                $"F09-14 independent command and click overlap on passive through HWND, exstyle={Style(board):X8}");
            var strip = command.Source;
            using (var ring = Pixels(click))
            using (var key = Pixels(command))
                Check(Canvas.GetLeft(click) == 46 && Canvas.GetTop(click) == 34 &&
                    ring.Width == 36 && ring.Height == 36 && ring.GetPixel(33,18) == new SKColor(124,238,192) &&
                    ring.GetPixel(18,18).Alpha == 0 && Canvas.GetTop(command) == 118 &&
                    key.Width == 320 && key.Height == 42 && key.Pixels.Any(p => p.Alpha > 0),
                    "F09-14 primary ring centred at 64,52 and visible shortcut in the bottom strip");

            await InkUndoCase.Until(() => click.Source == null,"expire 520 ms click",timeout.Token);
            long clickElapsed = clock.ElapsedMilliseconds;
            Check(clickElapsed >= 490 && board.IsVisible && ReferenceEquals(strip,command.Source) && Passive() && EmptyHistory(),
                $"F09-14 click expired after {clickElapsed} ms, shortcut and pass-through still live");
            await InkUndoCase.Until(() => command.Source == null,"expire 1250 ms command",timeout.Token);
            long keyElapsed = clock.ElapsedMilliseconds - keyStart;
            Check(keyElapsed >= 1220 && !board.IsVisible && EmptyHistory(),
                $"F09-14 shortcut expired after {keyElapsed} ms, empty cue surface hidden");

            Check(board.ShowLiveCue(controller,new PixelPoint(96,68),true,"Ctrl + V") && board.IsVisible &&
                click.Source != null && command.Source != null && Passive(),"F09-14 simultaneous secondary click and command reopen passively");
            using (var ring = Pixels(click))
                Check(Canvas.GetLeft(click) == 78 && Canvas.GetTop(click) == 50 && ring.GetPixel(33,18) == SKColors.Gold,
                    "F09-14 secondary ring uses gold at the new location");
            board.ClearLiveCues();
            Check(click.Source == null && command.Source == null && !board.IsVisible && EmptyHistory(),
                "F09-14 pause clear removes both images immediately without creating any pen or history entries");
        }
        finally
        {
            try { board.ReleaseOverlay(); }
            finally { controller.Close(); }
        }
    }
}
#endif
