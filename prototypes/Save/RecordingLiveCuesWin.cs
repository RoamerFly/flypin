using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard
{
    // Keep ephemeral prompts separate from the stroke bitmap, pointer capture
    // and undo history. A click needs only a small tile and the command needs
    // only the bottom strip, even when the recording covers a 4K screen.
    private sealed class LivePrompts
    {
        internal readonly Image Click = new() { Name="liveClick", Width=36, Height=36, Stretch=Stretch.Fill };
        internal readonly Image Command = new() { Name="liveCommand", Height=42, Stretch=Stretch.Fill };
        internal readonly DispatcherTimer ClickEnd = new() { Interval=TimeSpan.FromMilliseconds(520) };
        internal readonly DispatcherTimer CommandEnd = new() { Interval=TimeSpan.FromMilliseconds(1250) };
        internal bool Visible => Click.Source != null || Command.Source != null;
    }

    private LivePrompts? live;
    private LivePrompts CreatePrompts()
    {
        var prompts = new LivePrompts();
        var plane = new Canvas { IsHitTestVisible=false, Children={prompts.Click,prompts.Command} };
        prompts.Command.Width = size.Width;
        Canvas.SetTop(prompts.Command,size.Height-42);
        board.Children.Add(plane);
        void Expire(DispatcherTimer timer, Image image)
        {
            timer.Stop();
            Replace(image,null);
            if (!prompts.Visible && !drawing && !HasMarks) Hide();
        }
        prompts.ClickEnd.Tick += (_,_)=>Expire(prompts.ClickEnd,prompts.Click);
        prompts.CommandEnd.Tick += (_,_)=>Expire(prompts.CommandEnd,prompts.Command);
        return prompts;
    }

    internal bool ShowLiveCue(Window controller, PixelPoint? click, bool secondary, string? shortcut)
    {
        if (DesktopCapture.UsesPortal || overlay.Width <= 0) return false;
        bool key = !string.IsNullOrWhiteSpace(shortcut) && size.Width >= 54 && size.Height >= 42;
        if (click == null && !key) return false;
        live ??= CreatePrompts();
        try
        {
            if (click is { } at)
            {
                var tile = RecordingCuePainter.Paint(36,36,null,new PixelPoint(18,18),secondary,null);
                live.ClickEnd.Stop();
                Canvas.SetLeft(live.Click,at.X-18);
                Canvas.SetTop(live.Click,at.Y-18);
                using var stream = new MemoryStream(tile,false);
                Replace(live.Click,new Bitmap(stream));
                live.ClickEnd.Start();
            }
            if (key)
            {
                var strip = RecordingCuePainter.Paint(size.Width,42,null,null,false,shortcut);
                live.CommandEnd.Stop();
                using var stream = new MemoryStream(strip,false);
                Replace(live.Command,new Bitmap(stream));
                live.CommandEnd.Start();
            }
            // Never re-select the pen while drawing. Re-selection cancels
            // the current stroke and may change the active pointer grab.
            if (!IsVisible) ShowInline(controller);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or
            NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            ClearLiveCues();
            return false;
        }
    }

    internal void ClearLiveCues()
    {
        if (live == null) return;
        live.ClickEnd.Stop();
        live.CommandEnd.Stop();
        Replace(live.Click,null);
        Replace(live.Command,null);
        if (!drawing && !HasMarks && IsVisible) Hide();
    }
}
