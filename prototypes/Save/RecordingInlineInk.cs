using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace FlyPin.Desktop;

internal sealed partial class RecordingInkBoard
{
    internal event Action? Changed;
    internal event Action<string>? Error;
    private PixelRect overlay;
    private bool drawing;
    internal bool HasMarks => marks.Length != 0;
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;

    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    private static extern int InkStyle(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongW")]
    private static extern int SetInkStyle(nint window, int index, int style);
    [DllImport("user32")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32")]
    private static extern nint SetActiveWindow(nint hwnd);
    private Window? inkController;

    private void KeepControllerAccessible(Window controller)
    {
        // A full-screen stroke must not activate the surface or put it in
        // front of the recording controls, even where the windows overlap.
        if (OperatingSystem.IsMacOS()) MacPointer.KeepRecordingControlsAbove(controller,this);
        if (!OperatingSystem.IsWindows()) return;
        inkController = controller;
        var surface = TryGetPlatformHandle()?.Handle ?? 0;
        var bar = controller.TryGetPlatformHandle()?.Handle ?? 0;
        const int extended = -20, noActivate = 0x08000000;
        if (surface == 0 || bar == 0) throw new IOException("录制标注窗口尚未就绪。");
        int style = InkStyle(surface, extended);
        if ((style & noActivate) == 0) SetInkStyle(surface, extended, style | noActivate);
        // A click through a suspended layer can raise a topmost source over
        // both windows. Restore the pair without taking focus or showing a
        // hidden compact controller.
        const int noActivateMoveSize = 0x0013;
        if ((InkStyle(surface, extended) & noActivate) == 0 ||
            (controller.IsVisible && !SetWindowPos(bar, -1, 0, 0, 0, 0, noActivateMoveSize)) ||
            !SetWindowPos(surface, controller.IsVisible ? bar : -1, overlay.X, overlay.Y,
                overlay.Width, overlay.Height, 0x0010))
            throw new IOException("无法将标注层放置到录制区域。");
    }

    private void SetupOverlay(PixelRect rect, double scale)
    {
        if (OperatingSystem.IsWindows())
        {
            // Explicitly retain focus on the controller during a native drag.
            // WS_EX_NOACTIVATE alone did not prevent mouse activation.
            Win32Properties.AddWndProcHookCallback(this,
                (nint hwnd, uint message, nint wParam, nint lParam, ref bool handled) =>
                {
                    // Avalonia 12 calls SetFocus on mouse down even after
                    // MA_NOACTIVATE. Restore only our own previous controller
                    // after the native press has completed, never another app.
                    if (message == 7 && wParam != 0 && inkController?.TryGetPlatformHandle()?.Handle == wParam)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            if (drawing && IsVisible && inkController is { IsVisible: true } controller &&
                                controller.TryGetPlatformHandle()?.Handle == wParam &&
                                TryGetPlatformHandle()?.Handle == hwnd && GetForegroundWindow() == hwnd)
                                SetActiveWindow(wParam);
                        }, Avalonia.Threading.DispatcherPriority.Send);
                    }
                    // WM_MOUSEACTIVATE and WM_POINTERACTIVATE take separate
                    // paths when Windows promotes mouse events to pointers.
                    if (message is not (0x0021 or 0x024B)) return 0;
                    handled = true;
                    return 3; // MA_NOACTIVATE / PA_NOACTIVATE, deliver the press
                });
        }
        overlay = rect;
        Title = "录制标注";
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        ShowActivated = ShowInTaskbar = CanResize = false;
        Topmost = true;
        MinHeight = MinWidth = 0;
        Width = rect.Width / scale;
        Height = rect.Height / scale;
        Background = Brushes.Transparent;
        Position = rect.Position;
        Content = new Viewbox { Stretch = Stretch.Fill, Child = board };
        board.Background = Brushes.Transparent;
        Closing += (_,e) => { if (drawing) { e.Cancel = true; ReturnToDesktop?.Invoke(); } };
    }

    internal Action? ReturnToDesktop;
    internal void SelectInline(Window controller, PinTool? next, uint argb, int width)
    {
        CancelStroke();
        drawing = next != null;
        if (next != null) tool = next.Value;
        if (monitorLayer is { } monitor)
        {
            if (!drawing && placementFailed) { Hide(); return; }
            if (!monitor.Matches(this)) throw new IOException("共享画面已变化，请使用标注面板。");
            if (drawing) placementFailed = false;
        }
        SetBrushStyle(argb,width);
        // Alpha 1 keeps blank parts of a layered window hit-testable while
        // drawing. Restore true transparency when operating the desktop.
        board.Background = drawing ? Brush.Parse("#01000000") : Brushes.Transparent;
        if (!drawing && !HasMarks && live?.Visible != true) { Hide(); return; }
        ShowInline(controller);
    }

    private void SetBrushStyle(uint argb,int width)
    {
        color = argb;
        thickness = width > 0 ? width : tool switch
        {
            PinTool.Pen => DesktopTheme.PenWidth,
            PinTool.Arrow => DesktopTheme.ArrowWidth,
            _ => DesktopTheme.BoxWidth
        };
    }

    private void ShowInline(Window controller)
    {
        bool restoreStacking = OperatingSystem.IsWindows() && !IsHitTestVisible && (drawing || HasMarks);
        IsHitTestVisible = drawing;
        bool opening = !IsVisible;
        if (!IsVisible)
        {
            if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(this, picker: true);
            if (monitorLayer?.MultipleOutputs == true) board.Opacity = 0;
            Show();
            Position = overlay.Position;
            if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(this, picker: true);
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Hide();
                throw new IOException("系统不支持透明绘制层，已改用标注面板。");
            }
        }
        try
        {
            if (monitorLayer is { } monitor)
            {
                if (opening || mappedInput != drawing)
                {
                    // Never intercept input on the output Mutter chooses
                    // before the granted monitor has been positioned.
                    if (monitor.MultipleOutputs && board.Opacity == 0)
                        PinInput.SetPassThrough(this,true);
                    else SetOverlayInput(controller);
                    mappedInput = drawing;
                    PlaceOnMonitor(controller,monitor);
                }
                return;
            }
            SetOverlayInput(controller);
            if (opening || restoreStacking) KeepControllerAccessible(controller);
        }
        catch { Hide(); throw; }
    }

    private bool clippedToController;
    internal void SetOverlayInput(Window controller)
    {
        PixelRect? clip=null;
        if (OperatingSystem.IsLinux() && RecordingHost.LocalX11)
        {
            var bounds=new PixelRect(controller.Position,PixelSize.FromSize(controller.ClientSize,controller.RenderScaling));
            var box=controller.IsVisible ? overlay.Intersect(bounds) : default;
            if (box.Width>0 && box.Height>0)
                clip=new PixelRect(box.X-overlay.X,box.Y-overlay.Y,box.Width,box.Height);
            else if (clippedToController) clip=default(PixelRect);
        }
        PinInput.SetPassThrough(this,!drawing,clip);
        clippedToController=clip is { Width:>0 };
    }

    internal void InlineHistory(bool redo) => History(redo);
    internal void InlineClear() { CancelStroke(); if (HasMarks) Commit([]); }
    internal void ReleaseOverlay() { ClearLiveCues(); drawing = false; Close(); }
}

