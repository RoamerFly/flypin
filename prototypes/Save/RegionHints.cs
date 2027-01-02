using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using System.Globalization;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // SelectionToolbar.Hit in 1.0.1 works in screen pixels. When the
    // bands overlap in a very small selection, left and top win.
    private static (int X, int Y) HitGrip(Point p, Rect bounds, double scale = 1)
    {
        int PixelAt(double n) => (int)Math.Floor(n * scale + 1e-6);
        int left = PixelAt(bounds.Left), right = PixelAt(bounds.Right);
        int top = PixelAt(bounds.Top), bottom = PixelAt(bounds.Bottom);
        int x = PixelAt(p.X), y = PixelAt(p.Y);
        if (x < left-6 || x >= right+6 || y < top-6 || y >= bottom+6) return default;
        static int Side(int n, int low, int high) => Math.Abs(n-low) <= 5 ? -1 :
            Math.Abs(n-high) <= 5 ? 1 : 0;
        return (Side(x,left,right),Side(y,top,bottom));
    }

    private double GripScale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    private void DeactivateGrip()
    {
        if (moving == null) return;
        moving = null;
        var pointer = draftPointer;
        draftPointer = null;
        if (pointer?.Captured == this) pointer.Capture(null);
        Cursor = GripCursor(StandardCursorType.Cross,GripScale);
        UpdateActionBar();
        InvalidateVisual();
    }

    private void TrackGrip()
    {
        StandardCursorType kind = StandardCursorType.Cross;
        if (!Browsing && recalled != null && !confirmPortal && anchor == null && ink?.Active != true)
        {
            var box = GuideSelection(ContentRect());
            var (x,y) = moving is { } drag ? (drag.Horizontal, drag.Vertical) : HitGrip(cursor,box,GripScale);
            if (x != 0 || y != 0)
                kind = x == 0 ? StandardCursorType.SizeNorthSouth : y == 0 ? StandardCursorType.SizeWestEast :
                    x == y ? StandardCursorType.TopLeftCorner : StandardCursorType.TopRightCorner;
            else if ((moving != null || InSelection(box)) && !inkMode) kind = StandardCursorType.SizeAll;
        }
        Cursor = GripCursor(kind,TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    // Drag edges may round to a boundary. The colour, lens and keyboard
    // cursor must always use the pixel containing the pointer instead.
    private PixelPoint SamplePoint(Rect area, PixelSize size) => SamplePoint(area, size, cursor);
    private static PixelPoint SamplePoint(Rect area, PixelSize size, Point point)
    {
        // At 125%, X11 reports 661 px as 528.8 DIP. Converting it back can
        // yield 660.9999999999999. Correct only floating-point roundoff,
        // keeping fractional positions in the pixel under the pointer.
        static int Index(double value, int length) =>
            Math.Clamp((int)Math.Floor(Math.BitIncrement(Math.BitIncrement(value))), 0, length - 1);
        return new(Index((point.X - area.X) * size.Width / area.Width, size.Width),
            Index((point.Y - area.Y) * size.Height / area.Height, size.Height));
    }
    private string? CursorColor(bool rgb = false)
    {
        var area = ContentRect();
        if (snapPixels == null || !hasPointer || area.Width <= 0 || area.Height <= 0 || !area.Contains(cursor)) return null;
        var p = SamplePoint(area, new(snapPixels.Width, snapPixels.Height));
        var color = snapPixels.GetPixel(p.X, p.Y);
        return rgb ? $"rgb({color.Red}, {color.Green}, {color.Blue})" : $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
    }

    private async void CopyCursorColor(string color)
    {
        if (TopLevel.GetTopLevel(this) is not Window host) return;
        try
        {
#if CLASSIC_NATIVE
            if (sampleReceiver != null) await sampleReceiver(color);
            else
#endif
                await (host.Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(color);
            if (host.IsVisible && host.Content == surface) cancelSelection?.Invoke();
        }
        catch (Exception ex)
        {
            layerWarning = "无法复制色值。" + ex.Message;
            InvalidateVisual();
        }
    }

    private static FormattedText Caption(string value, IBrush color) =>
        new(value,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Typeface.Default,14,color);

    private void DrawPointerHint(DrawingContext dc)
    {
        if (!hasPointer || recalled != null || !ContentRect().Contains(cursor)) return;
        var color = CursorColor();
        string label = Modes[(int)mode] + (CanSnap ? " · "+targets!.Mode : "") +
            (mode is CaptureShapeMode.Polygon or CaptureShapeMode.Blocks ? "  · Enter 完成" : "") +
            (color == null ? "" : "  ·  " + color);
        var text = Caption(label, InkForeground);
        Rect Place(Rect limit) => new(Math.Clamp(cursor.X+14,limit.Left,Math.Max(limit.Left,limit.Right-text.Width-16)),
            Math.Clamp(cursor.Y+22,limit.Top,Math.Max(limit.Top,limit.Bottom-34)),text.Width+16,28);
        var tip = Place(new Rect(Bounds.Size));
        // Keep the 1.0.1 offset across continuous seams. Only move a hint
        // back to the pointer display when it would enter a desktop gap.
        if (!Browsing && monitorAreas.Length > 1)
        {
            var area = ContentRect();
            var screen = MonitorBounds(area,byPointer:true);
            if (!screen.Contains(tip) && !ToPixels(area,selectionSize,tip.TopLeft,tip.BottomRight)
                    .Box().CoveredBy(monitorAreas.Select(m => m.Box()).ToArray()))
                tip = Place(screen);
        }
        dc.DrawRectangle(BarBackground,new Pen(Brush.Parse("#669AB9AE"),1),tip,5,5);
        dc.DrawText(text,new Point(tip.X+7,tip.Y+4));
    }

    // The old hint panel changes with the stage and moves out of the way.
    // Cache text shaping because pointer movement also updates the color tip.
    private (FormattedText Key, FormattedText Action)[]? keyRows;
    private int hintState = -1;

    private void DrawKeyGuide(DrawingContext dc, Rect area)
    {
        if (anchor != null || moving != null || regionAction == null || ink?.Active == true) return;
        var monitor = MonitorBounds(area);
        bool showSnap = targets != null && depth == 0 && !Browsing && (!passive || passiveSnap);
        int state = (recalled == null ? 0 : inkMode ? 1 : shape != null ? 2 : 3) + (Dark ? 4 : 0) + (CanStartMedia ? 8 : 0) + (passive ? 16 : 0) + (depth > 0 ? 32 : 0)
            + (!showSnap ? 0 : FullscreenSnap ? 512 : targets!.VisualOnly ? 64 : 128) + (CanStartScroll ? 256 : 0);
        if (keyRows == null || state != hintState)
        {
            var rows = new List<(FormattedText Key,FormattedText Action)>();
            void Add(string key, string title) => rows.Add((Caption(key,InkAccent), Caption(title,InkForeground)));
            void AddSnap()
            {
                if (showSnap) Add("F2",FullscreenSnap ? "切换图像内框和整窗" : targets!.VisualOnly ? "切换图像内框和外框" : "切换元素吸附");
            }
            if (passive)
            {
                Add("全屏","键盘留在原窗口");
                if (recalled == null)
                {
                    Add("左键","拖动框选或单击吸附");
                    AddSnap();
                }
                else Add("左键",inkMode ? "绘制标注" : "移动选区或点击工具栏");
                Add("右键",inkMode ? "结束当前操作" : depth == 0 ? "取消截图" : "返回上一层");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(layerKeyLabel)) Add(layerKeyLabel,"截取当前层");
                if (browser != null && !inkMode) Add(", / .","翻阅历史截图");
                if (recalled == null)
                {
                    Add("WASD","微移鼠标");
                    if (picked != null) Add("Tab","切换选区形状");
                    AddSnap();
                    if (history != null) Add("R / ⇧R","切换历史选区");
                    if (guides.GuideMode == 0) Add("Alt","显示辅助线");
                    Add("M","切换放大镜");
                    if (snapPixels != null) Add("C","复制 HEX 色值");
                    if (switches.Length != 0) Add("Ctrl+Tab","切换屏幕");
                    var allKey = OperatingSystem.IsMacOS() ? "Cmd+Shift+A" : "Ctrl+Shift+A";
                    if (switches.Contains(allKey)) Add(allKey,combinedDisplay ? "返回单屏" : "全部屏幕");
                }
                else if (inkMode)
                {
                    Add("Ctrl+Z","撤销标注");
                    Add("Ctrl+Y","重做标注");
                    Add("Ctrl+Shift+Z","清除所有标注");
                    Add("Ctrl+C","复制标注图");
                    Add("Ctrl+S","导出标注图");
                }
                else
                {
                    Add("方向键","微移选区");
                    if (shape != null) { Add("Ctrl+C","复制截图"); Add("Ctrl+S","导出截图"); }
                    else
                    {
                        Add("Shift+C","识字");
                        if (guides.GuideMode == 0) Add("Alt","显示辅助线");
                        if (CanStartMedia) Add("L / G","长截图 / 录屏");
                        else if (CanStartScroll) Add("L","长截图");
                    }
                    Add("Ctrl+T","置顶贴图");
                }
                if (frameControls != null && !inkMode) Add("F5","刷新画面");
                if (recalled != null && !inkMode) Add("空格","显隐工具栏");
                Add("Esc", inkMode ? "结束当前操作" : depth == 0 ? "取消截图" : "返回上一层");
            }
            keyRows = rows.ToArray();
            hintState = state;
        }
        double cap = Math.Max(62,keyRows.Max(i => i.Key.Width)+8);
        double w = cap+keyRows.Max(i => i.Action.Width)+24, h = 26*keyRows.Length+12;
        if (monitor.Width < w+24 || monitor.Height < h+24) return;
        var selected = GuideSelection(area);
        foreach (double y in new[] { monitor.Bottom-h-12, monitor.Top+12 })
            foreach (double x in new[] { monitor.Left+12, monitor.Right-w-12 })
            {
                var panel = new Rect(x,y,w,h);
                if (recalled != null && (panel.Intersects(selected) ||
                    Child is { IsVisible: true } bar && panel.Intersects(bar.Bounds))) continue;
                if (recalled == null && panel.Contains(cursor)) continue;
                dc.DrawRectangle(Brush.Parse(Dark ? "#E1071D20" : "#E1F3F8F6"),null,panel,6,6);
                var field = Brush.Parse(Dark ? "#102E30" : "#EAF4EF");
                double top = y + 6;
                foreach (var (key,title) in keyRows)
                {
                    dc.DrawRectangle(field,null,new Rect(x+8,top+2,cap,22),3,3);
                    dc.DrawText(key,new Point(x+8+(cap-key.Width)/2,top+(26-key.Height)/2));
                    dc.DrawText(title,new Point(x+13+cap,top+(26-title.Height)/2));
                    top += 26;
                }
                return;
            }
    }
}
