using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace FlyPin.Desktop;

internal enum PinOutput { View, Original, Layers }

internal sealed partial class PinWindow
{
    internal Action<PinWindow,PinOutput>? ExportPin;
    private double? documentZoom;

    private void AddExports(List<MenuItem> menu, MenuItem more)
    {
        MenuItem Output(string title,PinOutput mode)
        {
            var item = new MenuItem { Header = title };
            item.InputGesture = new KeyGesture(mode switch {
                PinOutput.Original => Key.O, PinOutput.Layers => Key.E, _ => Key.S
            },mode == PinOutput.View ? DesktopKeys.Primary : DesktopKeys.Primary|KeyModifiers.Alt);
            item.Click += (_,_) => ExportPin?.Invoke(this,mode);
            return item;
        }
        menu.Add(Output("当前图像另存为…", PinOutput.View));
        var quick = new MenuItem { Header = "快速保存", InputGesture = new KeyGesture(Key.S,DesktopKeys.Primary|KeyModifiers.Shift) };
        quick.Click += (_,_) => QuickPin?.Invoke(this);
        more.Items.Add(quick);
        var print = new MenuItem { Header = "打印…", InputGesture = new KeyGesture(Key.P, DesktopKeys.Primary) };
        print.Click += (_,_) => SessionOwner?.PrintPin(this);
        more.Items.Add(print);
        more.Items.Add(pass);
        more.Items.Add(new Separator());
        if (effectsMenu != null && paths == null)
        {
            var raw = new MenuItem { Header = "复制原图" };
            raw.Click += async (_, _) =>
            {
                try
                {
                    if (!EnsureCardPixels()) return;
                    await photo.Copy(this, Png(true));
                    report("已复制原图。");
                }
                catch (Exception error) { report(error.Message); }
            };
            effectsMenu.Items.Add(new Separator());
            effectsMenu.Items.Add(raw);
            effectsMenu.Items.Add(Output("原图另存为…", PinOutput.Original));
            var actual = new MenuItem { Header = "原始大小" };
            actual.Click += (_,_) => ResizeTo(1 / RenderScaling);
            toggleView.Click += (_,_) => ToggleOriginalView();
            effectsMenu.Items.Add(actual);
            effectsMenu.Items.Add(toggleView);
            if (original == null)
            {
                layerOutput = Output("保存可编辑副本…", PinOutput.Layers);
                more.Items.Add(layerOutput);
            }
        }
        menu.Add(more);
    }

    private byte[] CardSnapshot(PixelSize size)
    {
        // A page change can be followed by Ctrl+S before the next layout pass.
        UpdateLayout();
        if (Content is not Border { Child: Control body } || body.Bounds.Width <= 0 || body.Bounds.Height <= 0)
            throw new IOException("贴图内容尚未就绪。");
        using var image = new RenderTargetBitmap(size, new Vector(96 * size.Width / body.Bounds.Width, 96 * size.Height / body.Bounds.Height));
        image.Render(body);
        using var output = new MemoryStream();
        image.Save(output, new PngBitmapEncoderOptions());
        return output.ToArray();
    }

    internal (byte[] Png,PinDocument? Layers,PixelSize Size) ExportSnapshot(PinOutput mode)
    {
        if (original != null && mode == PinOutput.Original && !EnsureCardPixels())
            throw new IOException("文字贴图尚未就绪。");
        if (bitmap == null && mode != PinOutput.View || pen != null || cropping != null)
            throw new IOException("请先结束绘制或裁剪。");
        if (mode == PinOutput.Layers && (IsLive || animation != null || original != null))
            throw new IOException("请先定格画面，再保存可编辑副本。");
        var size = mode == PinOutput.Original ? bitmap!.PixelSize : SnapshotSize;
        if (mode == PinOutput.View)
            size = new PixelSize(Math.Max(1,(int)Math.Round(size.Width*zoom*RenderScaling)),
                Math.Max(1,(int)Math.Round(size.Height*zoom*RenderScaling)));
        DesktopCapture.CheckImageSize(size.Width,size.Height);
        var layers = mode == PinOutput.Layers ?
            new PinDocument(Png(true),marks.ToArray(),inkHidden,effects,zoom) : null;
        // Live card controls render at the requested size already, but like
        // image pins still need their window opacity applied to the output.
        byte[] png = bitmap == null ? CardSnapshot(size) : Png(mode == PinOutput.Original);
        if (mode == PinOutput.View && (normalOpacity < 1 || bitmap != null && size!=SnapshotSize))
        {
            // Snapshot() in 1.0.1 uses the displayed physical size, opacity and
            // nearest-neighbour sampling for copy, save, quick save and print.
            using var image = SKImage.FromEncodedData(png) ?? throw new IOException("无法读取贴图。");
            using var view = new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * normalOpacity)), BlendMode = SKBlendMode.Src };
            using (var canvas = new SKCanvas(view))
                canvas.DrawImage(image,new SKRect(0,0,size.Width,size.Height),new SKSamplingOptions(SKFilterMode.Nearest),paint);
            png = EditorInkRenderer.Png(view);
        }
        return (png,layers,size);
    }
}

