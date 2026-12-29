using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private bool confirmingDiscard;

    internal async void RequestDiscard()
    {
        if (confirmingDiscard || exiting || !IsVisible || !IsEnabled || WindowState == WindowState.Minimized) return;
        if (locked) { report("贴图已锁定，请先解除锁定。"); return; }
        confirmingDiscard = true;
        try
        {
            var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
            var discard = new Button { Content = "销毁", Foreground = Brush.Parse("#AD3728") };
            var dialog = new Window
            {
                Title = "销毁贴图", Width = 380, CanResize = false, SizeToContent = SizeToContent.Height,
                Topmost = Topmost, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel { Margin = new Thickness(22), Spacing = 14, Children = {
                    new TextBlock { Text = "销毁这张贴图？", FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock { TextWrapping = TextWrapping.Wrap,
                        Text = "销毁后无法从“最近关闭”找回这张贴图，重启后也不会恢复。原始文件和截图历史会保留。" },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10, Children = { cancel, discard } }
                } }
            };
            bool abandoned = false;
            void OwnerChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
            {
                if ((args.Property == IsVisibleProperty && !IsVisible) ||
                    (args.Property == WindowStateProperty && WindowState == WindowState.Minimized))
                {
                    // Hiding and immediately revealing a group must not revive a pending confirmation.
                    abandoned = true;
                    Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(false); });
                }
            }
            dialog.Opened += (_, _) => Dispatcher.UIThread.Post(() => {
                if (dialog.IsVisible && dialog.IsActive && !abandoned) cancel.Focus();
            }, DispatcherPriority.Input);
            dialog.Activated += (_, _) => {
                // F1 can temporarily prevent closing while the selection is active.
                if (abandoned) Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(false); });
            };
            cancel.Click += (_, _) => dialog.Close(false);
            discard.Click += (_, _) => dialog.Close(!abandoned);
            var editor = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as SaveWindow;
            bool confirmed;
            PropertyChanged += OwnerChanged;
            try
            {
                confirmed = editor == null ? await dialog.ShowDialog<bool>(this)
                    : await editor.ShowSettingsDialog(dialog, this);
            }
            finally { PropertyChanged -= OwnerChanged; }
            if (abandoned || exiting || !IsVisible || WindowState == WindowState.Minimized) return;
            if (confirmed && !locked && DiscardPermanently()) return;
            if (IsActive && IsEnabled) Focus();
        }
        catch (Exception error) { if (!exiting && IsVisible) report("无法销毁贴图。" + error.Message); }
        finally { confirmingDiscard = false; }
    }

    private static readonly JsonSerializerOptions ReopenJson = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static void ValidateReopenData(ReopenData record)
    {
        if (record.Placement is not { Length: > 0 and <= 4096 } || record.Ink is { Length: 0 or > MaxInkBytes })
            throw new InvalidDataException("贴图布局或标注记录大小异常。");
        Layout? layout;
        InkData? ink;
        try
        {
            layout = JsonSerializer.Deserialize<Layout>(record.Placement, ReopenJson);
            ink = record.Ink == null ? null : JsonSerializer.Deserialize<InkData>(record.Ink, ReopenJson);
        }
        catch (JsonException e) { throw new InvalidDataException("贴图布局或标注记录损坏。", e); }

        if (layout == null || !double.IsFinite(layout.Scale) || layout.Scale is <= 0 or > 8 ||
            !double.IsFinite(layout.Opacity) || layout.Opacity is < .1 or > 1 ||
            layout.Title != CleanTitle(layout.Title) || layout.GroupHidden ||
            layout.Groups is { } groups && (groups.Length > 12 || !groups.All(GroupName) ||
                groups.Distinct(StringComparer.Ordinal).Count() != groups.Length))
            throw new InvalidDataException("贴图外观或组名无效。");
        if (layout.Selected < 0 || layout.Selected >= (record.Files?.Length ?? 1) ||
            layout.PausedFrame is int index && (!record.Gif || index < 0))
            throw new InvalidDataException("贴图选中项或动图帧号超出范围。");
        if (layout.Effects is not { Rotation: >= 0 and <= 3, Brightness: >= -10 and <= 10 } ||
            record.Pixels == null && record.Text == null && layout.Effects != default ||
            record.Ink != null && (ink == null || record.Pixels == null || record.Gif))
            throw new InvalidDataException("贴图效果、标注与内容不匹配。");

        // Card dimensions depend on the fonts available when reopened.
        // Display checks the crop against the newly rendered text bitmap.
        if (record.Text != null)
        {
            if (layout.Effects.Crop is { } textCrop && !textCrop.Fits(new PixelSize(32768,32768)))
                throw new InvalidDataException("贴图裁剪区域超出范围。");
            return;
        }
        // Only consult image metadata when a layout field needs bounds. Marks
        // refer to the original bitmap, while crop coordinates follow rotation.
        if (layout.Effects.Crop == null && ink == null && layout.PausedFrame == null) return;
        if (record.Pixels == null) throw new InvalidDataException("缺少贴图图像。");
        using var codec = SKCodec.Create(new MemoryStream(record.Pixels, writable: false))
            ?? throw new InvalidDataException("无法读取贴图图像信息。");
        var size = new PixelSize(codec.Info.Width, codec.Info.Height);
        if (layout.PausedFrame is int frameIndex && frameIndex >= codec.FrameCount ||
            layout.Effects.Crop is { } crop && !crop.Fits(layout.Effects.Oriented(size)) ||
            ink != null && !FlyPin.Core.AnnotationData.ValidLayers(ink.Marks, size.Width, size.Height))
            throw new InvalidDataException("贴图帧号、裁剪区域或标注超出范围。");
    }
}
