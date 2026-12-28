using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using FlyPin.Core;
using System.Diagnostics;
using System.Globalization;

namespace FlyPin.Desktop;

internal static class DelayedCapture
{
    internal sealed record Request(CapturePlan Plan, bool Direct, bool Remembered);

    internal static int DefaultSeconds(string data) =>
        CaptureDelay.LegacyDefault(HistorySettings.LegacyValue(data, "Delay"));

    internal static async Task<Request?> Choose(SaveWindow owner, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;
        bool portal = DesktopCapture.UsesPortal;
        var dialog = new Window { Title = "自定义 / 延时截图", Width = 520, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 44,
            Text = portal ? "坐标以授权图像左上角为原点。居中模式可拖动定位。" :
                OperatingSystem.IsMacOS() ? "坐标使用桌面点，宽高使用截图像素。选区需在同一屏幕内。" :
                "坐标以主屏左上角为原点，允许负数。计时结束后定位鼠标。" };
        bool failed = false;
        void Problem(string message)
        {
            failed = true;
            status.Text = message + "\n按 F1 框选并复制错误信息。";
        }
        CapturePlan last;
        try { last = CapturePlan.Read(Portable.Data); }
        catch (Exception) { last = new(); Problem("无法读取上次设置，已恢复默认值。"); }
        TextBox Field(decimal n, string label, CultureInfo? culture = null)
        {
            var field = new TextBox { Text = n.ToString("0.#", culture ?? CultureInfo.InvariantCulture),
                Width = 151, MaxLength = 10 };
            Avalonia.Automation.AutomationProperties.SetName(field,label);
            return field;
        }
        var placement = new ComboBox { Width = 314, ItemsSource = new[] { "自由框选",
            portal ? "图像居中，指定尺寸" : "鼠标附近，指定尺寸", "指定坐标与尺寸" }, SelectedIndex = last.Placement };
        TextBox x = Field(last.X,"左上角 X"), y = Field(last.Y,"左上角 Y");
        TextBox width = Field(last.Width,"宽度"), height = Field(last.Height,"高度");
        var delay = Field(last.Seconds,"延时秒数，精确到 0.1 秒", CultureInfo.CurrentCulture);
        delay.PlaceholderText = $"例如 {2.5m:0.0}";
        var ratio = new CheckBox { Content = "锁定宽高比", IsChecked = last.LockRatio };
        var presets = new ComboBox { Width = 151, ItemsSource = new[] { "尺寸预设", "500 × 500", "640 × 480",
            "1280 × 720", "1920 × 1080" }, SelectedIndex = 0 };
        var swap = new Button { Content = "交换宽高" };
        var start = new Button { Content = "开始截图", IsDefault = true };
        var copy = new Button { Content = "直接复制" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        start.Classes.Add("accent");
        void Update()
        {
            bool fixedSize = placement.SelectedIndex != 0;
            x.IsEnabled = y.IsEnabled = placement.SelectedIndex == 2;
            width.IsEnabled = height.IsEnabled = ratio.IsEnabled = swap.IsEnabled = fixedSize;
            copy.IsEnabled = fixedSize && !(portal && placement.SelectedIndex == 1);
        }
        placement.SelectionChanged += (_,_) => Update();
        Update();
        presets.SelectionChanged += (_,_) => {
            if (presets.SelectedIndex <= 0) return;
            var parts = ((string)presets.SelectedItem!).Split(" × ");
            width.Text = parts[0];
            height.Text = parts[1];
            if (placement.SelectedIndex == 0) placement.SelectedIndex = 1;
            presets.SelectedIndex = 0;
        };
        swap.Click += (_,_) => (width.Text,height.Text) = (height.Text,width.Text);
        int Number(TextBox field) => int.TryParse(field.Text?.Trim(),NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,out var n) ? n : throw new InvalidDataException("请填写整数。");
        void Accept(bool direct)
        {
            int mode = placement.SelectedIndex;
            if (direct && !copy.IsEnabled) return;
            try
            {
                var plan = new CapturePlan(mode,mode == 2 ? Number(x) : last.X,mode == 2 ? Number(y) : last.Y,
                    mode != 0 ? Number(width) : last.Width,mode != 0 ? Number(height) : last.Height,
                    ratio.IsChecked == true,CaptureDelay.Parse(delay.Text, CultureInfo.CurrentCulture)).Validate();
                if (mode == 2 && !portal)
                {
                    var (areas,index) = DesktopCapture.Displays(owner.Screens);
                    plan.Source(areas,index,ReviewAnchor.CurrentBackend);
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
        StackPanel Row(string title, params Control[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new TextBlock { Text = title, Width = 132, VerticalAlignment = VerticalAlignment.Center });
            foreach (var item in items) row.Children.Add(item);
            return row;
        }
        dialog.Content = new StackPanel { Margin = new(24), Spacing = 14, Children = {
            Row("初始选区",placement), Row("左上角 X / Y",x,y), Row("宽 / 高（像素）",width,height),
            Row("尺寸工具",presets,swap), Row("延时（0–60 秒）",delay,ratio), status,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10, Children = { cancel,copy,start } }
        }};
        dialog.Opened += (_,_) => { delay.Focus(); delay.SelectAll(); };
        using var stop = token.Register(() => Dispatcher.UIThread.Post(() => {
            if (dialog.IsVisible) dialog.Close();
        }));
        // The main capture is already pending. Only route a second capture
        // to this dialog after an error, leaving repeated setup commands idle.
        return await owner.ShowCapturableDialog<Request?>(dialog, owner, () => failed, token);
    }

    internal static async Task<bool> Wait(decimal seconds, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (seconds == 0) return true;
        int duration = (int)(CaptureDelay.Validate(seconds) * 1000);
        var label = new TextBlock { Text = $"{seconds:0.#} 秒后截图", FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center };
        var cancel = new Button { Content = "取消 Esc" };
        var clock = new Window { Title = "截图倒计时", Topmost = true, Width = 296, Height = 88,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, CanResize = false,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children = { label, cancel } } };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancel.Click += (_, _) => clock.Close();
        clock.KeyDown += (_, e) => { if (e.Key == Key.Escape) clock.Close(); };
        clock.Closed += (_, _) => stop.Cancel();
        clock.Show();
        clock.Activate();
        try
        {
            // Anchor every tick to the same deadline so UI scheduling delays
            // don't accumulate across a long countdown.
            var timer = Stopwatch.StartNew();
            for (long left = duration; left > 0; left = duration - timer.ElapsedMilliseconds)
            {
                long tenths = (left + 99) / 100;
                label.Text = $"{tenths / 10m:0.#} 秒后截图";
                await Task.Delay((int)(left - (tenths - 1) * 100), stop.Token);
            }
            return !stop.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
        finally { if (clock.IsVisible) clock.Close(); }
    }
}
