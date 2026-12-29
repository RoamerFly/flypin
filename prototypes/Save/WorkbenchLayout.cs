using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Only ConfigureWorkbench creates these controls. Export windows keep the
    // original save form and never participate in the workbench state changes.
    private Grid workbenchRoot = null!, workbenchBody = null!, workbenchMemo = null!;
    private ScrollViewer workbenchActions = null!;
    private Canvas workbenchHero = null!;
    private WorkbenchSky workbenchSky = null!;
    private TextBlock workbenchTitle = null!, workbenchKeys = null!;
    private WrapPanel workbenchTools = null!;
    private readonly Dictionary<string,Button> workbenchCommands = [];
    private readonly Dictionary<string,Button> boardCommands = [];

    // SoftButton in Aurora.cs paints only text for an idle navigation
    // command. Keep the entire slot hit-testable, including its 1.5px inset.
    private static Button WorkbenchButton(string label, Action action, bool primary=false, bool navigation=false)
    {
        var button = new Button { Content=label, FontSize=12, BorderThickness=new(1),
            HorizontalAlignment=HorizontalAlignment.Stretch, VerticalAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=navigation ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center, Cursor=new Cursor(StandardCursorType.Hand),
            Padding=navigation ? new(15,0,0,0) : new Thickness(12,0) };
        var face = new Border { CornerRadius=new(11), BorderThickness=new(1), UseLayoutRounding=false };
        var text = new ContentPresenter { Name="PART_ContentPresenter", Background=Brushes.Transparent,
            HorizontalContentAlignment=button.HorizontalContentAlignment, VerticalContentAlignment=VerticalAlignment.Center };
        text.Bind(ContentPresenter.ContentProperty,button.GetObservable(ContentControl.ContentProperty));
        text.Bind(ContentPresenter.PaddingProperty,button.GetObservable(Button.PaddingProperty));
        button.Template = new FuncControlTemplate<Button>((_,_) =>
            new Grid { Background=Brushes.Transparent, Children={face,text} });
        void Paint()
        {
            bool enabled=button.IsEffectivelyEnabled;
            bool hover=enabled && button.IsPointerOver;
            bool chosen=button.Classes.Contains("chosen");
            bool active=primary && enabled;
            bool plain=navigation && !active && !hover && !button.IsFocused;
            bool dark=button.ActualThemeVariant==ThemeVariant.Dark;
            Color Read(string key)
            {
                if (Application.Current is { } app && app.TryGetResource(key,button.ActualThemeVariant,out var item)
                    && item is ISolidColorBrush brush) return brush.Color;
                return Colors.Transparent;
            }
            static Color Mix(Color a,Color b,double amount) => Color.FromRgb(
                (byte)(a.R+(b.R-a.R)*amount),(byte)(a.G+(b.G-a.G)*amount),(byte)(a.B+(b.B-a.B)*amount));
            Color mint=Read("FlyPinMint"), field=Read("FlyPinField");
            Color top=active ? mint : Mix(field,mint,chosen ? .21 : .06);
            Color bottom=active ? Mix(top,Read("FlyPinNight"),dark ? .15 : .03) : Read("FlyPinPanel");
            double amount=button.IsPressed ? .5 : hover ? 1 : 0;
            face.IsVisible=!plain;
            face.Margin=button.IsPressed ? new(1.5,2.5,1.5,1.5) : new(1.5,1.5,1.5,2.5);
            face.BorderBrush=new SolidColorBrush(active || button.IsFocused ? mint : Read("FlyPinEdge"));
            face.Background=new LinearGradientBrush
            {
                StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),
                EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
                GradientStops=[new GradientStop(Mix(top,active ? field : mint,amount*.12),0),
                    new GradientStop(Mix(bottom,top,amount*.65),1)]
            };
            text.Foreground=new SolidColorBrush(Read(!enabled ? "FlyPinMuted" : active ? "FlyPinAccentText" : "FlyPinLight"));
        }
        button.ActualThemeVariantChanged += (_,_)=>Paint();
        button.PropertyChanged += (_,e) =>
        {
            if (e.Property==Button.IsPressedProperty || e.Property==IsEffectivelyEnabledProperty ||
                e.Property==IsPointerOverProperty || e.Property==IsFocusedProperty || e.Property==TagProperty) Paint();
        };
        button.Click += (_,_)=>action();
        Paint();
        return button;
    }

    private static MenuItem WorkbenchItem(string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_,_) => action();
        return item;
    }

    private static TextBlock WorkbenchLabel(string label, double size, string resource)
    {
        var text = ClassicText(label);
        text.FontSize = size;
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Bind(TextBlock.ForegroundProperty,text.GetResourceObservable(resource));
        return text;
    }

    // Workbench.cs Canvas used the full sky photograph here and a separate
    // cropped night header. The editor-background preference affects only
    // the loaded canvas, never the welcome screen or the title strip.
    private sealed class WorkbenchSky : Control
    {
        private static readonly Lazy<Bitmap> Picture = new(() =>
        {
            using var resource = typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Aurora.jpg");
            return new Bitmap(resource ?? throw new IOException("缺少工作台背景。"));
        });
        internal bool Empty;
        public WorkbenchSky()
        {
            IsHitTestVisible = false;
            ActualThemeVariantChanged += (_,_) => InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var box = new Rect(Bounds.Size);
            if (box.Width <= 0 || box.Height <= 0) return;
            bool day = ActualThemeVariant != ThemeVariant.Dark;
            var night = Color.Parse(day ? "#F3F8F6" : "#071D20");
            var ink = new SolidColorBrush(night);
            if (!Empty && !DesktopTheme.EditorSky) { context.FillRectangle(ink,box); return; }
            var image = Picture.Value;
            double scale = Math.Max(box.Width / image.Size.Width, box.Height / image.Size.Height);
            var crop = new Rect(image.Size).CenterRect(new Rect(0,0,box.Width/scale,box.Height/scale));
            context.DrawImage(image,crop,box);
            if (day) context.FillRectangle(new SolidColorBrush(night,226d/255),box);
            if (!Empty) context.FillRectangle(new SolidColorBrush(night,210d/255),box);
            else context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0,0,RelativeUnit.Relative),
                EndPoint = new RelativePoint(1,0,RelativeUnit.Relative),
                GradientStops = [new GradientStop(Color.FromArgb(144,night.R,night.G,night.B),0),
                    new GradientStop(Color.FromArgb(0,night.R,night.G,night.B),1)]
            },box);
        }
    }

    private Canvas WorkbenchWelcome()
    {
        var canvas = new Canvas();
        var title = WorkbenchLabel("截图与复拍",128d/3,"FlyPinLight");
        title.FontWeight = FontWeight.Bold;
        var subtitle = WorkbenchLabel("框选屏幕或点选窗口，留下第一张基准图。",44d/3,"FlyPinMuted");
        canvas.Children.Add(title);
        canvas.Children.Add(subtitle);
        Button Entry(string text, int width, Action click, bool primary)
        {
            var button = WorkbenchButton(text,click,primary);
            button.Width = width;
            button.Height = 50;
            button.FontSize = 40d/3;
            button.FontWeight = FontWeight.Bold;
            AutomationProperties.SetName(button,text);
            // Vector equivalents of the camera and folder glyphs keep the
            // entry points legible without installing Segoe MDL2 on Unix.
            var icon = new PathIcon { Width = 18, Height = 18, Data = Geometry.Parse(primary
                ? "M0 4 H5 L7 1 H13 L15 4 H20 V18 H0 Z M2 6 V16 H18 V6 H14 L12 3 H8 L6 6 Z M6 11 A4 4 0 1 0 14 11 A4 4 0 1 0 6 11 Z M8 11 A2 2 0 1 1 12 11 A2 2 0 1 1 8 11 Z"
                : "M0 2 H8 L10 4 H19 V8 H22 L19 18 H0 Z M2 4 V13 L4 8 H17 V6 H9 L7 4 Z M3 16 H17.5 L19 10 H5 Z") };
            button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { icon, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
            canvas.Children.Add(button);
            return button;
        }
        var capture = Entry("开始截图",154,() => ActivateDesktop(DesktopAction.Capture),true);
        var open = Entry("打开上次基准",168,OpenLastBaseline,false);
        canvas.SizeChanged += (_,_) =>
        {
            int x = Math.Max(28,(int)canvas.Bounds.Width/12);
            int y = Math.Max(25,(int)canvas.Bounds.Height/2-88);
            Canvas.SetLeft(title,x-3); Canvas.SetTop(title,y);
            Canvas.SetLeft(subtitle,x); Canvas.SetTop(subtitle,y+67);
            Canvas.SetLeft(capture,x); Canvas.SetTop(capture,y+114);
            Canvas.SetLeft(open,x+164); Canvas.SetTop(open,y+114);
        };
        return canvas;
    }

    private void RefreshWorkbenchKeys(bool paused)
    {
        string KeyFor(int action) => grantedKeys != null
            ? grantedKeys.GetValueOrDefault(WaylandShortcutIds[action]) ?? "未绑定"
            : bindings.Where(b => b.Value == action).Select(b => b.Key.ToString()).FirstOrDefault() ?? "未绑定";
        workbenchKeys.Text = paused ? "全屏应用在前台，快捷键已暂停" :
            grantedKeys == null && GlobalF1.IsChecked != true ? "全局快捷键已停用，可使用托盘菜单" :
            shortcutError != null ? string.Join("、",bindings.Keys.Except(registered.Keys))+" 已被占用，可从托盘操作" :
            $"截图  {KeyFor(0)}     ·     贴图  {KeyFor(1)}";
    }

    private void ResetWorkbenchLayout()
    {
        // SetSource enters a new document here. A reopened review replaces
        // this value with its persisted capture time before it is displayed.
        if (source != null) baselineTime = DateTime.Now;
        activeTool = PinTool.Select;
        PreviewArea.Cursor = Cursor.Default;
        IndicateBoardTool(null);
        RefreshWorkbenchLayout();
    }

    private void RefreshWorkbenchLayout()
    {
        bool active = source != null;
        bool comparing = comparisonView != null;
        workbenchTitle.Text = source == null ? "截图工作台" :
            (comparing ? "前后对照   ·   左侧基准 / 右侧复拍" : "截图") + $"     {source.Width} × {source.Height}";
        workbenchSky.Empty = workbenchHero.IsVisible = !active;
        workbenchSky.InvalidateVisual();
        workbenchActions.IsVisible = workbenchTools.IsVisible = workbenchMemo.IsVisible = active;
        PreviewArea.IsVisible = Message.IsVisible = workbenchNote!.IsEnabled = active;
        workbenchRoot.ColumnDefinitions[0].Width = new GridLength(active ? 182 : 0);
        workbenchRoot.RowDefinitions[2].Height = new GridLength(active ? 36 : 0);
        workbenchBody.RowDefinitions[2].Height = new GridLength(comparing ? 38 : 0);
        workbenchBody.RowDefinitions[3].Height = new GridLength(active ? 48 : 0);
        foreach (var (name,button) in workbenchCommands)
            button.IsEnabled = name switch
            {
                "新截图    F1" or "多图拼接…" or "打开上次基准" => true,
                "长截图 / 录屏…" or "复拍原位置" or "重新定位复拍" => active && editorAnchor != null,
                _ => active
            };
        RefreshBoardButtons();
    }

    private void RefreshBoardButtons()
    {
        if (!workbench) return;
        boardCommands["编辑样式"].IsEnabled = board?.CanEditStyle == true;
        boardCommands["删除选中"].IsEnabled = board?.Selected >= 0;
        boardCommands["撤销标注"].IsEnabled = board?.CanUndo == true;
        boardCommands["重做"].IsEnabled = board?.CanRedo == true;
        boardCommands["清空标注"].IsEnabled = (board?.Marks.Length ?? editorMarks.Length) > 0;
    }

    private void IndicateBoardTool(PinTool? selected)
    {
        boardToolChosen = selected.HasValue;
        if (comparisonView != null) comparisonView.IsHitTestVisible = !boardToolChosen;
        foreach (var (tool,button) in boardButtons)
        {
            bool active = tool == selected;
            if (button.Classes.Contains("chosen") == active) continue;
            button.Classes.Set("chosen",active);
            button.Tag = active;
        }
    }
}
