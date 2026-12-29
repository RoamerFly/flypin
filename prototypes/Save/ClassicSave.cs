using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool classicImageSave;
    private SKBitmap? saveOriginal;
    private const int SaveEdgeLimit = 100000;

    // The reset target is the composited image supplied by the caller. Its
    // unmarked layer can contain private pixels covered by an annotation.
    private void CaptureSaveOriginal()
    {
        if (source != null && saveOriginal == null) saveOriginal = HoldPixels(source);
    }

    private void UpdateSaveInfo()
    {
        if (!classicImageSave || source == null) return;
        CaptureSaveOriginal();
        Info.Text = $"原始 {saveOriginal!.Width} × {saveOriginal.Height}    编辑后 {OriginalWidth} × {OriginalHeight}";
    }

    private void ResetSaveTransform()
    {
        CancelCrop();
        FitClassicPreview();
        UpdateSaveInfo();
        SetSize(OriginalWidth,OriginalHeight);
    }

    private void RestoreSaveImage()
    {
        CaptureSaveOriginal();
        if (saveOriginal == null) return;
        var archive = currentArchive;
        FitClassicPreview();
        SetSource(HoldPixels(saveOriginal),scrollAxis,editorAnchor);
        currentArchive = archive;
        UpdateSaveInfo();
    }

    // Use the original stacked step buttons. Avalonia's default horizontal
    // spinner takes up more width than the entire 72px quality field.
    private static Grid SaveStepper(NumericUpDown field)
    {
        var cell = new Grid { ColumnDefinitions = new("*,17"), Height=23, Margin=new(0,1,0,0),
            VerticalAlignment=VerticalAlignment.Top };
        field.ShowButtonSpinner=false;
        field.FontSize=12;
        field.MinHeight=field.MinWidth=0;
        field.Padding=new Thickness(2,0);
        field.VerticalContentAlignment=VerticalAlignment.Center;
        field.HorizontalAlignment=HorizontalAlignment.Stretch;
        field.CornerRadius=new(0);
        field.Bind(BackgroundProperty,field.GetResourceObservable("FlyPinField"));
        field.Bind(BorderBrushProperty,field.GetResourceObservable("FlyPinEdge"));
        Place(cell,field);
        var arrows=Place(cell,new Grid { RowDefinitions=new("*,*") },1);
        void SyncAvailability()
        {
            // RepeatButton's template does not dim a Path with a custom fill.
            // Keep the value readable while muting both arrows together.
            arrows.IsEnabled=field.IsEnabled;
            arrows.Opacity=field.IsEnabled ? 1 : .38;
            field.Opacity=field.IsEnabled ? 1 : .7;
        }
        field.PropertyChanged+=(_,e)=> { if(e.Property==IsEnabledProperty) SyncAvailability(); };
        SyncAvailability();
        void Step(int delta)
        {
            var button=Place(arrows,new RepeatButton
            {
                Focusable=false, IsTabStop=false, MinWidth=0, MinHeight=0, CornerRadius=new(0),
                Padding=new(0), BorderThickness=new(0,delta>0?1:0,1,1),
                VerticalAlignment=VerticalAlignment.Stretch, HorizontalAlignment=HorizontalAlignment.Stretch,
                Content=new Avalonia.Controls.Shapes.Path
                {
                    Data=StreamGeometry.Parse(delta>0 ? "M0 4 L4 0 L8 4 Z" : "M0 0 L4 4 L8 0 Z"),
                    Width=7, Height=4
                }
            },row:delta>0?0:1);
            var glyph=(Avalonia.Controls.Shapes.Path)button.Content!;
            glyph.Bind(Avalonia.Controls.Shapes.Shape.FillProperty,button.GetResourceObservable("FlyPinLight"));
            button.Bind(BackgroundProperty,button.GetResourceObservable("FlyPinNight"));
            button.Bind(BorderBrushProperty,button.GetResourceObservable("FlyPinEdge"));
            Avalonia.Automation.AutomationProperties.SetName(button,delta>0?"增加":"减少");
            button.Click+=(_,_) =>
            {
                if(field.IsEffectivelyEnabled) field.Value=Math.Clamp((field.Value??field.Minimum)+delta*field.Increment,
                    field.Minimum,field.Maximum);
            };
        }
        Step(1); Step(-1);
        // NumericUpDown can omit its outer stroke when its own spinner is
        // hidden. Draw one frame around the edit field and the stacked keys.
        var outline=Place(cell,new Border { BorderThickness=new(1), IsHitTestVisible=false },span:2);
        void Stroke() => outline.BorderBrush=field.IsKeyboardFocusWithin ? Brush.Parse("#147259") :
            field.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark ? Brush.Parse("#608583") : Brush.Parse("#A5A9B0");
        field.GotFocus+=(_,_)=>Stroke();
        field.LostFocus+=(_,_)=>Stroke();
        field.ActualThemeVariantChanged+=(_,_)=>Stroke();
        Stroke();
        return cell;
    }

    private void FitImageSave(Size workArea)
    {
        // The work area is in logical units. Reserve room for the window frame.
        double width=Math.Max(320,workArea.Width-16), height=Math.Max(260,workArea.Height-48);
        MinWidth=Math.Min(920,width);
        MinHeight=Math.Min(650,height);
        Width=Math.Min(1060,width);
        Height=Math.Min(720,height);
    }

    // In 1.0.1 the last successful export and the user's default folder are
    // distinct. A detached disk must not become a new folder relative to cwd.
    private static string InitialSaveFolder(ImageSaveHistory profile, string desktop, string pictures, string home)
    {
        static bool Available(string path) => Path.IsPathFullyQualified(path) && Directory.Exists(path);
        string last = ResolvePlace(profile.LastFolder);
        if (Available(last)) return last;
        try
        {
            string preferred = ResolvePlace(profile.ConfiguredFolder());
            if (Available(preferred)) return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Xml.XmlException)
        {
            // Unreadable legacy settings should not prevent manual export.
        }
        if (Available(desktop)) return desktop;
        // A minimal Unix session may have no XDG Desktop directory.
        if (Available(pictures)) return pictures;
        return Available(home) ? home : "";
    }

    // JadeSelect.ProcessCmdKey takes precedence over the dialog's default
    // button. Browsing the open list must not resize or re-encode the image
    // until the user commits an option.
    private static void ConfigureSaveChoice(ComboBox choice)
    {
        choice.Height=36;
        choice.CornerRadius=new(12);
        choice.Cursor=new Cursor(StandardCursorType.Hand);
        Avalonia.Automation.AutomationProperties.SetHelpText(choice,
            "空格或 Alt+下箭头展开；上下选择，Enter 确认，Esc 取消。");
        void Paint()
        {
            bool dark=choice.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark;
            var mint=Color.Parse(dark?"#7CEEC0":"#14684F");
            var field=Color.Parse(dark?"#123436":"#FFFFFF");
            byte Mix(byte a,byte b)=>(byte)(a+(b-a)*.17);
            var top=choice.IsPointerOver ? Color.FromRgb(Mix(field.R,mint.R),Mix(field.G,mint.G),Mix(field.B,mint.B)) : field;
            choice.BorderBrush=choice.IsDropDownOpen || choice.IsKeyboardFocusWithin
                ? new SolidColorBrush(mint) : Brush.Parse(dark?"#39635F":"#9AB9AE");
            choice.Background=new LinearGradientBrush
            {
                StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),
                EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
                GradientStops=[new GradientStop(top,0),new GradientStop(Color.Parse(dark?"#102E30":"#EAF4EF"),1)]
            };
        }
        choice.ActualThemeVariantChanged+=(_,_)=>Paint();
        choice.GotFocus+=(_,_)=>Paint();
        choice.LostFocus+=(_,_)=>Paint();
        choice.PointerEntered+=(_,_)=>Paint();
        choice.PointerExited+=(_,_)=>Paint();
        int preview=-1;
        choice.DropDownOpened+=(_,_)=>{ preview=choice.SelectedIndex; Paint(); };
        choice.DropDownClosed+=(_,_)=>{ preview=-1; Paint(); };
        Paint();
        choice.AddHandler(InputElement.KeyDownEvent,(_,e)=>
        {
            if (e.Handled || IsCompositionKey(e) || choice.ItemCount==0 || !choice.IsEffectivelyEnabled) return;
            bool plain=e.KeyModifiers==KeyModifiers.None;
            if (!choice.IsDropDownOpen && (plain && e.Key is Key.Enter or Key.F4 or Key.Space ||
                e.Key==Key.Down && e.KeyModifiers==KeyModifiers.Alt))
            {
                preview=choice.SelectedIndex;
                choice.IsDropDownOpen=true;
            }
            else if (plain && e.Key is Key.Up or Key.Down)
            {
                int from=choice.IsDropDownOpen && preview>=0 ? preview : choice.SelectedIndex;
                int next=Math.Clamp(from+(e.Key==Key.Down?1:-1),0,choice.ItemCount-1);
                if (choice.IsDropDownOpen)
                {
                    preview=next;
                    choice.ScrollIntoView(next);
                    choice.ContainerFromIndex(next)?.Focus(NavigationMethod.Directional);
                }
                else choice.SelectedIndex=next;
            }
            else if (plain && choice.IsDropDownOpen && e.Key is Key.Enter or Key.Space or Key.Escape)
            {
                if (e.Key!=Key.Escape && preview>=0 && preview<choice.ItemCount) choice.SelectedIndex=preview;
                choice.IsDropDownOpen=false;
                choice.Focus();
            }
            else return;
            e.Handled=true;
        },RoutingStrategies.Tunnel);
    }

    private void ConfigureImageSave()
    {
        classicImageSave = true;
        ClassicCaptureFields.Apply(this);
        CaptureSaveOriginal();
        Closed += (_,_) => { saveOriginal?.Dispose(); saveOriginal = null; };
        Title = "保存图片";
        CanMinimize = false;
        Preview.ContextMenu = null;
        Folder.Text = InitialSaveFolder(history,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        MinWidth = 920; MinHeight = 650; Width = 1060; Height = 720;
        void SizeForScreen(Avalonia.Platform.Screen screen)
        {
            double dpi = OperatingSystem.IsMacOS() ? 1 : screen.Scaling;
            var available = screen.WorkingArea.Intersect(screen.Bounds);
            if (available.Width > 0 && available.Height > 0)
                FitImageSave(new Size(available.Width/dpi,available.Height/dpi));
        }
        if (Screens.Primary is { } screen) SizeForScreen(screen);
        // ShowDialog attaches its owner after ConfigureImageSave returns.
        if (!DesktopCapture.UsesPortal) Opened+=(_,_) =>
        {
            if (Owner is Window owner && Screens.ScreenFromWindow(owner) is { } display && display!=Screens.Primary)
                SizeForScreen(display);
        };
        var shell = new Grid { Margin = new Thickness(20), ColumnDefinitions = new("*,350"), ColumnSpacing = 20 };
        var left = Place(shell, new Grid { RowDefinitions = new("*,46,28") });
        // 1.0.1 fits the bitmap inside a 10 px inset. Give crop and zoom the
        // same smaller viewport so the drawn rectangle keeps its pixel mapping.
        if (PreviewArea.Parent is Panel parent) parent.Children.Remove(PreviewArea);
        PreviewArea.Margin = new(0);
        PreviewArea.Focusable = true;
        PreviewArea.AddHandler(PointerPressedEvent,(_,_)=>PreviewArea.Focus(),RoutingStrategies.Tunnel);
        Grid.SetRow(PreviewArea,0);
        var view = Place(left,new Border { Margin=new(3), Padding=new(10), Child=PreviewArea });
        view.Bind(BackgroundProperty,view.GetResourceObservable("FlyPinField"));
        PreviewArea.Bind(Panel.BackgroundProperty,PreviewArea.GetResourceObservable("FlyPinField"));
        var tools = Place(left, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Margin = new Thickness(7,9,0,0) }, row: 1);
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
        AddTool("适应窗口", FitClassicPreview);
        var info = Place(left, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new(6,0,0,10) }, row: 2);
        (Info.Parent as Panel)?.Children.Remove(Info);
        info.Children.Add(Info);
        Info.TextWrapping = TextWrapping.NoWrap;
        Info.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Children.Add(ClassicText("滚轮缩放预览"));
        // Match the 1.0.1 fixed rows and split the free space equally
        // between the status area above Save and the area below it.
        var right = Place(shell, new Grid { Margin = new Thickness(4,0),
            RowDefinitions = new("26,44,76,26,44,26,44,38,52,36,*,48,*") }, 1);
        Place(right, ClassicText("保存路径"));
        var path = Place(right, new Grid { ColumnDefinitions = new("*,65"), ColumnSpacing = 6 }, row: 1);
        Folder.Margin = new(0);
        Place(path, Folder);
        Place(path, ClassicButton("更改", () => ChooseFolder(this, new RoutedEventArgs())), 1).Height=36;
        path.Margin=new(0,3);
        StyleSaveInput(Folder); StyleSaveInput(Stem);
        void StyleSaveInput(TextBox field)
        {
            field.CornerRadius=new(8);
            field.SelectionBrush=Brush.Parse("#0078D7");
            field.SelectionForegroundBrush=Brushes.White;
            void FocusEdge()
            {
                bool dark=field.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark;
                field.BorderBrush=field.IsKeyboardFocusWithin ? Brush.Parse(dark?"#7CEEC0":"#14684F") :
                    Brush.Parse(dark?"#39635F":"#9AB9AE");
            }
            field.GotFocus+=(_,_)=>FocusEdge();
            field.LostFocus+=(_,_)=>FocusEdge();
            field.ActualThemeVariantChanged+=(_,_)=>FocusEdge();
            FocusEdge();
            field.Padding=new(7,4);
            field.VerticalContentAlignment=VerticalAlignment.Center;
            field.Bind(BackgroundProperty,field.GetResourceObservable("FlyPinField"));
        }
        savePlaces = new WrapPanel { Orientation = Orientation.Horizontal };
        Place(right, new ScrollViewer { Content = savePlaces, IsTabStop=false }, row: 2);
        UpdatePlaceButtons();
        Place(right, ClassicText("文件名与格式"), row: 3);
        var file = Place(right, new Grid { ColumnDefinitions = new("*,102"), ColumnSpacing = 6 }, row: 4);
        file.Margin=new(0,3);
        Stem.Margin = new(0);
        Place(file, Stem);
        Place(file, Format, 1);
        Place(right, ClassicText("调整大小（宽 × 高）"), row: 5);
        var dimensions = Place(right, new Grid { ColumnDefinitions = new("*,*,94"), ColumnSpacing = 6 }, row: 6);
        foreach (var field in new[] { PixelsWide,PixelsHigh })
        {
            field.Minimum = 1;
            field.Maximum = SaveEdgeLimit;
            field.ShowButtonSpinner = false;
            field.Padding = new Thickness(8,3);
        }
        Avalonia.Automation.AutomationProperties.SetName(PixelsWide,"输出宽度");
        Avalonia.Automation.AutomationProperties.SetName(PixelsHigh,"输出高度");
        dimensions.Margin=new(0,3);
        Place(dimensions, SaveStepper(PixelsWide));
        Place(dimensions, SaveStepper(PixelsHigh), 1);
        ConfigureSaveChoice(Format);
        ConfigureSaveChoice(Units);
        Units.Margin = new(0);
        Place(dimensions, Units, 2);
        // Retain the actual checkbox for Space, Tab, automation and binding.
        // The reference uses a 13-pixel mark on a wider clickable label.
        Locked.MinHeight=0;
        Locked.Height=24;
        Locked.VerticalAlignment=VerticalAlignment.Top;
        Locked.Margin=new(0,4,0,0);
        Locked.Template=new FuncControlTemplate<CheckBox>((box,scope)=>
        {
            var layout=new Grid { ColumnDefinitions=new("13,*"), ColumnSpacing=5, Background=Brushes.Transparent };
            var tick=new Avalonia.Controls.Shapes.Path
            {
                Data=Geometry.Parse("M 2,5 L 4.5,8 L 9,3"), StrokeThickness=1.3, Stroke=Brushes.White
            };
            var square=Place(layout,new Border { Width=13, Height=13, UseLayoutRounding=false, CornerRadius=new(2),
                VerticalAlignment=VerticalAlignment.Center, BorderThickness=new(1), Child=tick });
            var label=Place(layout,ClassicText(box.Content?.ToString() ?? ""),1);
            label.Bind(TextBlock.ForegroundProperty,box.GetResourceObservable("FlyPinLight"));
            void Paint()
            {
                bool on=box.IsChecked==true;
                tick.IsVisible=on;
                var blue=Brush.Parse(box.IsPointerOver ? "#00589F" : "#0067C0");
                square.BorderBrush=on ? blue : Brush.Parse("#808080");
                square.Background=on ? blue : Brushes.Transparent;
            }
            box.IsCheckedChanged+=(_,_)=>Paint();
            box.PointerEntered+=(_,_)=>Paint();
            box.PointerExited+=(_,_)=>Paint();
            Paint();
            return layout;
        });
        Place(right, Locked, row: 7);
        var quality = Place(right, new Grid { ColumnDefinitions = new("76,72,*"), Margin = new(0,6,0,0) }, row: 8);
        var caption = Place(quality, ClassicText("JPEG 质量"));
        caption.VerticalAlignment=VerticalAlignment.Top;
        caption.Margin=new(6,3,0,0);
        JpegQuality.Width=double.NaN;
        Place(quality, SaveStepper(JpegQuality), 1);
        Avalonia.Automation.AutomationProperties.SetName(JpegQuality,"JPEG 质量");
        JpegQuality.IsEnabled = Format.SelectedIndex == 1;
        Format.SelectionChanged += (_, _) => JpegQuality.IsEnabled = Format.SelectedIndex == 1;
        var feedback = Place(right, new Grid { RowDefinitions = new("36,*,Auto,Auto") }, row: 9,rows:2);
        Place(feedback, Estimate);
        Place(feedback, Message, row: 1);
        Message.VerticalAlignment = VerticalAlignment.Center;
        Place(feedback, Relink, row: 2);
        Place(feedback, UndoRelink, row: 3);
        Place(right, Save, row: 11);
        Save.VerticalAlignment=VerticalAlignment.Center;
        Save.FontWeight=FontWeight.Normal;
        Save.Content = "保存图片"; Save.Height = 40; Save.CornerRadius = new(11);
        Save.Bind(BackgroundProperty, Save.GetResourceObservable("FlyPinMint"));
        Save.Bind(ForegroundProperty, Save.GetResourceObservable("FlyPinAccentText"));
        Save.ContextMenu = null;
        ToolTip.SetTip(Save, "保存图片    Enter / Ctrl+S");
        Save.IsDefault = true;
        Place(right, CancelExport, row: 12);
        CancelExport.VerticalAlignment=VerticalAlignment.Top;
        CancelExport.Height=30;
        CancelExport.Margin=new(0,3,0,0);
        foreach(var button in new[]{CancelExport,Crop})
        {
            button.CornerRadius=new(11);
            button.BorderThickness=new(1);
            button.Bind(BorderBrushProperty,button.GetResourceObservable("FlyPinEdge"));
        }
        CancelExport.IsVisible = true;
        CancelExport.HorizontalAlignment = HorizontalAlignment.Stretch;
        CancelExport.Padding = new(6,2);
        CancelExport.IsCancel = true;
        SourceActions.IsVisible = DesktopActions.IsVisible = false;
        // The preview must not measure a long image at its intrinsic height
        // inside a ScrollViewer. Only the form, never the image, can overflow.
        var viewport=new ScrollViewer
        {
            Content=shell, IsTabStop=false, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto
        };
        bool? stacked=null;
        void Reflow(Size size)
        {
            bool narrow=size.Width<860;
            if (stacked!=narrow)
            {
                stacked=narrow;
                shell.MinWidth=narrow ? 420 : 800;
                shell.ColumnDefinitions=new(narrow ? "*" : "*,350");
                shell.RowDefinitions=new(narrow ? "314,*" : "*");
                Grid.SetColumn(right,narrow ? 0 : 1);
                Grid.SetRow(right,narrow ? 1 : 0);
            }
            shell.Width=Math.Max(shell.MinWidth,size.Width-40);
            shell.Height=Math.Max(narrow ? 900 : 586,size.Height-40);
        }
        Reflow(new Size(Width,Height));
        SizeChanged+=(_,args)=>Reflow(args.NewSize);
        KeyboardNavigation.SetTabNavigation(shell,KeyboardNavigationMode.Cycle);
        Content=viewport;
        shell.AddHandler(GotFocusEvent,(_,args)=>
        {
            if (args.Source is Control target && (viewport.ScrollBarMaximum.X>0 || viewport.ScrollBarMaximum.Y>0))
                target.BringIntoView();
        });
        PreviewArea.SizeChanged += (_,_) => { if (previewZoom.HasValue) ApplyClassicZoom(); };
        ScalingChanged += (_,_) => { if (previewZoom.HasValue) ApplyClassicZoom(); };
        PreviewArea.AddHandler(InputElement.PointerWheelChangedEvent, (_,e) =>
        {
            if (CropLayer.IsVisible || e.Delta.Y == 0 || preview == null) return;
            ZoomClassicPreview(e.Delta.Y);
            e.Handled = true;
        },RoutingStrategies.Tunnel);
        if (source != null) { UpdateSaveInfo(); UpdatePreview(); }
        Opened += (_, _) =>
        {
            UpdateSaveInfo();
            Stem.Focus();
            Stem.SelectAll();
            // The tray has no mapped owner. On X11 the closing selection can
            // restore the source application after the modal is first mapped.
            if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal &&
                Owner is Window { ShowActivated: false, Opacity: 0 })
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible && IsEnabled && !IsActive && !HasCaptureChild(this))
                        Activate();
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
        };
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || CropLayer.IsVisible || savingImage || Format.IsDropDownOpen || Units.IsDropDownOpen ||
                IsCompositionKey(e)) return;
            bool enter = e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None;
            if (enter && (Format.IsKeyboardFocusWithin || Units.IsKeyboardFocusWithin || e.Source is ComboBox)) return;
            bool shortcut = e.Key == Key.S && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
            if (!shortcut && (!enter || e.Source is Button)) return;
            e.Handled = true;
            _ = SaveLatestPreview();
        }, RoutingStrategies.Tunnel);
    }

    private async Task<bool> EnsureRequestedSaveFolder(string folder)
    {
        if (!classicImageSave || closed || !Path.IsPathFullyQualified(folder)) return false;
        if (await FolderAvailable(folder)) return !closed;
        if (closed || FolderComparer.Equals(missingPlace,folder) || !FolderComparer.Equals(folder,CurrentFolder))
            return false;
        if (!await ConfirmPreference(this,"创建保存目录",$"目录不存在，是否创建后保存图片？\n{folder}","创建目录"))
        {
            if (!closed) Report("已取消创建目录，图片尚未保存。");
            return false;
        }
        if (closed || !FolderComparer.Equals(folder,CurrentFolder)) return false;
        await Task.Run(() => Directory.CreateDirectory(folder));
        return !closed;
    }

    private void UpdatePlaceButtons()
    {
        if (savePlaces == null) return;
        savePlaces.Children.Clear();
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var preferred = DefaultPlace(history);
        var paths = new[] { desktop }.Concat(history.Favorites.Select(ResolvePlace))
            .Concat(history.Recent.Select(ResolvePlace)).Where(Path.IsPathFullyQualified).Distinct(FolderComparer);
        foreach (var path in paths.Take(8))
        {
            var name = FolderComparer.Equals(path,desktop) ? "桌面" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var button = ClassicButton(string.IsNullOrEmpty(name) ? path : name, () => UseSavePlace(path));
            button.MaxWidth = 160; button.MinWidth = 73; button.Height=26; button.MinHeight=26; button.Margin = new(3,8,5,2);
            ToolTip.SetTip(button, path);
            button.ContextMenu = SavePlaceMenu(path, preferred);
            savePlaces.Children.Add(button);
        }
        var add = ClassicButton("添加目录", AddPlace);
        add.ContextMenu = SavePlaceMenu(null, preferred);
        add.Height=26; add.MinHeight=26; add.Margin = new(3,8,5,2);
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
