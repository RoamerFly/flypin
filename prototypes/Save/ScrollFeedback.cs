using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

// LongWindow.cs:176–185. Keep dimensions readable during a stalled stitch.
// The notification shares the bar's surface and its capture exclusion rules;
// it never maps a new top-level, moves keyboard focus or covers a command.
internal sealed class ScrollFeedback : Grid, IDisposable
{
    private const int Extra = 28;
    private readonly TextBlock dimensions;
    private readonly TextBlock message = new() { Name="progress", FontSize=12,
        HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center,
        TextTrimming=TextTrimming.CharacterEllipsis };
    private readonly Border strip;
    private IDisposable? timer;
    private string? previous;
    private double expandedHeight;
    private int lifted;
    private bool disposed;

    internal ScrollFeedback(Control toolbar, TextBlock dimensions)
    {
        this.dimensions=dimensions;
        RowDefinitions=new("Auto,*,Auto");
        SetRow(toolbar,1);
        Children.Add(toolbar);
        strip=new Border { Name="scrollFeedback", Child=message, IsHitTestVisible=false,
            Height=Extra, Padding=new Thickness(8,1), IsVisible=false };
        strip.Bind(Border.BackgroundProperty,strip.GetResourceObservable("FlyPinErrorSurface"));
        message.Bind(TextBlock.ForegroundProperty,message.GetResourceObservable("FlyPinErrorInk"));
        Children.Add(strip);
    }

    internal void Report(Window bar,string size,string text,PixelRect screen,PixelRect? target,bool keep=false)
    {
        if (disposed) return;
        dimensions.Text=size;
        if (previous==text) return; // Repeated polling must not keep the same warning alive.
        previous=text;
        ToolTip.SetTip(dimensions,text);
        AutomationProperties.SetHelpText(dimensions,text);
        Dismiss(bar);
        if (!keep && text!=MacPointer.ScrollPermissionHint && !text.Contains("超时") && !text.Contains("遮挡") && !text.Contains("不足") &&
            !text.Contains("未响应") && !text.Contains("失败") && !text.Contains("上限")) return;
        message.Text=text;
        // Prefer the side away from the selection. The existing capture loop
        // hides the entire bar when neither side can clear the rectangle.
        if (!DesktopCapture.UsesPortal)
        {
            double scale=OperatingSystem.IsMacOS() ? 1 : bar.RenderScaling;
            int extra=(int)Math.Ceiling(Extra*scale);
            var pos=bar.Position;
            if (pos.Y-extra>=screen.Y && (target is { } box && pos.Y<box.Y ||
                pos.Y+Math.Ceiling(bar.Height*scale)+extra>screen.Bottom))
            {
                lifted=extra;
                bar.Position=new(pos.X,pos.Y-extra);
            }
        }
        SetRow(strip,lifted>0 ? 0 : 2);
        strip.IsVisible=true;
        expandedHeight=bar.Height+Extra;
        bar.Height=expandedHeight;
        if (!keep) timer=DispatcherTimer.RunOnce(()=>Dismiss(bar),TimeSpan.FromMilliseconds(2500));
    }

    private void Dismiss(Window bar)
    {
        timer?.Dispose();
        timer=null;
        if (!strip.IsVisible) return;
        strip.IsVisible=false;
        message.Text="";
        // A preview toggle or a change to manual mode can independently
        // replace the height while the notification is on screen.
        if (bar.Height==expandedHeight) bar.Height=expandedHeight-Extra;
        if (lifted>0)
        {
            var pos=bar.Position;
            bar.Position=new(pos.X,pos.Y+lifted);
            lifted=0;
        }
    }

    public void Dispose()
    {
        disposed=true;
        timer?.Dispose();
        timer=null;
        strip.IsVisible=false;
        message.Text="";
    }
}
