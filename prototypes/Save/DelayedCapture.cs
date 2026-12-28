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
        var dialog = new Window { Title = "自定义截图", Width = 512, Height = 276,
            CanResize = false, CanMinimize = false, CanMaximize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new(0,3) };
        status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable("FlyPinWarning"));
        void Problem(string message)
        {
            status.Text = message + "\n按 F1 框选并复制错误信息。";
            status.IsVisible = true;
            dialog.Height = 340;
        }
        CapturePlan last;
        try { last = CapturePlan.Read(Portable.Data); }
        catch (Exception) { last = new(); Problem("无法读取上次设置，已恢复默认值。"); }
        var layout = new Grid { Margin = new(16,8), ColumnDefinitions = new("142,*,*"),
            RowDefinitions = new("41,41,41,41,41,Auto,*") };
        dialog.Content = layout;
        void Place(Control item,int column,int row,int span = 1)
        {
            Grid.SetRow(item,row);
            Grid.SetColumn(item,column);
            Grid.SetColumnSpan(item,span);
            item.Margin = new Thickness(3);
            item.VerticalAlignment = VerticalAlignment.Center;
            layout.Children.Add(item);
        }
        void Caption(int row,string label) => Place(new TextBlock { Text = label },0,row);
        static Button MakeButton(string label,string id, double width = double.NaN)
        {
            var button = new Button { Content = label, Name = id, Width = width, Height = 35,
                Padding = new Thickness(4,2), CornerRadius = new(9),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Bind(Button.BackgroundProperty,button.GetResourceObservable("FlyPinField"));
            button.Bind(Button.ForegroundProperty,button.GetResourceObservable("FlyPinLight"));
            return button;
        }
        TextBox Number(int column,int row,string name,string title,decimal n,int low,int high,bool fraction = false)
        {
            var culture = fraction ? CultureInfo.CurrentCulture : CultureInfo.InvariantCulture;
            string Format(decimal v) => v.ToString(fraction ? "0.0" : "0",culture);
            var field = new TextBox { Name = name, Text = Format(n), MaxLength = 10, Height = 34,
                TextAlignment = TextAlignment.Center, Padding = new Thickness(2,2), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(field,title);
            var less = MakeButton("−",name+"Less",30);
            var more = MakeButton("+",name+"More",30);
            less.Focusable = more.Focusable = false;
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
            Grid.SetColumn(field,1);
            Grid.SetColumn(more,2);
            Place(group,column,row);
            return field;
        }
        var placement = new ComboBox { Name = "capturePlacement", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "自由框选", portal ? "图像居中的指定尺寸" : "鼠标附近的指定尺寸", "指定坐标与尺寸" },
            SelectedIndex = last.Placement };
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
        var ratio = new CheckBox { Name = "captureRatio", Content = "锁定宽高比", IsChecked = last.LockRatio };
        Place(ratio,0,3);
        var presets = new ComboBox { Name = "capturePresets", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "尺寸预设…", "500 × 500", "640 × 480", "1280 × 720", "1920 × 1080" }, SelectedIndex = 0 };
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
        var cancel = MakeButton("取消","cancelCustomCapture",88);
        var copy = MakeButton("直接复制","copyCustomCapture",100);
        var start = MakeButton("开始截图","beginCustomCapture",116);
        start.Bind(Button.BackgroundProperty,start.GetResourceObservable("FlyPinMint"));
        start.Bind(Button.ForegroundProperty,start.GetResourceObservable("FlyPinAccentText"));
        start.IsDefault = true;
        cancel.IsCancel = true;
        Place(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6, Children = { cancel,copy,start } },0,6,3);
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
                dialog.Close(new Request(plan,direct,saved));
            }
            catch (Exception error) { Problem(error.Message); }
        }
        start.Click += (_,_) => Accept(false);
        copy.Click += (_,_) => Accept(true);
        cancel.Click += (_,_) => dialog.Close();
        dialog.Opened += (_,_) => { delay.Focus(); delay.SelectAll(); };
        using var stop = token.Register(() => Dispatcher.UIThread.Post(() => {
            if (dialog.IsVisible) dialog.Close();
        }));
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
            ShowInTaskbar = false, CanResize = false, CanMinimize = false, CanMaximize = false, Content = content,
            WindowStartupLocation = WindowStartupLocation.Manual };
        if (DesktopCapture.UsesPortal) clock.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        else
        {
            _ = DesktopCapture.Displays(clock.Screens,out var pointer);
            var screen = pointer is PixelPoint p ? clock.Screens.ScreenFromPoint(p) : clock.Screens.Primary;
            if (screen != null)
            {
                var work = screen.WorkingArea.Width > 0 ? screen.WorkingArea : screen.Bounds;
                double scale = OperatingSystem.IsMacOS() ? 1 : screen.Scaling;
                void Position()
                {
                    var size = clock.FrameSize ?? new Size(clock.Width,clock.Height+36);
                    clock.Position = new PixelPoint(Math.Max(work.X,work.Right-(int)Math.Ceiling((size.Width+18)*scale)),
                        Math.Max(work.Y,work.Bottom-(int)Math.Ceiling((size.Height+18)*scale)));
                }
                Position();
                clock.Opened += (_,_) => Position();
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
