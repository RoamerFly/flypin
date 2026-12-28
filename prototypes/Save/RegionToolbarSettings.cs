using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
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

    internal static string Label(RegionAction action) => Layout.First(item => item.Action == action).Label;

    private static RegionToolbarSettings Upgrade(RegionToolbarSettings settings)
    {
        if (settings.Items is not { Length: 7 or 8 or 11 } items) return settings;
        // Only migrate exact historical action sets. Never silently repair damaged layouts.
        RegionAction[] previous = [RegionAction.Copy,RegionAction.Pin,RegionAction.Ocr,
            RegionAction.Ask,RegionAction.Annotate,RegionAction.QuickSave,RegionAction.Edit,
            RegionAction.Translate,RegionAction.Scroll,RegionAction.ScrollHorizontal,RegionAction.Record];
        if (items.Any(item => item == null) ||
            !previous.Take(items.Length).ToHashSet().SetEquals(items.Select(i => i.Action))) return settings;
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
        var dialog = new Window { Title = "自定义截图工具栏", Width = 540, Height = 414, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        dialog.Bind(Window.BackgroundProperty,dialog.GetResourceObservable("FlyPinNight"));
        dialog.Bind(Window.ForegroundProperty,dialog.GetResourceObservable("FlyPinLight"));
        var body = new Canvas();
        T At<T>(T control, int x, int y, int w, int h) where T : Control
        {
            Canvas.SetLeft(control,x);
            Canvas.SetTop(control,y);
            control.Width = w;
            control.Height = h;
            body.Children.Add(control);
            return control;
        }
        TextBlock Label(string text,string color = "FlyPinLight")
        {
            var block = ClassicText(text);
            block.TextWrapping = TextWrapping.NoWrap;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            block.Bind(TextBlock.ForegroundProperty,block.GetResourceObservable(color));
            return block;
        }
        var tip = At(Label("拖动操作调整顺序","FlyPinMuted"),16,10,506,24);
        RegionToolbarSettings draft;
        try
        {
            var source = initial ?? RegionToolbarSettings.Read(Portable.Data);
            draft = source with { Items = [..source.Items] };
        }
        catch (Exception error)
        {
            draft = RegionToolbarSettings.Defaults;
            tip.Text = error.Message + " 已显示默认值，确定后才会替换。";
            ToolTip.SetTip(tip,tip.Text);
        }
        string[] places = ["工具栏", "更多菜单", "隐藏"];
        var list = At(new ListBox { Name = "actions", BorderThickness = new(0), Padding = new(0),
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel()) },16,40,305,303);
        list.Bind(ListBox.BackgroundProperty,list.GetResourceObservable("FlyPinPanel"));
        AutomationProperties.SetName(list,"截图操作顺序");
        var heading = At(Label(""),342,46,184,29);
        heading.FontWeight = FontWeight.Bold;
        At(Label("显示位置","FlyPinMuted"),342,88,180,22);
        var place = At(new ComboBox { Name = "placement", ItemsSource=places },342,114,182,36);
        AutomationProperties.SetName(place,"显示位置");
        var rows = new List<(TextBlock Name,TextBlock Place,ListBoxItem Row,Border Active,TextBlock ActivePlace)>();
        var up = At(ClassicButton("上移",()=>Move(list.SelectedIndex-1)),342,170,86,36);
        var down = At(ClassicButton("下移",()=>Move(list.SelectedIndex+1)),438,170,86,36);
        bool updating = false;
        void Display()
        {
            int current = list.SelectedIndex;
            if (current < 0) return;
            updating = true;
            for (int i = 0; i < rows.Count; i++)
            {
                var item = draft.Items[i];
                var (name,location,row,active,activePlace) = rows[i];
                name.Text = RegionToolbarSettings.Label(item.Action);
                location.Text = activePlace.Text = places[(int)item.Place];
                location.IsVisible = i!=current;
                active.IsVisible = activePlace.IsVisible = i==current;
                AutomationProperties.SetName(row,name.Text+"　"+location.Text);
                if (i==current)
                {
                    heading.Text = name.Text;
                    place.SelectedIndex = (int)item.Place;
                }
            }
            up.IsEnabled = current > 0;
            down.IsEnabled = current < rows.Count-1;
            updating = false;
        }
        void LoadRows()
        {
            list.Items.Clear();
            rows.Clear();
            // The horizontal command was keyboard-only in the classic layout.
            // Respect existing customized profiles where it has been promoted.
            int count = draft.Items.Length;
            if (draft.Items[^1] is { Action:RegionAction.ScrollHorizontal, Place:RegionButtonPlace.Hidden }) count--;
            for (int i=0; i<count; i++)
            {
                var name = Label("");
                var location = Label("","FlyPinMuted");
                location.TextAlignment = TextAlignment.Right;
                var grid = new Grid { ColumnDefinitions = new("5,22,*,78,9") };
                var active = Place(grid,new Border(),span:5);
                active.Bind(Border.BackgroundProperty,active.GetResourceObservable("FlyPinEdge"));
                Place(grid,Label("⠿","FlyPinMuted"),1);
                Place(grid,name,2);
                Place(grid,location,3);
                var activePlace = Place(grid,Label("","FlyPinMint"),3);
                activePlace.TextAlignment = TextAlignment.Right;
                var row = new ListBoxItem { Content=grid, Padding=new(0), Margin=new(0), MinHeight=0,
                    Height=33, HorizontalContentAlignment=HorizontalAlignment.Stretch, VerticalContentAlignment=VerticalAlignment.Stretch };
                rows.Add((name,location,row,active,activePlace));
                list.Items.Add(row);
            }
            list.SelectedIndex=0;
            list.ScrollIntoView(0);
        }
        void Move(int to)
        {
            int from = list.SelectedIndex;
            if (from<0 || to<0 || to>=rows.Count || from==to) return;
            var items = draft.Items;
            var moved = items[from];
            if (to>from) Array.Copy(items,from+1,items,from,to-from);
            else Array.Copy(items,to,items,to+1,from-to);
            items[to] = moved;
            list.SelectedIndex = to;
            list.ScrollIntoView(to);
        }
        list.SelectionChanged += (_,_) => Display();
        place.SelectionChanged += (_,_) => {
            int i = list.SelectedIndex;
            if (updating || i<0 || place.SelectedIndex<0) return;
            draft.Items[i] = draft.Items[i] with { Place=(RegionButtonPlace)place.SelectedIndex };
            Display();
        };
        // Keep the list under the pointer while moving an item, including
        // off the visible rows. The scrollbar retains native pointer handling.
        IPointer? drag = null;
        double start = 0;
        list.AddHandler(InputElement.PointerPressedEvent, (_,e) => {
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed || e.Source is not Control source) return;
            int index = rows.FindIndex(x=>x.Row==source || x.Row.IsVisualAncestorOf(source));
            if (index<0) return;
            list.SelectedIndex=index;
            list.Focus();
            start=e.GetPosition(list).Y;
            e.Pointer.Capture(list);
            drag=e.Pointer;
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, (_,e) => {
            if (drag!=e.Pointer || list.SelectedIndex<0) return;
            double y=e.GetPosition(list).Y;
            int current=list.SelectedIndex;
            if (Math.Abs(y-start)<2 && y>=0 && y<list.Bounds.Height) return;
            var row=rows[current].Row;
            var relative=e.GetPosition(row).Y;
            int delta=(int)Math.Floor(relative/Math.Max(1,row.Bounds.Height));
            int index=Math.Clamp(current+delta,0,rows.Count-1);
            if (index!=current) { Move(index); start=y; }
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        list.PointerReleased += (_,e) => {
            if (drag!=e.Pointer || e.InitialPressMouseButton!=MouseButton.Left) return;
            drag=null;
            e.Pointer.Capture(null);
            e.Handled=true;
        };
        list.PointerCaptureLost += (_,e)=>{ if (drag==e.Pointer) drag=null; };
        At(ClassicButton("恢复默认",()=> {
            draft = draft with { Items=RegionToolbarSettings.Defaults.Items };
            LoadRows();
        }),16,362,104,36);
        At(ClassicButton("取消",()=>dialog.Close(false)),336,362,86,36).IsCancel=true;
        At(ClassicButton("确定",()=> {
            try
            {
                if (accept==null) draft.Store(Portable.Data);
                else accept(draft);
                dialog.Close(true);
            }
            catch (Exception error) { tip.Text=error.Message; ToolTip.SetTip(tip,tip.Text); }
        },true),434,362,90,36).IsDefault=true;
        dialog.Content=body;
        LoadRows();
        dialog.Opened += (_,_)=>list.Focus();
        if (show != null) await show(dialog);
        else await dialog.ShowDialog<bool>(owner);
    }
}
