using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SkiaSharp;
using CellRange = System.Drawing.Rectangle;
using DBus = Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal static partial class OfflineOcr
{
    internal static async Task<TableResult> ReadTable(SKImage image, int rotation, CancellationToken cancel)
    {
        TableLayout? cells = null;
        double scale = Math.Min(2, 4000.0 / Math.Max(image.Width, image.Height));
        string data = await ReadPart(image, rotation, cancel, scale, table: layout => cells = layout);
        var rows = JsonSerializer.Deserialize<string[][]>(data);
        if (cells == null || rows == null || rows.Length != cells.Cells.Length ||
            rows.Where((row, index) => row == null || row.Length != cells.Cells[index].Length ||
                row.Any(text => text == null)).Any())
            throw new IOException("表格尺寸与识别结果不一致。");
        return new TableResult(rows, cells.Merges);
    }
}

internal sealed partial class OcrWindow
{
    private readonly Button table = new() { Content = "识别表格" };

    private async Task RecognizeTable()
    {
        retryOcr.IsVisible = repairOcr.IsVisible = false;
        table.IsEnabled = left.IsEnabled = rotate.IsEnabled = false;
        status.Text = "正在识别表格结构和文字…";
        try
        {
            ArchiveOcr();
            var result = await OfflineOcr.ReadTable(image, rotation, lifetime.Token);
            if (closed) return;
            status.Text = $"识别到 {result.Rows.Length} 行、{result.Rows[0].Length} 列。";
            using var frozen = Upright();
            var snapshot = SKImage.FromBitmap(frozen);
            try
            {
                var review = new OcrTableWindow(result, (turns, token) => OfflineOcr.ReadTable(snapshot, turns, token));
                review.Closed += async (_, _) => { await review.Reading; snapshot.Dispose(); };
                review.Show(this);
            }
            catch { snapshot.Dispose(); throw; }
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { ShowReadFailure(ex.Message, asTable: true); }
        finally { if (!closed) table.IsEnabled = left.IsEnabled = rotate.IsEnabled = true; }
    }
}

internal sealed partial class OcrTableWindow : Window
{
    private readonly Dictionary<CellRange, TextBox> fields = new();
    private readonly Grid grid = new() { Name = "recognizedCells" };
    private readonly TranslateTransform rowNumbers = new(), columnNames = new(), corner = new();
    private TableResult table;
    private readonly Stack<CellRange> undo = new(), redo = new();
    private readonly Button merge = new() { Content = "合并" };
    private readonly Button split = new() { Content = "拆分" };
    private readonly Button undoLayout = new() { Content = "撤销布局" };
    private readonly Button redoLayout = new() { Content = "重做布局" };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button export = new() { Content = "导出文档…", Width = 115, Height = 37 };
    private CellRange anchor;
    private CellRange selection;

    private readonly Button selected = new() { Name = "copyOcr", Content = "复制表格",
        Width = 104, Height = 37, Classes = { "accent" } };
#if CLASSIC_NATIVE
    internal Func<string,string?>? TestTableCopy { get; set; }
    internal Func<FilePickerSaveOptions,DBus.VariantValue?,(string? File, string? Pattern)>? TestTablePicker { get; set; }
#endif
    private bool explicitSelection;
    internal Task Reading { get; private set; } = Task.CompletedTask;

