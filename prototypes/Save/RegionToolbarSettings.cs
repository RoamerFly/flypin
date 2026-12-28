using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal enum RegionButtonPlace { Bar, More, Hidden }
internal sealed record RegionButton(RegionAction Action, RegionButtonPlace Place);

internal sealed record RegionToolbarSettings(bool TextButtons, RegionButton[] Items, bool IncludeCursor = false)
{
    internal const string FileName = ProfilePreferences.ToolbarFile;
    // Preserve the original identifiers for settings.xml and its exact visual order.
    private static readonly (string Id, RegionAction Action, string Label)[] Layout =
    [
        ("ink-box",RegionAction.Box,"矩形"), ("ink-arrow",RegionAction.Arrow,"箭头"),
        ("ink-pen",RegionAction.Pen,"画笔"), ("ink-eraser",RegionAction.Erase,"橡皮擦"),
        ("inkOptions",RegionAction.Annotate,"标注工具"), ("undoInk",RegionAction.Undo,"撤销"),
        ("actionEdit",RegionAction.Edit,"送到工作台"), ("actionLong",RegionAction.Scroll,"长截图"),
        ("actionRecord",RegionAction.Record,"录屏"), ("actionPin",RegionAction.Pin,"贴图"),
        ("actionSave",RegionAction.Save,"保存"), ("actionTranslate",RegionAction.Translate,"翻译"),
        ("actionCopyText",RegionAction.Ocr,"识字"), ("actionAsk",RegionAction.Ask,"问答"),
        ("refreshFrame",RegionAction.Refresh,"刷新"), ("actionCopy",RegionAction.Copy,"复制"),
        ("cancel",RegionAction.Cancel,"取消"), ("actionQuickSave",RegionAction.QuickSave,"快速保存"),
        ("actionPrint",RegionAction.Print,"打印"), ("scrollAcross",RegionAction.ScrollHorizontal,"横向长截图")
    ];
    private static readonly RegionAction[] Order = Layout.Select(item => item.Action).ToArray();
    internal static bool RequiresMedia(RegionAction action) =>
        action is RegionAction.Scroll or RegionAction.ScrollHorizontal or RegionAction.Record;

    internal static RegionToolbarSettings Defaults => new(false, Order.Select(action =>
        new RegionButton(action, action switch {
            RegionAction.QuickSave => RegionButtonPlace.More,
            RegionAction.Print or RegionAction.ScrollHorizontal => RegionButtonPlace.Hidden,
            _ => RegionButtonPlace.Bar
        })).ToArray());

    internal const string VisibilityHint = "请至少保留一个长截图和录屏以外的操作，放在工具栏或更多菜单中。";
    internal bool HasGeneralAction() => Items.Any(item =>
        item.Place != RegionButtonPlace.Hidden && !RequiresMedia(item.Action));

    internal static string Label(RegionAction action) => Layout.First(item => item.Action == action).Label;

    private static RegionToolbarSettings Upgrade(RegionToolbarSettings settings)
    {
        if (settings.Items is not { Length: 7 or 8 or 11 } items) return settings;
        // Only migrate exact historical action sets. Never silently repair damaged layouts.
        RegionAction[] previous = [RegionAction.Copy,RegionAction.Pin,RegionAction.Ocr,
            RegionAction.Ask,RegionAction.Annotate,RegionAction.QuickSave,RegionAction.Edit,
            RegionAction.Translate,RegionAction.Scroll,RegionAction.ScrollHorizontal,RegionAction.Record];
        if (items.Any(item => item == null) ||
            !previous.Take(items.Length).ToHashSet().SetEquals(items.Select(i => i.Action)) ||
            !settings.HasGeneralAction()) return settings;
        var standard = items.Length == 11 && items.Select(i => i.Action).SequenceEqual(new[] {
            RegionAction.Copy,RegionAction.Pin,RegionAction.Ocr,RegionAction.Translate,RegionAction.Ask,
            RegionAction.Annotate,RegionAction.QuickSave,RegionAction.Edit,
            RegionAction.Scroll,RegionAction.ScrollHorizontal,RegionAction.Record }) &&
            items.All(i => i.Place == (RequiresMedia(i.Action) ? RegionButtonPlace.More : RegionButtonPlace.Bar));
        if (standard) return Defaults with { TextButtons = settings.TextButtons, IncludeCursor = settings.IncludeCursor };
        // In the prototype Edit opened the save dialog, not the workbench.
        var migrated = items.Select(i => i.Action == RegionAction.Edit ? i with { Action = RegionAction.Save } : i).ToList();
        migrated.AddRange(Defaults.Items.Where(i => !migrated.Any(saved => saved.Action == i.Action)).ToArray());
        return settings with { Items = migrated.ToArray() };
    }

