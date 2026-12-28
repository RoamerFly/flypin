using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool workbench;
    private WrapPanel? savePlaces;
    private TextBox? workbenchNote;
    private static T Place<T>(Grid parent, T control, int column = 0, int row = 0,
        int span = 1, int rows = 1) where T : Control
    {
        if (control.Parent is Panel old) old.Children.Remove(control);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, span);
        Grid.SetRowSpan(control, rows);
        parent.Children.Add(control);
        return control;
    }

    private static Button ClassicButton(string label, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = 13, Padding = new Thickness(11, 4), MinHeight = 28,
            CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1)
        };
        button.Bind(BackgroundProperty, button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
        button.Bind(ForegroundProperty, button.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
        button.Bind(BorderBrushProperty, button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinEdge"));
        button.Click += (_, _) => click();
        return button;
    }

    private static TextBlock ClassicText(string text) => new()
    {
        Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
    };

    internal void ConfigureWorkbench()
    {
        if (workbench) return;
        workbench = true;
        Title = "FlyPin · 截图与复拍";
        MinWidth = 730; MinHeight = 525;
        Width = 1030; Height = 700;
        var root = new Grid { RowDefinitions = new("62,*,36"), ColumnDefinitions = new("182,*") };
        var header = Place(root, new Grid { ColumnDefinitions = new("Auto,*,156,76"), Margin = new(16,0,12,0),
            ColumnSpacing = 6 }, span: 2);
        var brand = Place(header, ClassicText("FlyPin"));
        brand.FontSize = 25; brand.FontWeight = FontWeight.Bold;
        Place(header, Info, 1);
        Info.HorizontalAlignment = HorizontalAlignment.Right;
        Place(header, ClassicButton("打开图片为贴图…", () => OpenImagePins(this, new RoutedEventArgs())), 2);
        Place(header, ClassicButton("设置", ShowPreferences), 3);
        var actions = new StackPanel { Spacing = 5, Margin = new Thickness(8,8,12,8) };
        Place(root, new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, row: 1);
        void Add(string name, Action click, bool requires = true, bool primary = false)
        {
            var button = ClassicButton(name, click, primary);
            button.Height = 34;
            if (requires)
            {
                button.IsEnabled = source != null;
                Hint.PropertyChanged += (_, change) =>
                {
                    if (change.Property == IsVisibleProperty) button.IsEnabled = !Hint.IsVisible;
                };
            }
            actions.Children.Add(button);
        }
        Add("新截图    F1", () => ActivateDesktop(DesktopAction.Capture), false, true);
        Add("复制截图", () => CopyImageOutput(this, new RoutedEventArgs()));
        Add("置顶贴图", () => PinCurrent(this, new RoutedEventArgs()));
        Add("导出图片…", ExportWorkbench);
        Add("快速保存", () => QuickEditor(this, new RoutedEventArgs()));
        Add("打印…", () => PrintImage(this, new RoutedEventArgs()));
        Add("识别图片文字", () => RecognizeText(this, new RoutedEventArgs()));
        Add("翻译图片", () => TranslateImage(this, new RoutedEventArgs()));
        Add("公式 / 版面", () => TranslateImage(this, new RoutedEventArgs()));
        Add("识别二维码 / 条码", () => ReadCode(this, new RoutedEventArgs()));
        Add("长截图 / 录屏…", () => ShowMediaMenu(actions), false);
        Add("多图拼接…", () => JoinImages(this, new RoutedEventArgs()), false);
        Add("保存为基准", () => SaveEditorBaseline(this, new RoutedEventArgs()));
        Add("打开上次基准", OpenLastBaseline, false);
        Add("复拍原位置", RetakeOriginal);
        Add("重新定位复拍", RelocateRetake);
        Add("对照复拍", ReopenComparison);
        Add("截图历史…", ShowReviewHistory, false);
        Add("打开图片…", () => ChooseImage(this, new RoutedEventArgs()), false);
        var body = Place(root, new Grid { RowDefinitions = new("*,Auto,48,26") }, 1, 1);
        body.Bind(Panel.BackgroundProperty, body.GetResourceObservable("FlyPinPanel"));
        Place(body, PreviewArea);
        Hint.Text = "按 F1 截图，或打开图片";
        Hint.DoubleTapped += (_, _) => ChooseImage(this, new RoutedEventArgs());
        var tools = Place(body, new WrapPanel { Margin = new(5,3) }, row: 1);
        void Tool(string label, Action action)
        {
            var b = ClassicButton(label, action);
            b.Margin = new Thickness(2);
            tools.Children.Add(b);
        }
        Tool("编辑标注", () => EditImageInk(this, new RoutedEventArgs()));
        Tool("保存可编辑副本", () => ExportImageInk(this, new RoutedEventArgs()));
        Tool("适应窗口", () => ZoomPreview(null));
        Tool("原始大小", () => ZoomPreview(1));
        var noteRow = Place(body, new Grid { ColumnDefinitions = new("45,*"), Margin = new(6,4) }, row: 2);
        Place(noteRow, ClassicText("备注"));
        workbenchNote = Place(noteRow, new TextBox { AcceptsReturn = true, MaxLength = 800 }, 1);
        ConfigureEditor(workbenchNote);
        Place(body, ClassicText("   F1 截图    Ctrl+C 复制    Ctrl+T 贴图    Ctrl+S 导出图片"), row: 3);
        Place(root, Message, row: 2, span: 2);
        Message.Margin = new(12,0);
        Message.VerticalAlignment = VerticalAlignment.Center;
        Content = root;
    }

    private void ShowMediaMenu(Control target)
    {
        var menu = new ContextMenu();
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("长截图", () => ActivateEditor(true,false));
        Add("横向长截图", () => ActivateEditor(true,true));
        Add("录屏", () => RecordRegion(this,new RoutedEventArgs()));
        Add("剪辑录屏…", () => OpenVideoEditor(null));
        menu.Open(target);
    }

    private async void ExportWorkbench()
    {
        if (closed || source == null || pinEditor != null || capturing || loadingImage || editingInk) return;
        try
        {
            using var pixels = CurrentPixels() ?? throw new IOException("无法读取当前视图。");
            await ShowImageSave(pixels, null, [], currentArchive);
        }
        catch (Exception error) { ShowDesktopError(error.Message); }
    }

    internal void CheckDesktopAccess()
    {
        if (tray == null) ActivateEditor(false);
    }

    internal async void ShowDesktopError(string message)
    {
        if (closed) return;
        Report(message);
        var dialog = new Window { Title = "截图", Width = 410, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = ClassicButton("确定", () => dialog.Close(), true);
        ok.Width = 90; ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.IsDefault = true;
        dialog.Content = new StackPanel { Margin = new Thickness(18), Spacing = 18,
            Children = { ClassicText(message), ok } };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        try { await ShowSettingsDialog(dialog, this); }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }
}