internal sealed class RecordingInlineInk : IDisposable
{
    private readonly RecordingInkBoard overlay;
    private readonly List<Button> tools = [];
    private readonly Button undo, redo, clear, color, width;
    private readonly Border swatch = new() { Width = 14, Height = 14, CornerRadius = new(7),
        BorderThickness = new(1), BorderBrush = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    private static readonly PinTool?[] Modes = [null,PinTool.Pen,PinTool.Arrow,PinTool.Box,PinTool.Ellipse,PinTool.Number];
    private readonly uint[] colors = [DesktopTheme.InkColor,0xff7ceec0,0xffffd700,0xffffffff,0xff00bfff];
    private readonly int[] widths = [0,3,6,12];
    private int selected, shade, line;
    private readonly Window bar;
    private readonly Action<string> failed;
    private readonly bool onBoard;
    private bool blocked;
    internal Canvas Panel { get; } = new() { Height = 70, Name = "recordingInkTools" };
    internal bool Active => selected != 0;
    internal RecordingInkBoard Overlay => overlay;

    internal RecordingInlineInk(Window bar, PixelRect target, PixelSize pixels, double scale,
        Action<byte[]> publish, Action<string> failed)
        : this(bar,new RecordingInkBoard(pixels.Width,pixels.Height,publish,target,scale),failed,false) { }

    // A shared window is not a desktop rectangle. Reuse the same controls
    // and pen settings directly on its video preview, without a new overlay.
    internal RecordingInlineInk(RecordingInkBoard board) : this(board,board,_=>{},true) { }

    private RecordingInlineInk(Window bar, RecordingInkBoard surface, Action<string> failed, bool onBoard)
    {
        this.bar = bar;
        this.failed = failed;
        this.onBoard = onBoard;
        overlay = surface;
        if (onBoard) selected = 1;
        else
        {
            overlay.Error += failed;
            overlay.ReturnToDesktop = () => Choose(0);
            overlay.KeyDown += Keys;
            bar.KeyDown += Keys;
            if (OperatingSystem.IsLinux() && RecordingHost.LocalX11) bar.PositionChanged += Moved;
        }
        // Anchor each original button independently. Rounding preceding widths at
        // fractional DPI otherwise moves the last button several pixels to the right.
        Button Add(int x, int y, string id, string name, int pixels, Action action)
        {
            var button = new Button { Content = name, Width = pixels, Height = 33, Padding = new(3,0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(button,id);
            AutomationProperties.SetName(button,name);
            Canvas.SetLeft(button,x);
            Canvas.SetTop(button,y);
            Panel.Children.Add(button);
            button.Click += (_,_) => action();
            return button;
        }
        foreach (var label in new[] { "操作桌面","画笔","箭头","矩形","椭圆","序号" })
        {
            int index = tools.Count;
            string id = "ink-" + Modes[index]?.ToString().ToLowerInvariant();
            tools.Add(Add(index == 0 ? 0 : 97 + (index-1)*64,0,id,label,index == 0 ? 94 : 61,() => Choose(index)));
        }
        color = Add(0,37,"inkColor","换色",82,() => { shade = (shade+1)%colors.Length; BrushChanged(); });
        color.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { swatch, new TextBlock { Text = "换色", VerticalAlignment = VerticalAlignment.Center } } };
        width = Add(85,37,"inkWidth","默认粗细",92,() => { line = (line+1)%widths.Length; BrushChanged(); });
        undo = Add(181,37,"inkUndo","撤销",70,() => overlay.InlineHistory(false));
        redo = Add(254,37,"inkRedo","重做",70,() => overlay.InlineHistory(true));
        clear = Add(327,37,"inkClear","清空",76,overlay.InlineClear);
        overlay.Changed += Refresh;
        BrushChanged();
    }

    internal void BindMonitor(GnomeRecordingLayer monitor) => overlay.BindMonitor(monitor);

    private void Choose(int index)
    {
        if (onBoard && index == 0) { overlay.Close(); return; }
        selected = !onBoard && selected == index ? 0 : index;
        BrushChanged();
    }

    private void BrushChanged()
    {
        if (onBoard) overlay.SelectBoardBrush(Modes[selected]!.Value,colors[shade],widths[line]);
        else Refresh();
    }

    private void Refresh()
    {
        for (int i = 0; i < tools.Count; i++)
            tools[i].Classes.Set("accent", selected == i && (!onBoard || !overlay.InsertingCue));
        swatch.Background = new SolidColorBrush(Color.FromUInt32(colors[shade]));
        string label = line == 0 ? "默认粗细" : $"{widths[line]} px";
        width.Content = label;
        AutomationProperties.SetName(width,label);
        undo.IsEnabled = overlay.CanUndo;
        redo.IsEnabled = overlay.CanRedo;
        clear.IsEnabled = overlay.HasMarks;
        if (blocked || onBoard) return;
        try { overlay.SelectInline(bar,Modes[selected],colors[shade],widths[line]); }
        catch (Exception e)
        {
            tools[selected].Classes.Remove("accent");
            selected = 0;
            tools[0].Classes.Add("accent");
            overlay.Hide();
            failed(e.Message);
        }
    }

    private void Moved(object? sender, PixelPointEventArgs args)
    {
        if (!overlay.IsVisible || blocked || !bar.IsVisible) return;
        try { overlay.SetOverlayInput(bar); }
        catch (Exception e) { overlay.Hide(); failed(e.Message); }
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (blocked) return;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && selected != 0)
        {
            // A native stroke can make the Mac drawing window key. Once
            // it becomes click-through, return keyboard input to the bar.
            bool returnFocus = OperatingSystem.IsMacOS() && overlay.IsActive && bar.IsVisible;
            Choose(0);
            if (returnFocus && bar.IsVisible && !bar.IsActive) bar.Activate();
        }
        else if (RecordingInkBoard.TryHistoryKey(e, out bool redo))
            overlay.InlineHistory(redo);
        else return;
        e.Handled = true;
    }

    internal bool ShowLiveCue(PixelPoint? point, bool right, string? command) =>
        !blocked && overlay.ShowLiveCue(bar,point,right,command);

    internal void Suspend(bool value, bool keepMarks = false)
    {
        blocked = value;
        Panel.IsEnabled = !value;
        if (!value) Refresh();
        else
        {
            overlay.ClearLiveCues();
            if (!keepMarks || !overlay.HasMarks || !overlay.IsVisible) overlay.Hide();
            else if (overlay.IsHitTestVisible)
                overlay.SelectInline(bar,null,colors[shade],widths[line]);
        }
    }

    public void Dispose()
    {
        overlay.Changed -= Refresh;
        if (onBoard) return;
        bar.KeyDown -= Keys;
        bar.PositionChanged -= Moved;
        overlay.ReleaseOverlay();
    }
}
