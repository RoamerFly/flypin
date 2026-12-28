using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private const int MaxTitle = 96;
    private string? customTitle;
    private double normalOpacity = 1;
    private bool locked, shadowEnabled, throughPreference;
    private int ShadowPadding => shadowEnabled ? 8 : 0;
    private readonly MenuItem pass = new() { Header = "鼠标穿透", InputGesture = new KeyGesture(Key.P) };
    private readonly MenuItem close = new() { Header = "关闭贴图" };
    private readonly MenuItem lockItem = new() { Header = "锁定", InputGesture = new KeyGesture(Key.L) };
    private readonly MenuItem appearance = new() { Header = "贴图外观" };
    private readonly MenuItem opacityItem = new() { Header = "不透明度 100%" };
    private readonly MenuItem shadowItem = new() { Header = "开启阴影", InputGesture = new KeyGesture(Key.Y) };

    private static double NormalOpacity(double value) => double.IsFinite(value) ? Math.Clamp(value, .1, 1) : 1;

    private static string? CleanTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string title = new string(value.Where(c => !char.IsControl(c)).Take(MaxTitle).ToArray()).Trim();
        if (title.Length > 0 && char.IsHighSurrogate(title[^1])) title = title[..^1];
        return title.Length == 0 ? null : title;
    }

    private Layout CurrentLayout(PixelPoint point) => new(point.X, point.Y, zoom, selected,
        animation != null && paused ? frame : null, effects, Groups, GroupHidden, customTitle,
        normalOpacity, locked, shadowEnabled, throughPreference);

    private void RestoreAppearance(Layout layout)
    {
        customTitle = CleanTitle(layout.Title);
        normalOpacity = NormalOpacity(layout.Opacity);
        locked = layout.Locked;
        shadowEnabled = layout.Shadow;
        // Never silently make a restored pin unclickable. Keep a one-click
        // resume entry until the user enables pass-through or chooses Recover.
        throughPreference = layout.Through;
        RefreshAppearance();
        ResizeTo(zoom);
    }

    private void RefreshAppearance()
    {
        // GNOME/KWin identify an individual pin using its original opaque title.
        if (!DesktopCapture.UsesPortal)
            Title = customTitle == null ? "FlyPin 贴图" : "FlyPin 贴图 · " + customTitle;
        appearance.Header = customTitle == null ? "贴图外观" : "贴图外观 · " + customTitle;
        lockItem.Header = locked ? "解除锁定" : "锁定";
        close.IsEnabled = !locked;
        pass.Header = throughPreference && IsHitTestVisible ? "恢复上次鼠标穿透" : "鼠标穿透";
        shadowItem.Header = shadowEnabled ? "关闭阴影" : "开启阴影";
        opacityItem.Header = $"不透明度 {normalOpacity:P0}";
        Opacity = IsHitTestVisible ? normalOpacity : Math.Min(.8, normalOpacity);
        if (Content is Border border)
        {
            border.Margin = new Thickness(ShadowPadding);
            border.BoxShadow = shadowEnabled ? new BoxShadows(new BoxShadow {
                Blur = 6, OffsetY = 2, Color = Color.FromArgb(112, 0, 0, 0)
            }) : default;
        }
    }

    private void AddAppearance(List<MenuItem> menu)
    {
        var rename = new MenuItem { Header = "设置标题…", InputGesture = new KeyGesture(Key.F2) };
        rename.Click += (_, _) => RenamePin();
        lockItem.Click += (_, _) => ToggleLock();
        shadowItem.Click += (_, _) => ToggleShadow();
        foreach (int n in new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10 })
        {
            var choice = new MenuItem { Header = $"{n}%" };
            choice.Click += (_, _) => ChangeOpacity(n / 100d);
            opacityItem.Items.Add(choice);
        }
        appearance.Items.Add(rename);
        appearance.Items.Add(opacityItem);
        appearance.Items.Add(shadowItem);
        menu.Add(appearance);
        menu.Add(lockItem);
    }

    // The image view, file card and text card all start moves from their own headers.
    private new void BeginMoveDrag(PointerPressedEventArgs e)
    {
        if (!locked) base.BeginMoveDrag(e);
    }

    private bool AppearanceKey(KeyEventArgs e)
    {
        if (Editing || e.KeyModifiers != KeyModifiers.None) return false;
        switch (e.Key)
        {
            case Key.F2: RenamePin(); return true;
            case Key.L: ToggleLock(); return true;
            case Key.Y: ToggleShadow(); return true;
            default: return false;
        }
    }

    private void ToggleLock()
    {
        locked = !locked;
        RefreshAppearance();
        SaveLayout();
        report(locked ? "贴图已锁定。右键选择“解除锁定”，或按 L 解锁。" : "已解除贴图锁定。");
    }

    private void ChangeOpacity(double value)
    {
        normalOpacity = NormalOpacity(value);
        RefreshAppearance();
        ScheduleSave();
    }

    private void ToggleShadow()
    {
        int old = ShadowPadding;
        shadowEnabled = !shadowEnabled;
        RefreshAppearance();
        ResizeTo(zoom);
        if (!DesktopCapture.UsesPortal)
        {
            int delta = (int)Math.Round((old - ShadowPadding) * RenderScaling);
            Position = new PixelPoint(Position.X + delta, Position.Y + delta);
        }
        SaveLayout();
    }

    private async void RenamePin()
    {
        try
        {
            var field = new TextBox { Text = customTitle ?? "", MaxLength = MaxTitle, PlaceholderText = "留空恢复默认标题" };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var save = new Button { Content = "确定", IsDefault = true };
            save.Classes.Add("accent");
            var dialog = new Window {
                Title = "设置贴图标题", Width = 360, CanResize = false, Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
                Content = new StackPanel { Margin = new(18), Spacing = 12, Children = {
                    field, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } }
                } }
            };
            dialog.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
            save.Click += (_, _) => dialog.Close(true);
            cancel.Click += (_, _) => dialog.Close(false);
            if (!await dialog.ShowDialog<bool>(this) || exiting) return;
            customTitle = CleanTitle(field.Text);
            RefreshAppearance();
            SaveLayout();
        }
        catch (Exception error) { report("无法设置贴图标题。" + error.Message); }
    }
}