    private static RegionToolbarSettings FromLegacy(LegacyPreferences preferences)
    {
        bool text = preferences.Value("CaptureTextButtons")?.Trim() switch {
            null or "false" or "0" => false,
            "true" or "1" => true,
            _ => throw new InvalidDataException("旧版选区工具栏样式无法识别。")
        };
        var saved = preferences.Value("CaptureToolbarLayout");
        bool cursor = preferences.Value("CaptureCursor")?.Trim() switch {
            null or "false" or "0" => false,
            "true" or "1" => true,
            _ => throw new InvalidDataException("旧版截图鼠标设置无法识别。")
        };
        var result = Defaults with { TextButtons = text, IncludeCursor = cursor };
        if (string.IsNullOrEmpty(saved)) return result;
        var remaining = Layout.ToDictionary(item => item.Id,item => item.Action);
        var order = new List<RegionButton>();
        foreach (var token in saved.Split(','))
        {
            var pair = token.Split(':');
            if (!remaining.Remove(pair[0],out var action)) continue;
            var place = pair.Length == 2 ? pair[1] switch {
                "menu" => RegionButtonPlace.More, "hide" => RegionButtonPlace.Hidden, _ => RegionButtonPlace.Bar
            } : RegionButtonPlace.Bar;
            order.Add(new(action,place));
        }
        order.AddRange(result.Items.Where(i => remaining.ContainsValue(i.Action)));
        return (result with { Items = order.ToArray() }).Checked();
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal string Encode() => JsonSerializer.Serialize(Checked(), Json);

    private RegionToolbarSettings Checked()
    {
        if (Items == null || Items.Length != Order.Length ||
            Items.Any(item => item == null || !Enum.IsDefined(item.Place)) ||
            !Order.ToHashSet().SetEquals(Items.Select(item => item.Action)))
            throw new InvalidDataException("选区工具栏的操作缺失、重复或无法识别。");
        if (!HasGeneralAction()) throw new InvalidDataException(VisibilityHint);
        return this;
    }

    private static string Location(string data)
    {
        var file = new FileInfo(Path.Combine(data, FileName));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName)) throw new IOException("选区工具栏设置不能是链接或目录。");
        return file.FullName;
    }

    internal string LegacyLayout() => string.Join(",", Items.Select(item =>
        Layout.First(row => row.Action == item.Action).Id + (item.Place switch
        {
            RegionButtonPlace.More => ":menu", RegionButtonPlace.Hidden => ":hide", _ => ""
        })));

    internal static RegionToolbarSettings Read(string data)
    {
        try
        {
            using var stream = File.Open(Location(data), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 0 or > 4096) throw new InvalidDataException("选区工具栏设置大小异常。");
            var settings = JsonSerializer.Deserialize<RegionToolbarSettings>(stream, Json)
                ?? throw new InvalidDataException("选区工具栏设置为空。");
            return Upgrade(settings).Checked();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new InvalidDataException("选区工具栏设置无法识别。", error); }

        return FromLegacy(LegacyPreferences.Load(data));
    }

    internal void Store(string data)
    {
        Checked();
        Directory.CreateDirectory(data);
        string path = Location(data);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, this, Json);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public partial class SaveWindow
{
    private Task ConfigureRegionToolbar(Window owner, RegionToolbarSettings? initial = null,
        Action<RegionToolbarSettings>? accept = null) =>
        ShowToolbarSettings(owner, dialog => ShowSettingsDialog(dialog,owner), initial, accept);

    internal static async Task ShowToolbarSettings(Window owner, Func<Window,Task>? show = null,
        RegionToolbarSettings? initial = null, Action<RegionToolbarSettings>? accept = null)
    {
        var dialog = new Window { Title = "选区工具栏", Width = 480, Height = 555,
            MinWidth = 410, MinHeight = 330, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        static TextBlock Note(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        var feedback = Note("");
        RegionToolbarSettings draft;
        try { draft = initial == null ? RegionToolbarSettings.Read(Portable.Data) :
            initial with { Items = initial.Items.ToArray() }; }
        catch (Exception error)
        {
            draft = RegionToolbarSettings.Defaults;
            feedback.Text = error.Message + " 已显示默认值，保存后才会替换。";
        }
        var style = new ComboBox { ItemsSource = new[] { "图标按钮", "文字按钮" },
            SelectedIndex = draft.TextButtons ? 1 : 0, Width = 132 };
        AutomationProperties.SetName(style, "选区工具栏样式");
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Note("按钮样式"), style } };
        Grid.SetColumn(style, 1);
        var rows = new StackPanel { Spacing = 8 };
        var controls = new List<(TextBlock Label, ComboBox Place, Button Up, Button Down)>();
        var save = new Button { Content = "保存设置", IsDefault = true, Classes = { "accent" } };

        void CheckVisibility()
        {
            save.IsEnabled = draft.HasGeneralAction();
            feedback.Text = save.IsEnabled ? "" : RegionToolbarSettings.VisibilityHint;
        }
        bool refreshing = false;
        void Display()
        {
            refreshing = true;
            for (int i = 0; i < controls.Count; i++)
            {
                var (label, place, up, down) = controls[i];
                var name = RegionToolbarSettings.Label(draft.Items[i].Action);
                label.Text = name;
                place.SelectedIndex = (int)draft.Items[i].Place;
                AutomationProperties.SetName(place, name + "的位置");
                AutomationProperties.SetName(up, "上移" + name);
                AutomationProperties.SetName(down, "下移" + name);
            }
            refreshing = false;
        }
        void Move(int from, int to)
        {
            if (to < 0 || to >= controls.Count || from == to) return;
            var items = draft.Items;
            var moving = items[from];
            if (to > from) Array.Copy(items, from + 1, items, from, to - from);
            else Array.Copy(items, to, items, to + 1, from - to);
            items[to] = moving;
            Display();
            var row = controls[to];
            var move = to < from ? row.Up : row.Down;
            if (move.IsEnabled) move.Focus();
            else row.Place.Focus();
        }
        for (int i = 0; i < draft.Items.Length; i++)
        {
            int index = i;
            var name = Note("");
            var grip = new Border { Background = Brushes.Transparent, Child = name,
                Cursor = new Cursor(StandardCursorType.SizeAll) };
            ToolTip.SetTip(grip, "拖动操作名称调整顺序");
            var place = new ComboBox { ItemsSource = new[] { "工具栏", "更多菜单", "隐藏" }, Width = 122 };
            var up = new Button { Content = "上移", IsEnabled = i > 0 };
            var down = new Button { Content = "下移", IsEnabled = i < draft.Items.Length - 1 };
            var row = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 8,
                Children = { grip, place, up, down } };
            Grid.SetColumn(place, 1);
            Grid.SetColumn(up, 2);
            Grid.SetColumn(down, 3);
            rows.Children.Add(row);
            controls.Add((name, place, up, down));
            up.Click += (_, _) => Move(index, index - 1);
            down.Click += (_, _) => Move(index, index + 1);
            place.SelectionChanged += (_, _) =>
            {
                if (refreshing || place.SelectedIndex < 0) return;
                draft.Items[index] = draft.Items[index] with { Place = (RegionButtonPlace)place.SelectedIndex };
                CheckVisibility();
            };
            int Destination(double y)
            {
                for (int j = 0; j < rows.Children.Count - 1; j++)
                    if (y < rows.Children[j].Bounds.Bottom + rows.Spacing / 2) return j;
                return rows.Children.Count - 1;
            }
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
                e.Pointer.Capture(grip);
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (e.Pointer.Captured == grip)
                    feedback.Text = $"将“{name.Text}”移到第 {Destination(e.GetPosition(rows).Y) + 1} 位";
            };
            grip.PointerReleased += (_, e) =>
            {
                if (e.Pointer.Captured != grip) return;
                int to = Destination(e.GetPosition(rows).Y);
                e.Pointer.Capture(null);
                Move(index, to);
                e.Handled = true;
            };
            grip.PointerCaptureLost += (_, _) => CheckVisibility();
        }
        Display();

        var reset = new Button { Content = "恢复默认" };
        var cancel = new Button { Content = "取消", IsCancel = true };
        reset.Click += (_, _) =>
        {
            draft = RegionToolbarSettings.Defaults;
            style.SelectedIndex = draft.TextButtons ? 1 : 0;
            Display();
            CheckVisibility();
            feedback.Text = "已恢复默认布局和样式，保存后生效。";
        };
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += (_, _) =>
        {
            try
            {
                var result = draft with { TextButtons = style.SelectedIndex == 1 };
                if (accept == null) result.Store(Portable.Data);
                else accept(result);
                dialog.Close(true);
            }
            catch (Exception error) { feedback.Text = error.Message; }
        };
        var body = new ScrollViewer { Content = new StackPanel { Spacing = 14, Margin = new(0, 0, 12, 0),
            Children = { header, Note("拖动操作名称或使用上移、下移调整顺序。隐藏按钮后仍可使用对应快捷键。长截图和录屏仅在单屏、首次截图的矩形选区中可用。"), rows } } };
        var footer = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 10,
            Children = { reset, cancel, save } };
        Grid.SetColumn(cancel, 2);
        Grid.SetColumn(save, 3);
        dialog.Content = new Grid { Margin = new(22), RowDefinitions = new("*,Auto,Auto"), RowSpacing = 10,
            Children = { body, feedback, footer } };
        Grid.SetRow(feedback, 1);
        Grid.SetRow(footer, 2);
        dialog.Opened += (_, _) => style.Focus();
        if (show != null) await show(dialog);
        else await dialog.ShowDialog<bool>(owner);
    }
}
