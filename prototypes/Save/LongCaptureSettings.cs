using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed record LongCaptureSettings(
    [property: JsonRequired] bool LongHorizontal = false,
    [property: JsonRequired] bool LongTrimReverse = false,
    [property: JsonRequired] bool LongIncludeCursor = true,
    [property: JsonRequired] bool LongShortcuts = true)
{
    internal const string FileName = ProfilePreferences.LongCaptureFile;
    internal static LongCaptureSettings Defaults { get; } = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string Location(string data)
    {
        var file = new FileInfo(Path.Combine(data, FileName));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName)) throw new IOException("长截图设置不能是链接或目录。");
        return file.FullName;
    }

    internal static LongCaptureSettings Read(string data)
    {
        try
        {
            using var stream = File.Open(Location(data), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > 4096) throw new InvalidDataException("长截图设置大小异常。");
            return JsonSerializer.Deserialize<LongCaptureSettings>(stream, Json)
                ?? throw new InvalidDataException("长截图设置为空。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new InvalidDataException("长截图设置无法识别。", error); }

        var old = LegacyPreferences.Load(data);
        bool Flag(string key, bool fallback) => old.Value(key)?.Trim() switch
        {
            null => fallback,
            "1" or "true" => true,
            "0" or "false" => false,
            _ => throw new InvalidDataException("旧版长截图开关无效。")
        };
        return new(Flag(nameof(LongHorizontal), Defaults.LongHorizontal),
            Flag(nameof(LongTrimReverse), Defaults.LongTrimReverse),
            Flag(nameof(LongIncludeCursor), Defaults.LongIncludeCursor),
            Flag(nameof(LongShortcuts), Defaults.LongShortcuts));
    }

    internal void Store(string data)
    {
        Directory.CreateDirectory(data);
        string path = Location(data);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                JsonSerializer.Serialize(output, this, Json);
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public partial class SaveWindow
{
    private bool allowSharedWheel;

    private async Task ConfigureLongCapture(Window owner)
    {
        bool portal = DesktopCapture.UsesPortal;
        var dialog = new Window { Title = "长截图设置", Width = 480, Height = portal ? 510 : 380,
            MinWidth = 380, MinHeight = 310, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        static TextBlock Note(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        var direction = new ComboBox { ItemsSource = new[] { "纵向", "横向" }, Width = 136 };
        AutomationProperties.SetName(direction, "默认拼接方向");
        var axis = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Note("默认拼接方向"), direction } };
        Grid.SetColumn(direction, 1);
        var trim = new CheckBox { Content = "反向滚动时裁去末端" };
        var cursor = new CheckBox { Content = "长图保留一个鼠标指针", IsVisible = !portal || PortalMonitor.SupportsCursor };
        if (portal) ToolTip.SetTip(cursor, "下次共享窗口时生效，需要桌面支持单独提供指针。");
        var shortcuts = new CheckBox { Content = "启用长截图控制窗快捷键" };
        var fields = new StackPanel { Spacing = 9, Margin = new(0, 0, 12, 0), Children = {
            axis, trim, cursor, shortcuts,
            Note("控制窗获得焦点时，A 切换自动滚动，E 完成截图。Esc 始终可以取消。")
        } };
        var sharedWheel = new CheckBox { Content = "允许共享窗口长截图自动滚动（仅本次运行）",
            IsChecked = portal && allowSharedWheel };
        if (portal)
        {
            fields.Children.Add(new Separator());
            fields.Children.Add(sharedWheel);
            fields.Children.Add(Note("勾选并保存后将开启主窗口的“自动长截图”。开始共享时，还需要在系统中授权远程桌面指针控制。"));
            fields.Children.Add(Note("只有主动点击“自动”或按 A 开启自动滚动，FlyPin 才会把指针移到共享选区中心并滚动。取消勾选立即关闭指针控制，重启后也会关闭。"));
            sharedWheel.IsCheckedChanged += (_, _) =>
            {
                if (sharedWheel.IsChecked != true) allowSharedWheel = false;
            };
        }
        var feedback = Note("");
        var reset = new Button { Content = "恢复默认" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存设置", IsDefault = true, Classes = { "accent" } };
        var footer = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 10,
            Children = { reset, cancel, save } };
        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(save, 3);
        dialog.Content = new Grid { Margin = new(22), RowDefinitions = new("*,Auto,Auto"), RowSpacing = 10,
            Children = { new ScrollViewer { Content = fields }, feedback, footer } };
        Grid.SetRow(feedback, 1);
        Grid.SetRow(footer, 2);

        void Display(LongCaptureSettings value)
        {
            direction.SelectedIndex = value.LongHorizontal ? 1 : 0;
            trim.IsChecked = value.LongTrimReverse;
            cursor.IsChecked = value.LongIncludeCursor;
            shortcuts.IsChecked = value.LongShortcuts;
        }
        try { Display(LongCaptureSettings.Read(Portable.Data)); }
        catch (Exception error)
        {
            Display(LongCaptureSettings.Defaults);
            feedback.Text = error.Message + " 已显示默认值，保存后才会替换。";
        }
        reset.Click += (_, _) =>
        {
            Display(LongCaptureSettings.Defaults);
            sharedWheel.IsChecked = false;
            feedback.Text = "已恢复默认值，保存后生效。";
        };
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += (_, _) =>
        {
            try
            {
                new LongCaptureSettings(direction.SelectedIndex == 1, trim.IsChecked == true,
                    cursor.IsChecked == true, shortcuts.IsChecked == true).Store(Portable.Data);
                allowSharedWheel = portal && sharedWheel.IsChecked == true;
                if (allowSharedWheel) WindowSharing.IsChecked = true;
                dialog.Close(true);
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        await ShowSettingsDialog(dialog, owner);
    }
}