public partial class SaveWindow
{
    private SaveWindow? pinEditor;
    private bool pinExport;
    private byte[]? editableBytes;
    private string? exportedPath;
    private bool preparingPin;

    internal async void PrintPin(PinWindow pin)
    {
        if (closed || capturing || savingImage || CaptureDialog != null || !IsEnabled) return;
        try
        {
            var (png, _, size) = pin.ExportSnapshot(PinOutput.View);
            using var frame = SKBitmap.Decode(png) ?? throw new IOException("无法读取贴图。");
            using var sheet = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(sheet))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(frame, new SKRect(0,0,size.Width,size.Height));
            }
            sheet.SetImmutable();
            await PrintDirect(sheet, pin);
        }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async void ExportFromPin(PinWindow pin,PinOutput mode)
    {
        if (pinEditor != null) { pinEditor.Activate(); return; }
        if (preparingPin || closed || savingImage || capturing || CaptureDialog != null || !IsEnabled) return;
        preparingPin = true;
        try
        {
            var (png,layers,size) = pin.ExportSnapshot(mode);
            pin.Archive?.SavePng(ArchiveTrigger.Save, png);
            byte[]? archive = layers == null ? null : await Task.Run(() => LegacyReview.EncodePin(png,layers));
            if (closed || !pin.IsVisible || savingImage || capturing || CaptureDialog != null || !IsEnabled) return;
            var editor = new SaveWindow { pinExport = true, Topmost = true, editableBytes = archive,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            pinEditor = editor;
            editor.PreparePinExport(mode,png,size);
            if (mode != PinOutput.Layers) editor.ConfigureImageSave();
            await ShowSaveDialog(editor, pin);
            if (!closed)
            {
                history = ImageSaveHistory.Load();
                RefreshPlaces();
                UpdateFavorite();
                if (editor.exportedPath is string path) Report("已保存   "+Path.GetFileName(path));
            }
        }
        catch (Exception error)
        {
            pinEditor?.Close();
            if (!closed) Report("贴图导出失败。"+error.Message);
        }
        finally { pinEditor = null; preparingPin = false; }
    }

    private void CancelPinExport(object? sender,Avalonia.Interactivity.RoutedEventArgs e) => Close();

    private void PreparePinExport(PinOutput mode,byte[] png,PixelSize size)
    {
        string title = mode switch {
            PinOutput.Original => "贴图原图", PinOutput.View => "贴图", _ => "可编辑贴图"
        };
        Title = "另存为 · "+title;
        EditorHeading.Text = title;
        SourceActions.IsVisible = DesktopActions.IsVisible = CopyCommand.IsVisible = WindowSharing.IsVisible = false;
        GlobalF1.IsVisible = PauseFullscreen.IsVisible = false;
        CancelExport.IsVisible = true;
        Save.ContextMenu = null;
        ToolTip.SetTip(Save,$"{DesktopKeys.Label}+S 保存，Esc 取消");
        Stem.Text = mode == PinOutput.Layers ? title+"_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") : title;
        if (mode == PinOutput.Layers)
        {
            Format.SelectedIndex = 0;
            LayerNotice.IsVisible = PinExtension.IsVisible = true;
            Format.IsVisible = SizeOptions.IsVisible = SizeFields.IsVisible = EditTools.IsVisible = false;
        }
        SetSource(SKBitmap.Decode(png) ?? throw new IOException("无法读取贴图。"));
        if (mode == PinOutput.View)
        {
            ViewOriginal.Content = "初始视图";
            ToolTip.SetTip(ViewOriginal,"按贴图处理后的完整分辨率输出，不含本窗口的新编辑");
        }
        if (mode == PinOutput.Layers) ViewTools.IsVisible = false;
        else if (size.Width != OriginalWidth || size.Height != OriginalHeight) SetSize(size.Width,size.Height);
    }
}