    internal OcrTableWindow(TableResult result, Func<int, CancellationToken, Task<TableResult>>? reload = null,
        bool loadAtOpen = false)
    {
        table = result;
        DesktopTheme.StyleDialog(this);
        Title = "表格识别";
        Width = 610;
        Height = 430 + 41; // AuroraWindow adds its banner after sizing the content.
        Name = "ocrResult";
        selected.Classes.Remove("accent");
        selected.CornerRadius = new CornerRadius(11);
        selected.Bind(Button.BackgroundProperty,selected.GetResourceObservable("FlyPinMint"));
        selected.Bind(Button.BorderBrushProperty,selected.GetResourceObservable("FlyPinMint"));
        selected.Bind(Button.ForegroundProperty,selected.GetResourceObservable("FlyPinAccentText"));
        MinWidth = 430;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Avalonia.Automation.AutomationProperties.SetName(grid,"识别到的表格");
        grid.Bind(Panel.BackgroundProperty,grid.GetResourceObservable("FlyPinNight"));
        grid.Styles.Add(new Style(s => s.OfType<TextBox>()) { Setters = {
            new Setter(TextBox.BorderBrushProperty,new DynamicResourceExtension("FlyPinEdge")),
            new Setter(TextBox.BackgroundProperty,new DynamicResourceExtension("FlyPinField")),
            new Setter(TextBox.ForegroundProperty,new DynamicResourceExtension("FlyPinLight"))
        } });
        grid.Styles.Add(new Style(s => s.OfType<TextBox>().Class("selectedCell")) { Setters = {
            new Setter(TextBox.BackgroundProperty,new DynamicResourceExtension("FlyPinMint")),
            new Setter(TextBox.ForegroundProperty,new DynamicResourceExtension("FlyPinNight"))
        } });
        if (!loadAtOpen) LoadCells(result);
        var panel = new Grid { Margin = new Thickness(10), RowDefinitions = new("*,Auto") };
        var scroll = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Bind(ScrollViewer.BackgroundProperty,scroll.GetResourceObservable("FlyPinNight"));
        scroll.ScrollChanged += (_,_) =>
        {
            // The scroll presenter measures with infinite width. Give star
            // columns the visible width and let MinWidth handle wider tables.
            if (scroll.Viewport.Width > 0 && double.IsFinite(scroll.Viewport.Width))
                grid.Width = scroll.Viewport.Width;
            rowNumbers.X = corner.X = scroll.Offset.X;
            columnNames.Y = corner.Y = scroll.Offset.Y;
        };
        var actions = new WrapPanel { Name = "ocrBar", Margin = new Thickness(5,0), HorizontalAlignment = HorizontalAlignment.Left };
        var left = new Button { Name = "ocrLeft", Content = "左转 90° 重识", Width = 126, IsVisible = reload != null };
        var right = new Button { Name = "ocrRight", Content = "右转 90° 重识", Width = 126, IsVisible = reload != null };
        var retry = new Button { Content = "原方向重试", IsVisible = false };
        int rotation = 0;
        async Task Load(int turns)
        {
            if (reload == null || lifetime.IsCancellationRequested || !Reading.IsCompleted) return;
            rotation = (rotation + turns + 4) % 4;
            actions.IsEnabled = grid.IsEnabled = false;
            retry.IsVisible = false;
            notice.Text = "正在识别表格…";
            try
            {
                var found = await reload(rotation, lifetime.Token);
                if (!lifetime.IsCancellationRequested) LoadCells(found);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (lifetime.IsCancellationRequested) return;
                // A failed turn cannot leave the previous orientation as the
                // apparent output of the new pass, available for export.
                ClearCells();
                retry.IsVisible = true;
                notice.Text = ex.Message;
            }
            finally
            {
                actions.IsEnabled = grid.IsEnabled = true;
                selected.IsEnabled = export.IsEnabled = fields.Count > 0;
            }
        }
        if (loadAtOpen) Opened += (_, _) => Reading = Load(0);
        left.Click += (_, _) => Reading = Load(-1);
        right.Click += (_, _) => Reading = Load(1);
        retry.Click += (_, _) => Reading = Load(0);
        Closed += (_, _) => lifetime.Cancel();
        merge.Click += (_, _) => { if (merge.IsEnabled) ToggleSpan(selection); };
        split.Click += (_, _) => { if (split.IsEnabled) ToggleSpan(selection); };
        undoLayout.Click += (_, _) => { if (undo.TryPeek(out var area)) ToggleSpan(area, undo); };
        redoLayout.Click += (_, _) => { if (redo.TryPeek(out var area)) ToggleSpan(area, redo); };
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (!Reading.IsCompleted || fields.Count == 0) return;
            if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None)
            {
                // Ordinary cells already edit in place. F2 opens a separate
                // editor only for the active, read-only merged cell.
                var edit = fields.Values.FirstOrDefault(field => field.IsKeyboardFocusWithin)
                    ?? fields.GetValueOrDefault(selection);
                if (edit is { IsReadOnly: true })
                {
                    e.Handled = true;
                    await EditMultiline(edit);
                }
                return;
            }
            if (e.Key != Key.C || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
                fields.TryGetValue(selection, out var cell) && !cell.IsReadOnly && cell.IsKeyboardFocusWithin &&
                cell.SelectionStart != cell.SelectionEnd) return;
            e.Handled = true;
            await Copy(CopyArea());
        }, RoutingStrategies.Tunnel);
        selected.Click += async (_, _) => await Copy(CopyArea());
        export.Click += async (_, _) => {
            export.IsEnabled = false;
            try
            {
                var pick = await PickWorkbook();
                if (pick == null || lifetime.IsCancellationRequested) return;
                await SaveWorkbook(pick.Value.File, pick.Value.MayReplace);
            }
            catch (Exception ex) { notice.Text = ex.Message; }
            finally { export.IsEnabled = true; }
        };
        actions.Children.Add(selected);
        actions.Children.Add(export);
        actions.Children.Add(left);
        actions.Children.Add(right);
        foreach (var command in actions.Children)
        {
            command.Height = 37;
            command.Margin = new Thickness(3,8,3,7);
        }
        var more = new Button { Content = "更多" };
        more.Bind(IsEnabledProperty,actions.GetObservable(IsEnabledProperty));
        more.Flyout = new Flyout { Content = new StackPanel { Spacing = 6,
            Children = { merge, split, undoLayout, redoLayout } } };
        notice.Name = "ocrBanner";
        notice.FontWeight = FontWeight.Bold;
        notice.Margin = new Thickness(16,0);
        notice.VerticalAlignment = VerticalAlignment.Center;
        notice.TextWrapping = TextWrapping.NoWrap;
        notice.TextTrimming = TextTrimming.CharacterEllipsis;
        void MessageChanged()
        {
            Title = string.IsNullOrEmpty(notice.Text) ? "表格识别" : notice.Text;
            ToolTip.SetTip(notice, Title);
        }
        notice.PropertyChanged += (_, args) => { if (args.Property == TextBlock.TextProperty) MessageChanged(); };
        var extra = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0,0,10,0), Spacing = 6, Children = { retry,more } };
        var sky = new AuroraSky();
        Grid.SetColumnSpan(sky,2);
        Grid.SetColumn(extra,1);
        var banner = new Grid { Height = 41, ColumnDefinitions = new("*,Auto"), Children = { sky,notice,extra } };
        Grid.SetRow(actions,1);
        panel.Children.Add(scroll);
        panel.Children.Add(actions);
        Grid.SetRow(panel,1);
        Content = new Grid { RowDefinitions = new("Auto,*"), Children = { banner,panel } };
    }

    private CellRange CopyArea() => explicitSelection ? selection :
        new CellRange(0, 0, table.Rows[0].Length, table.Rows.Length);

    private void ClearCells()
    {
        explicitSelection = false;
        selection = anchor = default;
        selected.Content = "复制表格";
        merge.IsEnabled = split.IsEnabled = undoLayout.IsEnabled = redoLayout.IsEnabled = false;
        grid.MinWidth = 0;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        fields.Clear();
        undo.Clear();
        redo.Clear();
    }

    private void Header(int row, int column, string value)
    {
        var label = new TextBlock { Text = value, Padding = new Thickness(5,0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var box = new Border { Child = label, BorderThickness = new Thickness(0,0,1,1),
            ZIndex = row == 0 && column == 0 ? 2 : 1,
            RenderTransform = row != 0 ? rowNumbers : column != 0 ? columnNames : corner };
        box.Bind(Border.BackgroundProperty,box.GetResourceObservable("FlyPinPanel"));
        box.Bind(Border.BorderBrushProperty,box.GetResourceObservable("FlyPinEdge"));
        label.Bind(TextBlock.ForegroundProperty,label.GetResourceObservable("FlyPinLight"));
        Grid.SetRow(box,row);
        Grid.SetColumn(box,column);
        grid.Children.Add(box);
    }

    private void LoadCells(TableResult result)
    {
        if (result.Rows.Length == 0 || result.Rows[0].Length == 0) throw new InvalidDataException("未识别到表格。");
        ClearCells();
        table = result;
        // Headers are view-only. All CellRange coordinates, spans and values
        // stay zero-based so headers never enter a clipboard or workbook.
        grid.MinWidth = 52 + 72d * result.Rows[0].Length;
        grid.ColumnDefinitions.Add(new ColumnDefinition(52,GridUnitType.Pixel));
        grid.RowDefinitions.Add(new RowDefinition(25,GridUnitType.Pixel));
        Header(0,0,"");
        for (int x = 0; x < result.Rows[0].Length; x++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1,GridUnitType.Star) { MinWidth = 72 });
            Header(0,x+1,$"列 {x+1}");
        }
        for (int y = 0; y < result.Rows.Length; y++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = 32, MaxHeight = 360 });
            Header(y+1,0,(y+1).ToString());
            for (int x = 0; x < result.Rows[y].Length; x++)
            {
                var range = result.Merges.FirstOrDefault(m => m.Contains(x, y));
                if (range.IsEmpty) range = new CellRange(x, y, 1, 1);
                if (range.X != x || range.Y != y) continue;
                AddCell(range, result.Rows[y][x]);
            }
        }
        anchor = selection = fields.Keys.First();
        notice.Text = "表格识别 · 双击编辑，右键编辑多行文字";
    }

    private async Task EditMultiline(TextBox field)
    {
        if (!grid.IsEnabled || lifetime.IsCancellationRequested || OwnedWindows.Any(w => w.IsVisible)) return;
        const string title = "编辑单元格";
        var editor = new TextBox { Name = "cellText", Text = field.Text, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8,6), CornerRadius = new CornerRadius(8) };
        SaveWindow.ConfigureEditor(editor);
        ScrollViewer.SetVerticalScrollBarVisibility(editor,ScrollBarVisibility.Auto);
        var confirm = new Button { Name = "applyCell", Content = "应用", Height = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch, Classes = { "accent" } };
        // AuroraWindow inserted a 41px banner above the 450 × 240 client.
        var header = new Grid { Children = { new AuroraSky(), new TextBlock { Text = title, FontWeight = FontWeight.Bold,
            Margin = new Thickness(16,0), VerticalAlignment = VerticalAlignment.Center } } };
        var content = new Grid { Margin = new Thickness(10), RowDefinitions = new("41,*,38"),
            Children = { header,editor,confirm } };
        Grid.SetRow(editor,1);
        Grid.SetRow(confirm,2);
        var dialog = new Window
        {
            Title = title, Width = 450, Height = 281, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };
        DesktopTheme.StyleDialog(dialog);
        ClassicCaptureFields.Apply(dialog);
        dialog.Opened += (_, _) => editor.Focus();
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(false);
        };
        confirm.Click += (_, _) => dialog.Close(true);
        if (await dialog.ShowDialog<bool>(this) && !lifetime.IsCancellationRequested && fields.ContainsValue(field))
            field.Text = (editor.Text ?? "").ReplaceLineEndings("\n");
    }

    private void AddCell(CellRange range, string text)
    {
        var field = new TextBox {
            Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = range.Width > 1 || range.Height > 1,
            MinHeight = 32, MaxHeight = 360 * range.Height, Padding = new Thickness(5,3), CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0,0,1,1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        fields.Add(range, field);
        Grid.SetColumn(field, range.X + 1);
        Grid.SetRow(field, range.Y + 1);
        Avalonia.Automation.AutomationProperties.SetName(field,$"第 {range.Y+1} 行，列 {range.X+1}");
        Grid.SetColumnSpan(field, range.Width);
        Grid.SetRowSpan(field, range.Height);
        CellRange Current() => new(range.X, range.Y, Grid.GetColumnSpan(field), Grid.GetRowSpan(field));
        field.AddHandler(PointerPressedEvent, async (_, e) =>
        {
            var buttons = e.GetCurrentPoint(field).Properties;
            if (!buttons.IsRightButtonPressed || !selection.Contains(Current()))
                Select(Current(), !buttons.IsRightButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            if (buttons.IsLeftButtonPressed && e.ClickCount == 2 && field.IsReadOnly)
            {
                e.Handled = true;
                await EditMultiline(field);
            }
        }, RoutingStrategies.Tunnel);
        var edit = new MenuItem { Header = "编辑多行文字" };
        var join = new MenuItem { Header = "合并所选单元格" };
        ToolTip.SetTip(join,"保留左上角的文字。其它格有内容时，请先整理文字。");
        var divide = new MenuItem { Header = "拆分合并单元格" };
        var all = new MenuItem { Header = "复制表格" };
        var context = new ContextMenu { ItemsSource = new[] { edit, join, divide, all } };
        bool Active() => grid.IsEnabled && fields.GetValueOrDefault(Current()) == field;
        void Refresh()
        {
            edit.IsEnabled = Active();
            edit.InputGesture = field.IsReadOnly ? new KeyGesture(Key.F2) : null;
            join.IsEnabled = Active() && merge.IsEnabled && selection.Contains(Current());
            divide.IsEnabled = Active() && table.Merges.Contains(Current());
        }
        context.Opening += (_, _) => Refresh();
        context.Opened += (_, _) => Refresh();
        edit.Click += async (_, _) => { if (Active()) await EditMultiline(field); };
        join.Click += (_, _) => { if (Active() && merge.IsEnabled && selection.Contains(Current())) ToggleSpan(selection); };
        divide.Click += (_, _) => { if (Active() && table.Merges.Contains(Current())) ToggleSpan(Current()); };
        all.Click += async (_, _) => await Copy(new(0, 0, table.Rows[0].Length, table.Rows.Length));
        field.ContextMenu = context;
        field.GotFocus += (_, _) => { if (!selection.Contains(Current())) Select(Current(), false); };
        field.TextChanging += (_, _) => { if (selection.Contains(Current())) UpdateActions(); };
        grid.Children.Add(field);
    }

    private bool HasOtherText(CellRange area) => fields.Any(pair =>
        area.Contains(pair.Key) && pair.Key.Location != area.Location && !string.IsNullOrEmpty(pair.Value.Text));

    private void UpdateActions()
    {
        split.IsEnabled = table.Merges.Contains(selection);
        bool multiple = selection.Width > 1 || selection.Height > 1;
        bool intersects = table.Merges.Any(m => m.IntersectsWith(selection));
        merge.IsEnabled = multiple && !intersects && !HasOtherText(selection);
        undoLayout.IsEnabled = undo.Count > 0;
        redoLayout.IsEnabled = redo.Count > 0;
        notice.Text = $"已选 {selection.Height} 行 × {selection.Width} 列。" +
            (!multiple ? "按住 Shift 点击另一格可扩展选区，双击可校对。" :
             split.IsEnabled ? "拆分后文字保留在左上角。" :
             intersects ? "请先单独选中已有的合并单元格并拆分。" :
             merge.IsEnabled ? "合并后保留左上角的文字。" : "请先把其他格的文字整理到左上角，再合并。");
    }

    // Only the layout is reversible. Keep the anchor editor and its own text undo history.
    private void ToggleSpan(CellRange area, Stack<CellRange>? from = null)
    {
        bool splitting = table.Merges.Contains(area);
        if (!splitting && HasOtherText(area))
        {
            Select(area, false);
            notice.Text = "操作已暂停。请先把其他格的文字整理到左上角，避免合并后丢失文字。";
            return;
        }
        var single = new CellRange(area.X, area.Y, 1, 1);
        var before = splitting ? area : single;
        var after = splitting ? single : area;
        var field = fields[before];
        fields.Remove(before);
        fields.Add(after, field);
        field.IsReadOnly = !splitting;
        field.MaxHeight = 360 * after.Height;
        Grid.SetColumnSpan(field, after.Width);
        Grid.SetRowSpan(field, after.Height);
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
            {
                if (x == area.X && y == area.Y) continue;
                var cell = new CellRange(x, y, 1, 1);
                if (splitting) AddCell(cell, "");
                else if (fields.Remove(cell, out var other)) grid.Children.Remove(other);
            }
        var spans = splitting ? table.Merges.Where(m => m != area) : table.Merges.Append(area);
        table = new TableResult(Values(), spans.OrderBy(m => m.Y).ThenBy(m => m.X).ToArray());
        if (from == null) redo.Clear();
        else from.Pop();
        (from == undo ? redo : undo).Push(area);
        Select(area, false);
        anchor = after;
    }

    private async Task SaveWorkbook(string path, bool mayReplace = true)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".csv"))
        {
            notice.Text = "请使用 .xlsx 或 .csv 扩展名。";
            return;
        }
        string name = Path.GetFileName(path);
        try
        {
            await Export(path, mayReplace);
        }
        catch (UnauthorizedAccessException)
        {
            notice.Text = $"无权写入“{name}”。请重新点击“导出文档…”，选择可写目录。";
            return;
        }
        catch (DirectoryNotFoundException)
        {
            notice.Text = "目录已不可用。请重新点击“导出文档…”，选择其他目录。";
            return;
        }
        catch (IOException ex)
        {
            notice.Text = $"未能保存“{name}”。{ex.Message} 可换一个文件名重新导出。";
            return;
        }
        bool saved = await Task.Run(() => RememberFolder(Path.GetDirectoryName(path)!));
        notice.Text = "已导出 " + name + (saved ? "" : "（未能记住目录）");
    }

    private static string DirectoryFile => Path.Combine(Portable.Data, "workbook-folder.txt");

    private static bool RememberFolder(string folder)
    {
        string temp = DirectoryFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Portable.Data);
            File.WriteAllText(temp, SaveWindow.StoredPlace(folder));
            File.Move(temp, DirectoryFile, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return false;
        }
    }

    private static string LastDirectory()
    {
        try
        {
            if (new FileInfo(DirectoryFile) is { Exists: true, Length: < 65536 })
                return SaveWindow.ResolvePlace(File.ReadAllText(DirectoryFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return "";
    }

    // Some pickers return the suggested .xlsx suffix even after selecting CSV.
    // Only the file actually confirmed by the user is eligible for replacement.
    private static (string File, bool MayReplace)? WorkbookTarget(string? path, string? pattern)
    {
        if (path == null) return null;
        if (!Path.IsPathFullyQualified(path) || Path.EndsInDirectorySeparator(path))
            throw new IOException("请使用本地可写目录。");
        string ext = Path.GetExtension(path);
        if (pattern == "*.csv" && (ext.Length == 0 || ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)))
            return (Path.ChangeExtension(path, ".csv"), false);
        if (ext.Length == 0) return (Path.ChangeExtension(path, ".xlsx"), false);
        return (path, true);
    }

    private async Task<(string File, bool MayReplace)?> PickWorkbook()
    {
        var cancel = lifetime.Token;
        string folder = await Task.Run(LastDirectory);
        string? initial = await SaveWindow.FolderAvailable(folder, 500, cancel) ? folder : null;
        cancel.ThrowIfCancellationRequested();
        var options = new FilePickerSaveOptions {
            Title = "导出表格", SuggestedFileName = "识别表格.xlsx", DefaultExtension = "xlsx",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Excel 工作簿") { Patterns = ["*.xlsx"] },
                new FilePickerFileType("CSV 表格") { Patterns = ["*.csv"] }]
        };
        DBus.VariantValue? filters = DesktopCapture.UsesPortal ? FolderPortal.SaveFilters(options.FileTypeChoices) : (DBus.VariantValue?)null;
#if CLASSIC_NATIVE
        var result = (TestTablePicker ?? throw new IOException("Missing table test picker"))(options, filters);
        return WorkbookTarget(result.File, result.Pattern);
#else
        if (filters != null)
        {
            string? pattern = null;
            var (available, path) = await FolderPortal.Choose(this, options.Title, initial, cancel, options.SuggestedFileName,
                filters, value => pattern = value);
            if (available) return WorkbookTarget(path, pattern);
            cancel.ThrowIfCancellationRequested();
        }
        using var start = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
        cancel.ThrowIfCancellationRequested();
        options.SuggestedStartLocation = start;
        var result = await StorageProvider.SaveFilePickerWithResultAsync(options);
        using var target = result.File;
        if (target == null) return null;
        return WorkbookTarget(target.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。"),
            result.SelectedFileType?.Patterns?.FirstOrDefault());
#endif
    }

    private void Select(CellRange range, bool extend)
    {
        explicitSelection = true;
        selected.Content = "复制选区";
        if (!extend || anchor.IsEmpty) anchor = range;
        selection = CellRange.Union(anchor, range);
        CellRange prior;
        do
        {
            prior = selection;
            foreach (var m in table.Merges)
                if (m.IntersectsWith(selection)) selection = CellRange.Union(m, selection);
        } while (selection != prior);
        foreach (var (cell, field) in fields)
            field.Classes.Set("selectedCell",selection.Contains(cell));
        UpdateActions();
    }

    private string[][] Values()
    {
        var values = table.Rows.Select(row => new string[row.Length]).ToArray();
        foreach (var row in values) Array.Fill(row, "");
        foreach (var (cell, field) in fields) values[cell.Y][cell.X] = (field.Text ?? "").ReplaceLineEndings("\n");
        return values;
    }

    private string TextFor(CellRange range, string? rowSeparator = null)
    {
        static string Quote(string text) => text.IndexOfAny(['\t','\n','"']) < 0
            ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
        return string.Join(rowSeparator ?? Environment.NewLine, Values().Skip(range.Top).Take(range.Height)
            .Select(row => string.Join("\t", row.Skip(range.Left).Take(range.Width).Select(Quote))));
    }

    private async Task Copy(CellRange range)
    {
        try
        {
            // The original grid uses CRLF between records and LF within quoted cells.
            string text = TextFor(range,"\r\n");
#if CLASSIC_NATIVE
            string? received = await Task.FromResult((TestTableCopy ?? throw new IOException("Missing table test receiver"))(text));
#else
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            await clipboard.SetTextAsync(text);
            string? received = await clipboard.TryGetTextAsync();
#endif
            notice.Text = received?.ReplaceLineEndings() == text.ReplaceLineEndings()
                ? $"已复制 {range.Height} 行 × {range.Width} 列。" : "未能确认复制，请重试。";
        }
        catch (Exception ex) { notice.Text = ex.Message; }
    }

    internal Task Export(string path, bool mayReplace = true)
    {
        var values = Values();
        var merges = table.Merges;
        return Task.Run(() => SaveWindow.WriteConfirmedWorkbook(path, temp =>
        {
            // The replacement helper always stages an .xlsx path. Select the
            // encoder from the confirmed destination, not the staging suffix.
            if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var csv = new StreamWriter(stream, new System.Text.UTF8Encoding(true)) { NewLine = "\r\n" };
                foreach (var row in values)
                    csv.WriteLine(string.Join(",", row.Select(text => "\"" + text.Replace("\"", "\"\"") + "\"")));
            }
            else TableGrid.SaveCells(temp, values, merges);
        }, mayReplace));
    }
}
