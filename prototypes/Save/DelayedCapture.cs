using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FlyPin.Core;
using System.Diagnostics;
using System.Globalization;

namespace FlyPin.Desktop;

internal static class DelayedCapture
{
    internal sealed record Request(CapturePlan Plan, bool Direct, bool Remembered);

    internal static int DefaultSeconds(string data) =>
        CaptureDelay.LegacyDefault(HistorySettings.LegacyValue(data,"Delay"));

    internal static async Task<Request?> Choose(SaveWindow owner, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;
        bool portal = DesktopCapture.UsesPortal;
        var dialog = new Window { Title = "自定义截图", Width = 512, Height = 317,
            CanResize = false, CanMinimize = false, CanMaximize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        ClassicCaptureFields.Apply(dialog);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new(0,3) };
        status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable("FlyPinWarning"));
        void Problem(string message)
        {
            status.Text = message + "\n按 F1 框选并复制错误信息。";
            status.IsVisible = true;
            dialog.Height = 381;
        }
        CapturePlan last;
        try { last = CapturePlan.Read(Portable.Data); }
        catch (Exception) { last = new(); Problem("无法读取上次设置，已恢复默认值。"); }
        var layout = new Grid { Margin = new(16,8), ColumnDefinitions = new("142,*,*"),
            RowDefinitions = new("41,41,41,41,41,Auto,*") };
        Grid.SetRow(layout,1);
        dialog.Content = new Grid { RowDefinitions = new("41,*"),
            Children = { SaveWindow.ClassicTitleStrip("自定义截图"),layout } };
        void Place(Control item,int column,int row,int span = 1)
        {
            Grid.SetRow(item,row);
            Grid.SetColumn(item,column);
            Grid.SetColumnSpan(item,span);
            item.Margin = new Thickness(3);
            item.VerticalAlignment = VerticalAlignment.Center;
            layout.Children.Add(item);
        }
        void Caption(int row,string label) => Place(new TextBlock { Text = label,Padding = new(3,0,0,0) },0,row);
        static void StyleChoice(ComboBox choice)
        {
            choice.Height = 33;
            choice.MinHeight = 0;
            choice.CornerRadius = new(12);
            choice.BorderThickness = new(1);
            choice.Padding = new(12,1,8,1);
            choice.VerticalContentAlignment = VerticalAlignment.Center;
            choice.FontSize = 12;
            choice.Bind(ComboBox.BackgroundProperty,choice.GetResourceObservable("FlyPinField"));
            choice.Bind(ComboBox.ForegroundProperty,choice.GetResourceObservable("FlyPinLight"));
            choice.Bind(ComboBox.BorderBrushProperty,choice.GetResourceObservable("FlyPinEdge"));
        }
        static Button MakeButton(string label,string id, double width = double.NaN,bool primary = false)
        {
            var button = new Button { Content = label, Name = id, Width = width, Height = 33, MinHeight = 0,
                FontSize = 12, FontWeight = FontWeight.Normal, Padding = new(2,0), CornerRadius = new(12),
                BorderThickness = new(1), HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center };
            button.Bind(Button.BackgroundProperty,button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinPanel"));
            button.Bind(Button.ForegroundProperty,button.GetResourceObservable(primary ? "FlyPinAccentText" : "FlyPinLight"));
            button.Bind(Button.BorderBrushProperty,button.GetResourceObservable(primary ? "FlyPinMint" : "FlyPinEdge"));
            return button;
        }
        TextBox Number(int column,int row,string name,string title,decimal n,int low,int high,bool fraction = false)
        {
            var culture = fraction ? CultureInfo.CurrentCulture : CultureInfo.InvariantCulture;
            string Format(decimal v) => v.ToString(fraction ? "0.0" : "0",culture);
            var field = new TextBox { Name = name, Text = Format(n), MaxLength = 10, Height = 35,
                BorderThickness = new(0), CornerRadius = new(0), FontSize = 12, TextAlignment = TextAlignment.Center,
                Padding = new(2,0), VerticalContentAlignment = VerticalAlignment.Center };
            field.Bind(TextBox.BackgroundProperty,field.GetResourceObservable("FlyPinField"));
            field.Bind(TextBox.ForegroundProperty,field.GetResourceObservable("FlyPinLight"));
            AutomationProperties.SetName(field,title);
            var less = MakeButton("−",name+"Less",28);
            var more = MakeButton("+",name+"More",28);
            less.Focusable = more.Focusable = false;
            less.HorizontalAlignment = more.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(less,title+"，减少");
            AutomationProperties.SetName(more,title+"，增加");
            void Step(int direction)
            {
                if (!decimal.TryParse(field.Text,NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    culture,out var current)) current = n;
                decimal value = Math.Clamp(current+direction*(fraction ? .1m : 1m),low,high);
                field.Text = Format(fraction ? Math.Round(value,1) : Math.Round(value));
            }
            less.Click += (_,_) => Step(-1);
            more.Click += (_,_) => Step(1);
            field.KeyDown += (_,e) =>
            {
                if (e.Key is not (Key.Up or Key.Down)) return;
                Step(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            };
            var group = new Grid { ColumnDefinitions = new("30,*,30"), Children = { less,field,more } };
            group.Bind(Grid.BackgroundProperty,group.GetResourceObservable("FlyPinField"));
            Grid.SetColumn(field,1);
            Grid.SetColumn(more,2);
            Place(group,column,row);
            return field;
        }
        var placement = new ComboBox { Name = "capturePlacement", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "自由框选", portal ? "图像居中的指定尺寸" : "鼠标附近的指定尺寸", "指定坐标与尺寸" },
            SelectedIndex = last.Placement };
        StyleChoice(placement);
        AutomationProperties.SetName(placement,"初始选区");
        Caption(0,"初始选区");
        Place(placement,1,0,2);
        Caption(1,"左上角 X / Y");
        var x = Number(1,1,"captureX","屏幕 X 坐标",last.X,-32768,32768);
        var y = Number(2,1,"captureY","屏幕 Y 坐标",last.Y,-32768,32768);
        var hint = portal ? "坐标以授权图像左上角为原点。" :
            OperatingSystem.IsMacOS() ? "坐标使用桌面点，宽高使用截图像素。选区需在同一屏幕内。" :
            "坐标以主屏左上角为原点，允许负数。";
        ToolTip.SetTip(x,hint);
        ToolTip.SetTip(y,hint);
        Caption(2,"宽 / 高（像素）");
        var width = Number(1,2,"captureWidth","宽度",last.Width,2,32768);
        var height = Number(2,2,"captureHeight","高度",last.Height,2,32768);
        var ratio = new CheckBox { Name = "captureRatio", Content = "锁定宽高比", FontSize = 12, IsChecked = last.LockRatio };
        Place(ratio,0,3);
        var presets = new ComboBox { Name = "capturePresets", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "尺寸预设…", "500 × 500", "640 × 480", "1280 × 720", "1920 × 1080" }, SelectedIndex = 0 };
        StyleChoice(presets);
        AutomationProperties.SetName(presets,"尺寸预设");
        Place(presets,1,3);
        var swap = MakeButton("交换宽高","swapDimensions");
        Place(swap,2,3);
        Caption(4,"延时（秒）");
        var delay = Number(1,4,"captureDelay","延时秒数",last.Seconds,0,60,true);
        delay.PlaceholderText = $"例如 {2.5m:0.0}";
        ToolTip.SetTip(delay,"0 到 60 秒，精确到 0.1 秒");
        Grid.SetRow(status,5);
        Grid.SetColumnSpan(status,3);
        layout.Children.Add(status);
        var cancel = MakeButton("取消","cancelCustomCapture",86);
        var copy = MakeButton("直接复制","copyCustomCapture",98);
        var start = MakeButton("开始截图","beginCustomCapture",114,true);
        bool standalone = owner.WaylandTrayDialog;
        Request? accepted = null;
        cancel.Height = copy.Height = start.Height = 34;
        start.IsDefault = true;
        cancel.IsCancel = !standalone;
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel,copy,start } };
        Place(footer,0,6,3);
        footer.VerticalAlignment = VerticalAlignment.Top;
        footer.Margin = new(3,7,7,3);
        void Update()
        {
            bool fixedSize = placement.SelectedIndex != 0;
            ((Grid)x.Parent!).IsEnabled = ((Grid)y.Parent!).IsEnabled = placement.SelectedIndex == 2;
            ((Grid)width.Parent!).IsEnabled = ((Grid)height.Parent!).IsEnabled = ratio.IsEnabled = swap.IsEnabled = fixedSize;
            copy.IsEnabled = fixedSize && !(portal && placement.SelectedIndex == 1);
        }
        placement.SelectionChanged += (_,_) => Update();
        Update();
        presets.SelectionChanged += (_,_) =>
        {
            if (presets.SelectedIndex <= 0) return;
            var parts = ((string)presets.SelectedItem!).Split(" × ");
            width.Text = parts[0];
            height.Text = parts[1];
            if (placement.SelectedIndex == 0) placement.SelectedIndex = 1;
            presets.SelectedIndex = 0;
        };
        swap.Click += (_,_) => (width.Text,height.Text) = (height.Text,width.Text);
        int NumberValue(TextBox field,int fallback) => int.TryParse(field.Text?.Trim(),NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,out var n) ? n : !field.IsEffectivelyEnabled ? fallback :
            throw new InvalidDataException("请填写整数。");
        void Accept(bool direct)
        {
            if (direct && !copy.IsEnabled || token.IsCancellationRequested) return;
            try
            {
                var plan = new CapturePlan(placement.SelectedIndex,NumberValue(x,last.X),NumberValue(y,last.Y),
                    NumberValue(width,last.Width),NumberValue(height,last.Height),ratio.IsChecked == true,
                    CaptureDelay.Parse(delay.Text,CultureInfo.CurrentCulture)).Validate();
                if (plan.Placement != 0 && !portal)
                {
                    var (areas,index) = DesktopCapture.Displays(owner.Screens,out var pointer);
                    var area = plan.Source(areas,index,ReviewAnchor.CurrentBackend);
                    if (!OperatingSystem.IsMacOS()) plan.Initial(area,area.Size,pointer,ReviewAnchor.CurrentBackend);
                }
                bool saved = true;
                try { plan.Write(Portable.Data); }
                catch (Exception) { saved = false; }
                var request = new Request(plan,direct,saved);
                if (standalone) { accepted = request; dialog.Close(); }
                else dialog.Close(request);
            }
            catch (Exception error) { Problem(error.Message); }
        }
        start.Click += (_,_) => Accept(false);
        copy.Click += (_,_) => Accept(true);
        cancel.Click += (_,_) => dialog.Close();
        dialog.Opened += (_,_) =>
        {
            placement.Focus();
            // A forwarded --capture-custom request has no active workbench.
            // Ask the X11 WM for focus once the modal has actually mapped.
            if (OperatingSystem.IsLinux() && !portal &&
                dialog.Owner is Window { ShowActivated: false, Opacity: 0 })
                Dispatcher.UIThread.Post(() =>
                {
                    if (dialog.IsVisible && dialog.IsEnabled && !dialog.IsActive &&
                        !token.IsCancellationRequested && !dialog.OwnedWindows.Any(w => w.IsVisible))
                        dialog.Activate();
                }, DispatcherPriority.Background);
        };
        using var stop = token.Register(() => Dispatcher.UIThread.Post(() => {
            if (dialog.IsVisible) dialog.Close();
        }));
        if (standalone)
            return await owner.ShowWaylandTrayDialog(dialog, () => token.IsCancellationRequested ? null : accepted,
                () => status.IsVisible, token);
        return await owner.ShowCapturableDialog<Request?>(dialog,owner,() => status.IsVisible,token);
    }

    internal static async Task<bool> Wait(decimal seconds, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (seconds == 0) return true;
        int duration = (int)(CaptureDelay.Validate(seconds)*1000);
        var label = new TextBlock { Text = $"{seconds:0.#} 秒后截图", FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 66, Height = 34,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var content = new Grid { Margin = new(6,0), ColumnDefinitions = new("*,66"), Children = { label,cancel } };
        Grid.SetColumn(cancel,1);
        var clock = new Window { Title = "延时截图", Topmost = true, Width = 225, Height = 54,
            ShowInTaskbar = false, CanResize = false, CanMinimize = false, CanMaximize = false,
            WindowStartupLocation = WindowStartupLocation.Manual };
        bool windows = OperatingSystem.IsWindows();
        // Tray.Countdown uses a 225 x 54 client area with the cancel button
        // docked against its right edge on every desktop.
        content.Width = 225;
        content.Height = cancel.Height = 54;
        content.Margin = default;
        clock.Content = new Viewbox { Stretch = Stretch.Fill, Child = content };
        if (windows)
            Win32Properties.AddWindowStylesCallback(clock, static (style,extended) => (style,extended | 0x80u));
        if (OperatingSystem.IsMacOS()) MacPointer.PrepareOverlay(clock);
        if (DesktopCapture.UsesPortal) clock.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        else
        {
            _ = DesktopCapture.Displays(clock.Screens,out var pointer);
            var screen = pointer is PixelPoint p ? clock.Screens.ScreenFromPoint(p) : clock.Screens.Primary;
            if (screen != null)
            {
                var work = screen.WorkingArea.Width > 0 ? screen.WorkingArea : screen.Bounds;
                double scale = MacPointer.DesktopScale(screen.Scaling);
                clock.Width = 225 / scale;
                clock.Height = 54 / scale;
                void Position(Size size)
                {
                    int Extent(double dimension) => (int)Math.Round(dimension*scale)+18;
                    clock.Position = new PixelPoint(Math.Max(work.X,work.Right-Extent(size.Width)),
                        Math.Max(work.Y,work.Bottom-Extent(size.Height)));
                }
                var estimate = new Size(clock.Width,clock.Height+36);
                Position(clock.FrameSize ?? estimate);
                if (OperatingSystem.IsLinux())
                {
                    // The X11 window manager supplies its frame after mapping.
                    // Correct the initial estimate once, without delaying the
                    // countdown or moving a window after it has been closed.
                    void Align(int attempt)
                    {
                        if (!clock.IsVisible || clock.WindowState != WindowState.Normal) return;
                        var frame = clock.FrameSize ?? clock.ClientSize;
                        if (attempt < 12 && frame.Width <= clock.ClientSize.Width && frame.Height <= clock.ClientSize.Height)
                        {
                            DispatcherTimer.RunOnce(() => Align(attempt+1), TimeSpan.FromMilliseconds(16));
                            return;
                        }
                        Position(frame);
                    }
                    clock.Opened += (_,_) => Dispatcher.UIThread.Post(() => Align(0), DispatcherPriority.Loaded);
                }
                else clock.Opened += (_,_) => Position(clock.FrameSize ?? estimate);
            }
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancel.Click += (_,_) => clock.Close();
        clock.KeyDown += (_,e) => { if (e.Key == Key.Escape) { e.Handled = true; clock.Close(); } };
        clock.Closed += (_,_) => stop.Cancel();
        clock.Show();
        clock.Activate();
        try
        {
            var timer = Stopwatch.StartNew();
            for (long left = duration; left > 0; left = duration-timer.ElapsedMilliseconds)
            {
                long tenths = (left+99)/100;
                label.Text = $"{tenths/10m:0.#} 秒后截图";
                await Task.Delay((int)(left-(tenths-1)*100),stop.Token);
            }
            return !stop.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
        finally { if (clock.IsVisible) clock.Close(); }
    }
}
