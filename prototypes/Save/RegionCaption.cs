using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Keep the caption on the selector. A popup would steal pointer hits and
    // would be absent when the user captures the toolbar in another layer.
    private DispatcherTimer? hoverDelay;
    private Button? hoverTarget;
    private (Rect Box, FormattedText Text)? hoverCaption;

    private string ToolbarCaption(RegionAction? action, string label, string keys) => action switch
    {
        RegionAction.Box or RegionAction.Arrow or RegionAction.Pen or RegionAction.Erase =>
            label + "（再次点击可调整选区）",
        RegionAction.Undo => $"撤销标注（{keys}）",
        RegionAction.Cancel when Browsing || depth > 0 => "返回（Esc）",
        RegionAction.Ask or RegionAction.Edit => action == primary ? label + "（Enter）" : label,
        RegionAction.Translate => label,
        _ => keys.Length == 0 ? label : $"{label}（{keys}）"
    };

    private void RegisterCaption(Button button, string description)
    {
        AutomationProperties.SetHelpText(button, description);
        button.PointerEntered += (_, _) => BeginCaption(button);
        button.PointerExited += (_, _) => ClearCaption(button);
        button.DetachedFromVisualTree += (_, _) => ClearCaption(button);
        button.AddHandler(PointerPressedEvent, (_, _) => ClearCaption(button),
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo:true);
    }

    private void ClearCaption(Button? button = null)
    {
        if (button != null && button != hoverTarget) return;
        hoverDelay?.Stop();
        hoverTarget = null;
        if (hoverCaption == null) return;
        hoverCaption = null;
        InvalidateVisual();
    }

    private void BeginCaption(Button button)
    {
        ClearCaption();
        hoverTarget = button;
        if (hoverDelay == null)
        {
            hoverDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
            hoverDelay.Tick += (_, _) => ShowCaption();
        }
        hoverDelay.Start();
    }

    private static Rect CaptionBounds(Rect bar, Rect button, Rect limit, Size size)
    {
        const double gap = 6;
        if (size.Width > limit.Width || size.Height > limit.Height) return default;
        double x = Math.Clamp(button.Center.X - size.Width/2, limit.Left, limit.Right-size.Width);
        if (bar.Bottom+gap+size.Height <= limit.Bottom) return new Rect(new Point(x,bar.Bottom+gap),size);
        if (bar.Top-gap-size.Height >= limit.Top) return new Rect(new Point(x,bar.Top-gap-size.Height),size);
        return default;
    }

    private void ShowCaption()
    {
        hoverDelay?.Stop();
        if (hoverTarget is not { IsEffectivelyVisible:true, IsEffectivelyEnabled:true } button ||
            Child is not { IsVisible:true } bar || frameControls?.Busy == true || moreMenu?.IsOpen == true ||
            AutomationProperties.GetHelpText(button) is not { Length: >0 } hint ||
            button.TranslatePoint(default, this) is not Point location) return;
        var anchor = new Rect(location,button.Bounds.Size);
        var root = Browsing ? browser!.Root : this;
        var area = root.ContentRect();
        var limit = root.MonitorBounds(area);
        if (root.monitorAreas.Length > 1)
        {
            double sx = area.Width/root.selectionSize.Width, sy = area.Height/root.selectionSize.Height;
            var point = new PixelPoint((int)((anchor.Center.X-area.X)/sx),(int)((anchor.Center.Y-area.Y)/sy));
            var monitor = BestMonitor(root.monitorAreas, new PixelRect(point,new PixelSize(1,1)));
            limit = new Rect(area.X+monitor.X*sx,area.Y+monitor.Y*sy,monitor.Width*sx,monitor.Height*sy);
        }
        var text = Caption(hint,InkForeground);
        var size = new Size(Math.Ceiling(text.Width)+22,Math.Ceiling(text.Height)+12);
        var box = CaptionBounds(bar.Bounds,anchor,limit.Intersect(new Rect(Bounds.Size)),size);
        if (box.Width <= 0 || box.Height <= 0) return;
        hoverCaption = (box,text);
        InvalidateVisual();
    }

    private void DrawCaption(DrawingContext dc)
    {
        if (hoverCaption is not { } tip || Child is not { IsVisible:true } ||
            frameControls?.Busy == true || moreMenu?.IsOpen == true) return;
        dc.DrawRectangle(BarBackground,new Pen(Brush.Parse(Dark ? "#39635F" : "#9AB9AE"),1),
            tip.Box.Deflate(.5),7,7);
        dc.DrawText(tip.Text,new Point(tip.Box.Center.X-tip.Text.Width/2,tip.Box.Center.Y-tip.Text.Height/2));
    }
}
