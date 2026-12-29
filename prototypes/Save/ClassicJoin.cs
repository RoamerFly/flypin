using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using FlyPin.Core;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    private Func<FilePickerOpenOptions,string[]>? testJoinSelection;
#endif
    private bool joiningImages;
    private bool CanJoin => !closed && !pinExport && !loadingImage && !savingImage && !capturing &&
        !editingInk && !pastingImage && !CropLayer.IsVisible && !preparingPin && pinEditor == null &&
        CaptureDialog == null && IsEnabled;

    private async void JoinImages(object? sender, RoutedEventArgs e)
    {
        if (joiningImages || !CanJoin) return;
        joiningImages = true;
        try
        {
            var options = new FilePickerOpenOptions {
                Title = "打开图片 / 多图拼接", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("图片") {
                    Patterns = ["*.png","*.jpg","*.jpeg","*.bmp","*.gif","*.tif","*.tiff","*.webp"] }]
            };
            string[] paths;
#if CLASSIC_NATIVE
            if (testJoinSelection is { } pick) paths = pick(options);
            else
#endif
            {
                var chosen = await StorageProvider.OpenFilePickerAsync(options);
                try { paths = chosen.Select(f => f.TryGetLocalPath() ?? throw new IOException("请选择本地图片。")).ToArray(); }
                finally { foreach (var file in chosen) file.Dispose(); }
            }
            if (paths.Length > 0 && CanJoin) await JoinSelection(paths);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!closed) await ShowDesktopNotice(error.Message,"多图拼接"); }
        finally { joiningImages = false; }
    }

    private async Task JoinSelection(string[] paths)
    {
        var original = source;
        var dialog = JoinDirectionDialog();
        var direction = await ShowCapturableDialog<bool?>(dialog,this);
        if (direction is not bool horizontal || !CanJoin) return;
        await OpenJoinedImages(paths, horizontal, original);
    }

    private static Window JoinDirectionDialog()
    {
        var dialog = new Window { Title = "多图拼接", CanResize = false, ShowInTaskbar = false,
            Width = 410, Height = 108 + 41, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DesktopTheme.StyleDialog(dialog);
        var yes = ClassicButton("是", () => dialog.Close(false), true);
        var no = ClassicButton("否", () => dialog.Close(true));
        yes.IsDefault = no.IsCancel = true;
        yes.Width = 85;
        no.Width = 76;
        yes.Height = no.Height = 33;
        var buttons = new StackPanel { Spacing = 6, Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3,0), Children = { no, yes } };
        Grid.SetRow(buttons,1);
        var body = new Grid { Margin = new Thickness(14,8), RowDefinitions = new("*,42"),
            Children = { ClassicText("纵向拼接？选择“否”可横向拼接。"), buttons } };
        Grid.SetRow(body,1);
        dialog.Content = new Grid { RowDefinitions = new("Auto,*"), Children = { ClassicTitleStrip("多图拼接"),body } };
        return dialog;
    }

    private async Task OpenJoinedImages(string[] paths, bool horizontal, SKBitmap? original)
    {
        SKBitmap? result = await Task.Run(() => JoinOriginals(paths,horizontal));
        try
        {
            if (closed) return;
            if (!CanJoin || source != original) throw new IOException("工作台已变化，请重新拼接。");
            SetSource(result,horizontal);
            result = null;
            Stem.Text = "FlyPin_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            ActivateEditor(false);
            Report((paths.Length == 1 ? "图片" : "拼图") + "已打开，可继续标注或导出。");
        }
        finally { result?.Dispose(); }
    }

    private static void CheckJoinSize(int width,int height)
    {
        if (width > 32000 || height > 32000 || (long)width*height > 32000000)
            throw new IOException("图片总尺寸过大，请减少图片数量。单边最多 32000 像素，合计最多 3200 万像素。");
    }
    private static SKBitmap JoinOriginals(string[] paths, bool horizontal)
    {
        if (paths.Length == 0) throw new IOException("请选择图片。");
        int width = 0, height = 0;
        var parts = new List<(string Name, SKBitmap Image)>();
        var offsets = new PixelBox[paths.Length];
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                SKBitmap image;
                try { image = DesktopCapture.ReadImage(paths[i]); }
                catch (Exception error) { throw new IOException($"无法读取 {Path.GetFileName(paths[i])}。{error.Message}",error); }
                parts.Add((Path.GetFileName(paths[i]),image));
                offsets[i] = new PixelBox(horizontal ? width : 0,horizontal ? 0 : height,image.Width,image.Height);
                width = horizontal ? checked(width + image.Width) : Math.Max(width,image.Width);
                height = horizontal ? Math.Max(height,image.Height) : checked(height + image.Height);
                CheckJoinSize(width,height);
            }
            return DrawJoin(new ImageJoin(width,height,offsets),parts,false,false,default);
        }
        finally { foreach (var item in parts) item.Image.Dispose(); }
    }
}
