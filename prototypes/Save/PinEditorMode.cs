using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private bool editingForSave;
    private TextBlock? editorNotice;

    private void ReportInk(string message)
    {
        if (editorNotice != null) editorNotice.Text = message;
        else report(message);
    }

    private bool ValidEditorMarks(PinMark[] value) => bitmap != null &&
        FlyPin.Core.AnnotationData.ValidLayers(value, bitmap.PixelSize.Width, bitmap.PixelSize.Height);

    // A fresh window owns the original bitmap. Never register this window in
    // the pin session or flatten the preview into the caller's editable data.
    internal async Task<PinMark[]?> EditForSave(SaveWindow owner, PinMark[] initial, PinTransform view)
    {
        if (editingForSave || exiting || IsVisible || persisted || SessionOwner != null ||
            bitmap == null || animation != null || IsLive || picture == null || Content is not Border canvas)
            throw new InvalidOperationException("请使用独立的图片副本打开标注窗口。");
        editingForSave = ephemeral = true;
        try
        {
            if (!ValidEditorMarks(initial) || view is not { Rotation: >= 0 and <= 3, Brightness: >= -10 and <= 10 } ||
                view.Crop is { } crop && !crop.Fits(view.Oriented(bitmap.PixelSize)))
                throw new InvalidDataException("原图、裁剪范围或标注数据无效。");
            CheckInkSize(initial);
            SetEffects(view);
            if (initial.Length > 0)
            {
                // Renumber replaces entries, so use our own array even if
                // the user ultimately cancels. Point edits use copy-on-write.
                var layers = initial.ToArray();
                PinMark.Renumber(layers);
                PaintInk(layers, false);
            }

            Title = "FlyPin · 标注图片";
            WindowDecorations = WindowDecorations.Full;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            TransparencyLevelHint = [WindowTransparencyLevel.None];
            ClearValue(BackgroundProperty);
            CanResize = true;
            Topmost = owner.Topmost;
            var size = SnapshotSize;
            var display = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
            double dpi = display?.Scaling ?? owner.RenderScaling;
            double availableWidth = display == null ? 1120 : display.WorkingArea.Width / dpi * .94;
            double availableHeight = display == null ? 820 : display.WorkingArea.Height / dpi * .9;
            MinWidth = Math.Min(520, availableWidth);
            MinHeight = Math.Min(380, availableHeight);
            Width = Math.Min(availableWidth, Math.Max(810, size.Width / dpi + 48));
            Height = Math.Min(availableHeight, Math.Max(520, size.Height / dpi + 200));

            // Keep the image, its pointer handlers and draft layer together.
            // The normal pin popup would cover small crops or scroll offscreen.
            canvas.ContextMenu = null;
            Content = null;
            canvas.BorderThickness = new Thickness(0);
            canvas.HorizontalAlignment = HorizontalAlignment.Center;
            canvas.VerticalAlignment = VerticalAlignment.Center;
            canvas.Cursor = new Cursor(StandardCursorType.Cross);
            Content = BuildSaveEditor(canvas, size);
            Opened += (_, _) => Focus();
            return await owner.ShowCapturableDialog<PinMark[]?>(this, owner);
        }
        finally
        {
            // Also release the owned source and transformed bitmap when
            // restoring a layer or opening the modal fails before ShowDialog.
            if (!exiting) Close();
        }
    }

    private Control BuildSaveEditor(Border canvas, PixelSize size)
    {
        var viewer = new ScrollViewer { Content = canvas, Background = Brush.Parse("#202F35"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var percent = new TextBlock { MinWidth = 54, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        bool fitting = true;
        void Scale(double? factor = null)
        {
            if (exiting || pen != null) return;
            fitting = !factor.HasValue;
            double w = viewer.Bounds.Width > 2 ? viewer.Bounds.Width : Width - 24;
            double h = viewer.Bounds.Height > 2 ? viewer.Bounds.Height : Height - 200;
            double fit = Math.Min(Math.Max(1, w - 2) / size.Width, Math.Max(1, h - 2) / size.Height);
            zoom = Math.Clamp(factor ?? fit, Math.Min(fit, .05), 8);
            canvas.Width = Math.Max(1, size.Width * zoom);
            canvas.Height = Math.Max(1, size.Height * zoom);
            percent.Text = $"{zoom * RenderScaling * 100:0.#}%";
            if (fitting) viewer.Offset = default;
            preview?.InvalidateVisual();
        }
        viewer.SizeChanged += (_, _) => { if (fitting) Scale(); };
        ScalingChanged += (_, _) => Scale(fitting ? null : zoom);
        viewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || e.Delta.Y == 0) return;
            Scale(zoom * Math.Pow(1.2, e.Delta.Y));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Scale();

        Button Action(string label, System.Action run)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => { run(); if (!exiting) Focus(); };
            return button;
        }
        var zoomBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = {
            Action("适合窗口", () => Scale()), Action("100%", () => Scale(1 / RenderScaling)),
            Action("−", () => Scale(zoom / 1.25)), percent, Action("+", () => Scale(zoom * 1.25))
        } };
        var cancel = Action("取消", () => Close());
        var accept = Action("完成标注", FinishSaveEditor);
        accept.Classes.Add("accent");
        ToolTip.SetTip(cancel, "放弃本次修改  Esc");
        ToolTip.SetTip(accept, OperatingSystem.IsMacOS() ? "完成标注  Cmd+Enter" : "完成标注  Ctrl+Enter");
        var footer = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8,
            Children = { zoomBar, cancel, accept } };
        Grid.SetColumn(cancel, 1);
        Grid.SetColumn(accept, 2);
        var toolbar = new ScrollViewer { Content = InkBar(), MaxHeight = 142,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        editorNotice = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 44,
            Text = "在图片上拖动绘制。滚轮浏览长图，按住 Ctrl 滚轮缩放。完成后返回保存窗口。" };
        var body = new Grid { Margin = new Thickness(12), RowDefinitions = new("*,Auto,Auto,Auto"),
            RowSpacing = 8, Children = { viewer, toolbar, editorNotice, footer } };
        Grid.SetRow(toolbar, 1);
        Grid.SetRow(editorNotice, 2);
        Grid.SetRow(footer, 3);
        return body;
    }

    private void FinishSaveEditor()
    {
        if (exiting || pen != null || !IsEnabled || OwnedWindows.Any(w => w.IsVisible)) return;
        if (vertices.Count == 1)
        {
            ReportInk("折线或曲线至少需要两个点。请继续绘制或按 Esc 取消这一笔。");
            return;
        }
        if (vertices.Count > 1)
        {
            var before = marks;
            FinishNodes();
            if (before == marks) return;
        }
        Close(marks.ToArray());
    }

    private void HandleSaveEditorKey(KeyEventArgs e)
    {
        e.Handled = true;
        if (exiting || !IsEnabled) return;
        if (e.Key == Key.Escape)
        {
            if (pen != null || vertices.Count != 0) CancelStroke();
            else Close();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            FinishSaveEditor();
        else InkKey(e);
    }
}
