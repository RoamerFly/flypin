using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

// Keep the order used by the original selection preferences.
internal enum SelectionMouseAction { None, Copy, Pin, Save, Recognize, QuickSave, Cancel }

internal sealed record SelectionMouseSettings(
    [property: JsonRequired] SelectionMouseAction DoubleClick = SelectionMouseAction.Copy,
    [property: JsonRequired] SelectionMouseAction MiddleClick = SelectionMouseAction.None)
{
    internal const string FileName = ProfilePreferences.MouseFile;
    internal static SelectionMouseSettings Defaults { get; } = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private SelectionMouseSettings Checked()
    {
        if (!Enum.IsDefined(DoubleClick) || !Enum.IsDefined(MiddleClick))
            throw new InvalidDataException("选区鼠标动作超出范围。");
        return this;
    }

    private static string Location(string data)
    {
        var file = new FileInfo(Path.Combine(data, FileName));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName)) throw new IOException("选区鼠标设置不能是链接或目录。");
        return file.FullName;
    }

    internal static SelectionMouseSettings Read(string data)
    {
        try
        {
            using var input = File.Open(Location(data), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > 4096) throw new InvalidDataException("选区鼠标设置大小异常。");
            return JsonSerializer.Deserialize<SelectionMouseSettings>(input, Json)?.Checked()
                ?? throw new InvalidDataException("选区鼠标设置为空。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new InvalidDataException("选区鼠标设置无法识别。", error); }

        var old = LegacyPreferences.Load(data);
        SelectionMouseAction ActionFor(string key, SelectionMouseAction fallback)
        {
            if (old.Value(key)?.Trim() is not string value) return fallback;
            if (value.Contains(',') || !Enum.TryParse<SelectionMouseAction>(value, out var action) ||
                !Enum.IsDefined(action)) throw new InvalidDataException("旧版选区鼠标动作无效。");
            return action;
        }
        return new(ActionFor("CaptureDoubleClick", Defaults.DoubleClick),
            ActionFor("CaptureMiddleClick", Defaults.MiddleClick));
    }

    internal void Store(string data)
    {
        Checked();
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
    private async Task ConfigureSelectionMouse(Window owner)
    {
        var dialog = new Window { Title = "选区鼠标动作", Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
        string[] labels = ["无动作", "复制截图", "置顶贴图", "打开保存编辑器", "识字", "快速保存", "取消截图"];
        var panel = new StackPanel { Margin = new(22), Spacing = 14 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "仅在微调中的选区内生效。可在“截图”中设置松开鼠标后显示选区工具栏。按住 Shift 松开鼠标可临时反转。" });
        ComboBox AddChoice(string title)
        {
            var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            var choice = new ComboBox { ItemsSource = labels, Width = 190 };
            AutomationProperties.SetName(choice, title);
            Grid.SetColumn(choice, 1);
            panel.Children.Add(new Grid { ColumnDefinitions = new("*,Auto"), Children = { label, choice } });
            return choice;
        }
        var twice = AddChoice("左键双击");
        var middle = AddChoice("中键单击");
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        panel.Children.Add(feedback);
        void Display(SelectionMouseSettings value)
        {
            twice.SelectedIndex = (int)value.DoubleClick;
            middle.SelectedIndex = (int)value.MiddleClick;
        }
        try { Display(SelectionMouseSettings.Read(Portable.Data)); }
        catch (Exception error)
        {
            Display(SelectionMouseSettings.Defaults);
            feedback.Text = error.Message + " 已显示默认值，保存后才会替换。";
        }
        var reset = new Button { Content = "恢复默认" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存设置", IsDefault = true, Classes = { "accent" } };
        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(save, 3);
        panel.Children.Add(new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 10,
            Children = { reset, cancel, save } });
        reset.Click += (_, _) =>
        {
            Display(SelectionMouseSettings.Defaults);
            feedback.Text = "已恢复默认值，保存后生效。";
        };
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += (_, _) =>
        {
            try
            {
                new SelectionMouseSettings((SelectionMouseAction)twice.SelectedIndex,
                    (SelectionMouseAction)middle.SelectedIndex).Store(Portable.Data);
                dialog.Close(true);
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        dialog.Content = panel;
        await ShowSettingsDialog(dialog, owner);
    }
}
