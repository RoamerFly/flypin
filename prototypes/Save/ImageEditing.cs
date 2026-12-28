using Avalonia;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool percent, invalidAspect;
    private SKBitmap? uncropped;
    private bool flipX, flipY;
    private sealed record EditState(SKBitmap? Crop, int Rotation, bool X, bool Y,
        decimal? Width, decimal? Height, bool Invalid, string? Info);
    private EditState? suspended;

    private void RefreshViewTools()
    {
        bool original = suspended != null;
        ViewTools.IsVisible = source != null && editableBytes == null;
        AnnotateImage.IsEnabled = !original;
        AnnotateImage.Content = editorMarks.Length == 0 ? "标注" : "改标注";
        InkCopyButton.IsVisible = !original && editorMarks.Length > 0;
        FlipTools.IsEnabled = SizeOptions.IsEnabled = SizeFields.IsEnabled = EditTools.IsEnabled = !original;
        void Select(Avalonia.Controls.Button button, bool selected)
        {
            button.Background = selected ? Avalonia.Media.Brush.Parse("#007563") : Avalonia.Media.Brushes.White;
            button.Foreground = selected ? Avalonia.Media.Brushes.White : Avalonia.Media.Brush.Parse("#15483F");
        }
        Select(ViewOriginal,original);
        Select(ViewCurrent,!original);
    }

    private void ShowOriginal(object? sender,RoutedEventArgs e)
    {
        if (source == null || suspended != null || loadingImage) return;
        CancelCrop();
        suspended = new(uncropped == null ? null : source,rotation,flipX,flipY,
            PixelsWide.Value,PixelsHigh.Value,invalidAspect,Info.Text);
        source = uncropped ?? source;
        uncropped = null;
        flipX = flipY = false;
        rotation = 0;
        Info.Text = $"原图   {source.Width} × {source.Height} px";
        RefreshViewTools();
        SetSize(source.Width,source.Height);
    }

    private void ShowCurrent(object? sender,RoutedEventArgs e)
    {
        if (suspended is not { } state || loadingImage) return;
        suspended = null;
        if (state.Crop != null)
        {
            uncropped = source;
            source = state.Crop;
        }
        (rotation,flipX,flipY) = (state.Rotation,state.X,state.Y);
        Info.Text = state.Info;
        RefreshViewTools();
        adjusting = true;
        try
        {
            PixelsWide.Value = state.Width;
            PixelsHigh.Value = state.Height;
            invalidAspect = state.Invalid;
        }
        finally { adjusting = false; }
        UpdatePreview();
    }

    private void FlipHorizontal(object? sender,RoutedEventArgs e) => Flip(true);
    private void FlipVertical(object? sender,RoutedEventArgs e) => Flip(false);

    private void Flip(bool horizontal)
    {
        if (source == null || suspended != null || loadingImage) return;
        if (classicImageSave) CaptureSaveOriginal();
        if (horizontal) flipX = !flipX;
        else flipY = !flipY;
        if (classicImageSave) ResetSaveTransform();
        else UpdatePreview();
    }

    private (int Width, int Height) OutputSize()
    {
        int Convert(decimal? input, int original)
        {
            decimal value = input ?? (percent ? 100 : original);
            decimal pixels = percent ? original * value / 100 : value;
            return (int)Math.Clamp(Math.Round(pixels), 1m, classicImageSave ? SaveEdgeLimit + 1m : 32769m);
        }
        return (Convert(PixelsWide.Value, OriginalWidth), Convert(PixelsHigh.Value, OriginalHeight));
    }

    private void SwitchUnits()
    {
        if (adjusting || percent == (Units.SelectedIndex == 1)) return;
        if (classicImageSave)
        {
            percent = Units.SelectedIndex == 1;
            if (source != null) SetSize(OriginalWidth,OriginalHeight);
            return;
        }
        if (invalidAspect)
        {
            Units.SelectedIndex = percent ? 1 : 0;
            return;
        }
        var size = source == null ? (Width: 1, Height: 1) : OutputSize();
        if (size.Width > 32768 || size.Height > 32768)
        {
            Units.SelectedIndex = percent ? 1 : 0;
            Report("请先将单边尺寸调整到 32768 像素以内。");
            return;
        }
        percent = Units.SelectedIndex == 1;
        adjusting = true;
        try
        {
            foreach (var field in new[] { PixelsWide, PixelsHigh })
            {
                field.Minimum = percent ? .001m : 1;
                field.Maximum = percent ? 3276800 : 32768;
                field.FormatString = percent ? "0.###" : "0";
            }
        }
        finally { adjusting = false; }
        if (source != null) SetSize(size.Width, size.Height);
    }

    private void SizeChangedByUser(bool byWidth)
    {
        if (adjusting || source == null) return;
        invalidAspect = false;
        if (Locked.IsChecked == true && PixelsWide.Value.HasValue && PixelsHigh.Value.HasValue)
        {
            decimal w = PixelsWide.Value.Value, h = PixelsHigh.Value.Value;
            if (byWidth) h = percent ? w : Math.Max(1, Math.Round(w * OriginalHeight / OriginalWidth));
            else w = percent ? h : Math.Max(1, Math.Round(h * OriginalWidth / OriginalHeight));
            if (classicImageSave)
            {
                w = Math.Min(SaveEdgeLimit,w);
                h = Math.Min(SaveEdgeLimit,h);
            }
            else if (!percent && Math.Max(w,h) > 32768)
            {
                invalidAspect = true;
                UpdatePreview();
                return;
            }
            SetInputs(w, h);
        }
        else UpdatePreview();
    }

    private void SetInputs(decimal w, decimal h)
    {
        adjusting = true;
        invalidAspect = false;
        try { PixelsWide.Value = w; PixelsHigh.Value = h; }
        finally { adjusting = false; }
        UpdatePreview();
    }

    private void SetSize(int w, int h)
    {
        if (percent) SetInputs(Math.Round(100m * w / OriginalWidth, 3), Math.Round(100m * h / OriginalHeight, 3));
        else SetInputs(w, h);
    }

    private void HalfSize(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        if (percent) SetInputs(50, 50);
        else SetSize(Math.Max(1, OriginalWidth/2), Math.Max(1, OriginalHeight/2));
    }

    private void ResetSize(object? sender, RoutedEventArgs e)
    {
        if (source == null || suspended != null || loadingImage) return;
        if (classicImageSave) { RestoreSaveImage(); return; }
        ResetEditorInk();
        RefreshViewTools();
        if (uncropped != null)
        {
            source.Dispose();
            source = uncropped;
            uncropped = null;
        }
        rotation = 0;
        flipX = flipY = false;
        Info.Text = $"原图   {source.Width} × {source.Height} px";
        SetSize(OriginalWidth, OriginalHeight);
    }

    private void Rotate(object? sender, RoutedEventArgs e)
    {
        if (source == null) return;
        if (invalidAspect && !classicImageSave) return;
        if (classicImageSave) CaptureSaveOriginal();
        (flipX,flipY) = (flipY,flipX);
        rotation = (rotation + 1) % 4;
        if (classicImageSave) { ResetSaveTransform(); return; }
        SetInputs(PixelsHigh.Value ?? (percent ? 100 : OriginalWidth),
            PixelsWide.Value ?? (percent ? 100 : OriginalHeight));
    }

    private void ToggleCrop(object? sender, RoutedEventArgs e)
    {
        if (classicImageSave) { ToggleClassicCrop(); return; }
        if (CropLayer.IsVisible) { CancelCrop(); return; }
        if (loadingImage || source == null || preview == null || encoded == null)
        {
            Report("请先打开图片并检查输出尺寸。");
            return;
        }
        ZoomPreview(null);
        ZoomBar.IsEnabled = false;
        var displayed = Preview.Source as Avalonia.Media.Imaging.Bitmap ?? preview;
        CropLayer.Children.Add(new RegionPicker(displayed, ApplyCrop, new PixelSize(OriginalWidth, OriginalHeight)));
        CropLayer.IsVisible = true;
        Crop.Content = "取消";
        Save.IsEnabled = false;
    }

    private void CancelCrop()
    {
        if (!CropLayer.IsVisible) return;
        CropLayer.IsVisible = false;
        ZoomBar.IsEnabled = true;
        CropLayer.Children.Clear();
        saveCrop = null;
        if (classicImageSave) UpdateSaveInfo();
        Crop.Content = "裁剪";
        Save.IsEnabled = encoded != null;
    }

    private void ApplyCrop(PixelRect area)
    {
        if (!CropLayer.IsVisible || source == null) return;
        CancelCrop();
        // Map the oriented source rectangle back before extracting pixels.
        int w = source.Width, h = source.Height;
        area = new PixelRect(flipX ? OriginalWidth-area.Right : area.X,
            flipY ? OriginalHeight-area.Bottom : area.Y,area.Width,area.Height);
        var rect = rotation switch
        {
            1 => new SKRectI(area.Y, h-area.Right, area.Bottom, h-area.X),
            2 => new SKRectI(w-area.Right, h-area.Bottom, w-area.X, h-area.Y),
            3 => new SKRectI(w-area.Bottom, area.X, w-area.Y, area.Right),
            _ => new SKRectI(area.X, area.Y, area.Right, area.Bottom)
        };
        var cropped = new SKBitmap();
        if (!source.ExtractSubset(cropped, rect))
        {
            cropped.Dispose();
            Report("无法裁剪，请重新选择区域。");
            return;
        }
        rawCrop = new PinCrop((rawCrop?.X ?? 0) + rect.Left, (rawCrop?.Y ?? 0) + rect.Top,
            rect.Width, rect.Height);
        if (uncropped == null) uncropped = source;
        else source.Dispose();
        source = cropped;
        Info.Text = $"裁剪   {OriginalWidth} × {OriginalHeight} px";
        if (classicImageSave) ResetSaveTransform();
        else SetSize(OriginalWidth, OriginalHeight);
    }
}
