using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed record CaptureGuideSettings(
    [property: JsonRequired] int GuideMode = 0,
    [property: JsonRequired] bool GuideCursor = true,
    [property: JsonRequired] bool GuideCenter = true,
    [property: JsonRequired] bool GuideEdges = true,
    [property: JsonRequired] bool GuideThirds = false,
    [property: JsonRequired] bool GuideMagnifier = true,
    [property: JsonRequired] int MagnifierZoom = 11,
    [property: JsonRequired] bool CaptureDetectElements = true,
    [property: JsonRequired] bool NestedCaptureCursor = true)
{
    internal const string FileName = ProfilePreferences.GuideFile;
    // A portal screenshot supplies pixels without native window identities.
    internal static string SnapPreference => DesktopCapture.UsesPortal
        ? "优先吸附图像内框（F2 临时切换）" : "优先吸附到控件（F2 临时切换）";
    internal static string SnapShortcut => DesktopCapture.UsesPortal
        ? "F2 切换内外框，确认全屏窗口时切换整窗" : "F2 临时切换控件或整窗吸附";
    internal static CaptureGuideSettings Defaults { get; } = new();
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private CaptureGuideSettings Checked()
    {
        if (GuideMode is < 0 or > 2 || MagnifierZoom is < 1 or > 100)
            throw new InvalidDataException("辅助线模式或放大倍数超出范围。");
        return this;
    }

    private static string Location(string data)
    {
        var file = new FileInfo(Path.Combine(data, FileName));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName)) throw new IOException("截图辅助设置不能是链接或目录。");
        return file.FullName;
    }

    internal static CaptureGuideSettings Read(string data)
    {
        try
        {
            using var stream = File.Open(Location(data), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > 4096) throw new InvalidDataException("截图辅助设置大小异常。");
            return JsonSerializer.Deserialize<CaptureGuideSettings>(stream, Json)?.Checked()
                ?? throw new InvalidDataException("截图辅助设置为空。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new InvalidDataException("截图辅助设置无法识别。", error); }

        // Consult one legacy snapshot only when there is no desktop override.
        var old = LegacyPreferences.Load(data);
        bool Flag(string key, bool fallback) => old.Value(key)?.Trim() switch
        {
            null => fallback,
            "1" or "true" => true,
            "0" or "false" => false,
            _ => throw new InvalidDataException("旧版截图辅助开关无效。")
        };
        int Number(string key, int fallback)
        {
            if (old.Value(key) is not string text) return fallback;
            return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                ? number : throw new InvalidDataException("旧版截图辅助数值无效。");
        }
        return new CaptureGuideSettings(
            Number(nameof(GuideMode), Defaults.GuideMode),
            Flag(nameof(GuideCursor), Defaults.GuideCursor),
            Flag(nameof(GuideCenter), Defaults.GuideCenter),
            Flag(nameof(GuideEdges), Defaults.GuideEdges),
            Flag(nameof(GuideThirds), Defaults.GuideThirds),
            Flag(nameof(GuideMagnifier), Defaults.GuideMagnifier),
            Number(nameof(MagnifierZoom), Defaults.MagnifierZoom),
            Flag(nameof(CaptureDetectElements), Defaults.CaptureDetectElements),
            Flag(nameof(NestedCaptureCursor), Defaults.NestedCaptureCursor)).Checked();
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
    private async Task ConfigureGuides(Window owner)
    {
        var dialog = new Window { Title = "截图辅助与吸附", Width = 490, Height = 475,
            MinWidth = 380, MinHeight = 330, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        static TextBlock Note(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        var mode = new ComboBox { ItemsSource = new[] { "按住 Alt 显示", "始终显示", "关闭" }, MinWidth = 160 };
        AutomationProperties.SetName(mode, "显示辅助线");
        var show = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Note("选区辅助线"), mode } };
        Grid.SetColumn(mode, 1);
        var cursor = new CheckBox { Content = "光标十字线" };
        var center = new CheckBox { Content = "选区中心线" };
        var edges = new CheckBox { Content = "选区边缘延长线" };
        var thirds = new CheckBox { Content = "三分构图网格" };
        var magnifier = new CheckBox { Content = "光标放大镜" };
        var zoom = new TextBox { Width = 68, MaxLength = 4 };
        AutomationProperties.SetName(zoom, "放大倍数");
        var amount = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { zoom, Note("倍（1–100）") } };
        var guides = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto,Auto"),
            RowSpacing = 6, Children = { cursor, center, edges, thirds, magnifier, amount } };
        for (int i = 0; i < guides.Children.Count; i++)
        {
            Grid.SetColumn(guides.Children[i], i % 2);
            Grid.SetRow(guides.Children[i], i / 2);
        }
        var detect = new CheckBox { Content = CaptureGuideSettings.SnapPreference };
        var nested = new CheckBox { Content = "多层截图保留十字光标" };
        var body = new ScrollViewer { Content = new StackPanel { Spacing = 10, Margin = new(0, 0, 12, 0),
            Children = { show, guides, new Separator(), detect, nested,
                Note("开启后，框选时再按 F1 截图，会在上一层的指针位置画出十字标记。系统鼠标图标不会被记录。") } } };
        var feedback = Note("");
        var reset = new Button { Content = "恢复默认" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var save = new Button { Content = "保存设置", IsDefault = true, Classes = { "accent" } };
        var footer = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 10,
            Children = { reset, cancel, save } };
        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(save, 3);
        dialog.Content = new Grid { Margin = new(22), RowDefinitions = new("*,Auto,Auto"), RowSpacing = 10,
            Children = { body, feedback, footer } };
        Grid.SetRow(feedback, 1);
        Grid.SetRow(footer, 2);

        int lastZoom = CaptureGuideSettings.Defaults.MagnifierZoom;
        void Refresh()
        {
            guides.IsEnabled = mode.SelectedIndex != 2;
            amount.IsEnabled = magnifier.IsChecked == true;
            if (!guides.IsEnabled || !amount.IsEnabled) zoom.Text = lastZoom.ToString(CultureInfo.InvariantCulture);
        }
        void Display(CaptureGuideSettings value)
        {
            lastZoom = value.MagnifierZoom;
            mode.SelectedIndex = value.GuideMode;
            cursor.IsChecked = value.GuideCursor;
            center.IsChecked = value.GuideCenter;
            edges.IsChecked = value.GuideEdges;
            thirds.IsChecked = value.GuideThirds;
            magnifier.IsChecked = value.GuideMagnifier;
            zoom.Text = value.MagnifierZoom.ToString(CultureInfo.InvariantCulture);
            detect.IsChecked = value.CaptureDetectElements;
            nested.IsChecked = value.NestedCaptureCursor;
            Refresh();
        }
        try { Display(CaptureGuideSettings.Read(Portable.Data)); }
        catch (Exception error)
        {
            Display(CaptureGuideSettings.Defaults);
            feedback.Text = error.Message + " 已显示默认值，保存后才会替换。";
        }
        mode.SelectionChanged += (_, _) => Refresh();
        magnifier.IsCheckedChanged += (_, _) => Refresh();
        zoom.TextChanging += (_, _) =>
        {
            if (int.TryParse(zoom.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 100)
                lastZoom = n;
        };
        reset.Click += (_, _) =>
        {
            Display(CaptureGuideSettings.Defaults);
            feedback.Text = "已恢复默认值，保存后生效。";
        };
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += (_, _) =>
        {
            if (!int.TryParse(zoom.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > 100)
            {
                feedback.Text = "放大倍数请填 1 至 100 之间的整数。";
                zoom.Focus();
                zoom.SelectAll();
                return;
            }
            try
            {
                new CaptureGuideSettings(mode.SelectedIndex, cursor.IsChecked == true, center.IsChecked == true,
                    edges.IsChecked == true, thirds.IsChecked == true, magnifier.IsChecked == true, n,
                    detect.IsChecked == true, nested.IsChecked == true).Store(Portable.Data);
                dialog.Close(true);
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        await ShowSettingsDialog(dialog, owner);
    }
}
