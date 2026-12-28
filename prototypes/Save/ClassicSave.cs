using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private void ConfigureImageSave()
    {
        Title = "保存图片";
        MinWidth = 920; MinHeight = 650; Width = 1060; Height = 720;
        var shell = new Grid { Margin = new Thickness(20), ColumnDefinitions = new("*,350"), ColumnSpacing = 20 };
        var left = Place(shell, new Grid { RowDefinitions = new("*,46,28") });
        Place(left, PreviewArea);
        PreviewArea.Bind(Panel.BackgroundProperty, PreviewArea.GetResourceObservable("FlyPinField"));
        var tools = Place(left, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
            Margin = new Thickness(3,5,0,0) }, row: 1);
        void AddTool(string name, Action click)
        {
            var tool = ClassicButton(name, click);
            tool.MinWidth = 72;
            tools.Children.Add(tool);
        }
        AddTool("右转", () => Rotate(this, new RoutedEventArgs()));
        AddTool("翻转", () => FlipHorizontal(this, new RoutedEventArgs()));
        EditTools.Children.Remove(Crop);
        Crop.MinWidth = 72; Crop.Margin = new Thickness(0); Crop.VerticalAlignment = VerticalAlignment.Center;
        tools.Children.Add(Crop);
        AddTool("还原", () => ResetSize(this, new RoutedEventArgs()));
        AddTool("适应窗口", () => ZoomPreview(null));
        var info = Place(left, new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 10 }, row: 2);
        Place(info, Info);
        Place(info, Estimate, 1);
        Place(info, ClassicText("滚轮缩放预览"), 2);
        var right = Place(shell, new Grid { Margin = new Thickness(4,0), RowSpacing = 7,
            RowDefinitions = new("22,38,66,22,38,22,38,34,36,*,40,30") }, 1);
        Place(right, ClassicText("保存路径"));
        var path = Place(right, new Grid { ColumnDefinitions = new("*,65"), ColumnSpacing = 6 }, row: 1);
        Folder.Margin = new(0);
        Place(path, Folder);
        Place(path, ClassicButton("更改", () => ChooseFolder(this, new RoutedEventArgs())), 1);
        savePlaces = new WrapPanel { Orientation = Orientation.Horizontal };
        Place(right, new ScrollViewer { Content = savePlaces }, row: 2);
        UpdatePlaceButtons();
        Place(right, ClassicText("文件名与格式"), row: 3);
        var file = Place(right, new Grid { ColumnDefinitions = new("*,102"), ColumnSpacing = 6 }, row: 4);
        Stem.Margin = new(0);
        Place(file, Stem);
        Place(file, Format, 1);
        Place(right, ClassicText("调整大小（宽 × 高）"), row: 5);
        var dimensions = Place(right, new Grid { ColumnDefinitions = new("*,*,94"), ColumnSpacing = 6 }, row: 6);
        Place(dimensions, PixelsWide);
        Place(dimensions, PixelsHigh, 1);
        Units.Margin = new(0);
        Place(dimensions, Units, 2);
        Place(right, Locked, row: 7);
        var quality = Place(right, new Grid { ColumnDefinitions = new("78,98,*") }, row: 8);
        Place(quality, ClassicText("JPEG 质量"));
        Place(quality, JpegQuality, 1);
        JpegQuality.Width = 98;
        JpegQuality.IsEnabled = Format.SelectedIndex == 1;
        Format.SelectionChanged += (_, _) => JpegQuality.IsEnabled = Format.SelectedIndex == 1;
        var feedback = Place(right, new Grid { RowDefinitions = new("*,Auto,Auto") }, row: 9);
        Place(feedback, Message);
        Message.VerticalAlignment = VerticalAlignment.Center;
        Place(feedback, Relink, row: 1);
        Place(feedback, UndoRelink, row: 2);
        Place(right, Save, row: 10);
        Save.Content = "保存图片"; Save.Height = 40; Save.CornerRadius = new(11);
        Save.Bind(BackgroundProperty, Save.GetResourceObservable("FlyPinMint"));
        Save.Bind(ForegroundProperty, Save.GetResourceObservable("FlyPinAccentText"));
        Save.ContextMenu = null;
        ToolTip.SetTip(Save, "保存图片    Ctrl+S");
        Place(right, CancelExport, row: 11);
        CancelExport.IsVisible = true;
        CancelExport.HorizontalAlignment = HorizontalAlignment.Stretch;
        CancelExport.Padding = new(6,2);
        CancelExport.IsCancel = true;
        SourceActions.IsVisible = DesktopActions.IsVisible = false;
        Content = shell;
        Opened += (_, _) => { Stem.Focus(); Stem.SelectAll(); };
        Stem.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || !Save.IsEnabled) return;
            e.Handled = true;
            SaveImage(this, e);
        };
    }

    private void UpdatePlaceButtons()
    {
        if (savePlaces == null) return;
        savePlaces.Children.Clear();
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var paths = new[] { desktop }.Concat(history.Favorites.Select(ResolvePlace))
            .Concat(history.Recent.Select(ResolvePlace)).Where(Path.IsPathFullyQualified).Distinct(FolderComparer);
        foreach (var path in paths.Take(8))
        {
            var name = FolderComparer.Equals(path,desktop) ? "桌面" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var button = ClassicButton(string.IsNullOrEmpty(name) ? path : name, () => Folder.Text = path);
            button.MaxWidth = 160; button.MinWidth = 72; button.Margin = new(3,2);
            ToolTip.SetTip(button, path);
            var remove = new MenuItem { Header = "整理收藏…" };
            remove.Click += (_, e) => ManageFavorites(this, e);
            button.ContextMenu = new ContextMenu { Items = { remove } };
            savePlaces.Children.Add(button);
        }
        var add = ClassicButton("添加目录", AddPlace);
        add.Margin = new(3,2);
        savePlaces.Children.Add(add);
    }

    private async void AddPlace()
    {
        try
        {
            var folder = await PickFolder("添加目录");
            if (closed || folder == null) return;
            Folder.Text = folder;
            if (!history.Favorites.Any(p => SameFolder(p, CurrentFolder))) await ToggleFavoriteAsync();
        }
        catch (Exception error) { Report(error.Message); }
    }
}
