using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;

namespace FlyPin.Desktop;

internal enum PinOutput { View, Original, Layers }

internal sealed partial class PinWindow
{
    internal Action<PinWindow,PinOutput>? ExportPin;
    private double? documentZoom;

    private void AddExports(List<MenuItem> menu)
    {
        var output = new MenuItem { Header = "保存图片" };
        void Add(string title,PinOutput mode)
        {
            var item = new MenuItem { Header = title };
            item.InputGesture = new KeyGesture(mode switch {
                PinOutput.Original => Key.O, PinOutput.Layers => Key.E, _ => Key.S
            },KeyModifiers.Control|KeyModifiers.Alt);
            item.Click += (_,_) => ExportPin?.Invoke(this,mode);
            output.Items.Add(item);
        }
        Add("当前视图另存为…",PinOutput.View);
        Add("原图另存为…",PinOutput.Original);
        Add("保存可编辑副本…",PinOutput.Layers);
        var quick = new MenuItem { Header = "快速保存", InputGesture = new KeyGesture(Key.S,KeyModifiers.Control|KeyModifiers.Shift) };
        quick.Click += (_,_) => QuickPin?.Invoke(this);
        output.Items.Add(quick);
        menu.Add(output);
    }

    internal (byte[] Png,PinDocument? Layers,PixelSize Size) ExportSnapshot(PinOutput mode)
    {
        if (bitmap == null || pen != null || cropping != null)
            throw new IOException("请先结束绘制或裁剪。");
        if (mode == PinOutput.Layers && (IsLive || animation != null))
            throw new IOException("请先定格画面，再保存可编辑副本。");
        var size = mode == PinOutput.Original ? bitmap.PixelSize : SnapshotSize;
        if (mode == PinOutput.View)
            size = new PixelSize(Math.Max(1,(int)Math.Round(size.Width*zoom)),
                Math.Max(1,(int)Math.Round(size.Height*zoom)));
        DesktopCapture.CheckImageSize(size.Width,size.Height);
        var layers = mode == PinOutput.Layers ?
            new PinDocument(Png(true),marks.ToArray(),inkHidden,effects,zoom) : null;
        return (Png(mode == PinOutput.Original),layers,size);
    }
}

public partial class SaveWindow
{
    private SaveWindow? pinEditor;
    private bool pinExport;
    private byte[]? editableBytes;
    private string? exportedPath;
    private bool preparingPin;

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
            await ShowSaveDialog(editor, this);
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
            PinOutput.Original => "贴图原图", PinOutput.View => "贴图当前视图", _ => "可编辑贴图"
        };
        Title = "另存为 · "+title;
        EditorHeading.Text = title;
        SourceActions.IsVisible = DesktopActions.IsVisible = CopyCommand.IsVisible = WindowSharing.IsVisible = false;
        GlobalF1.IsVisible = PauseFullscreen.IsVisible = false;
        CancelExport.IsVisible = true;
        Save.ContextMenu = null;
        ToolTip.SetTip(Save,"Ctrl+S 保存，Esc 取消");
        Stem.Text = title+"_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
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
