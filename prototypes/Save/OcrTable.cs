using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SkiaSharp;
using CellRange = System.Drawing.Rectangle;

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
        table.IsEnabled = rotate.IsEnabled = false;
        status.Text = "正在识别表格结构和文字…";
        try
        {
            ArchiveOcr();
            var result = await OfflineOcr.ReadTable(image, rotation, lifetime.Token);
            if (closed) return;
            status.Text = $"识别到 {result.Rows.Length} 行、{result.Rows[0].Length} 列。";
            new OcrTableWindow(result).Show(this);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) { ShowReadFailure(ex.Message, asTable: true); }
        finally { if (!closed) table.IsEnabled = rotate.IsEnabled = true; }
    }
}

internal sealed partial class OcrTableWindow : Window
{
    private readonly Dictionary<CellRange, TextBox> fields = new();
    private readonly Grid grid = new();
    private TableResult table;
    private readonly Stack<CellRange> undo = new(), redo = new();
    private readonly Button merge = new() { Content = "合并" };
    private readonly Button split = new() { Content = "拆分" };
    private readonly Button undoLayout = new() { Content = "撤销布局" };
    private readonly Button redoLayout = new() { Content = "重做布局" };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button export = new() { Content = "导出 Excel" };
    private CellRange anchor;
    private CellRange selection;

    internal OcrTableWindow(TableResult result)
    {
        table = result;
        Title = "FlyPin · 校对表格";
        Width = 850;
        Height = 510;
        MinWidth = 430;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        for (int x = 0; x < result.Rows[0].Length; x++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(158, GridUnitType.Pixel));
        for (int y = 0; y < result.Rows.Length; y++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = 46 });
            for (int x = 0; x < result.Rows[y].Length; x++)
            {
                var range = result.Merges.FirstOrDefault(m => m.Contains(x, y));
                if (range.IsEmpty) range = new CellRange(x, y, 1, 1);
                if (range.X != x || range.Y != y) continue;
                AddCell(range, result.Rows[y][x]);
            }
        }
        Select(fields.Keys.First(), false);
        var panel = new Grid { Margin = new Thickness(16), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14 };
        var scroll = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var selected = new Button { Content = "复制选区" };
        var all = new Button { Content = "复制全部" };
        Closed += (_, _) => lifetime.Cancel();
        export.Classes.Add("accent");
        merge.Click += (_, _) => { if (merge.IsEnabled) ToggleSpan(selection); };
        split.Click += (_, _) => { if (split.IsEnabled) ToggleSpan(selection); };
        undoLayout.Click += (_, _) => { if (undo.TryPeek(out var area)) ToggleSpan(area, undo); };
        redoLayout.Click += (_, _) => { if (redo.TryPeek(out var area)) ToggleSpan(area, redo); };
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) ||
                fields.TryGetValue(selection, out var cell) && cell.IsKeyboardFocusWithin &&
                cell.SelectionStart != cell.SelectionEnd) return;
            e.Handled = true;
            await Copy(selection);
        }, RoutingStrategies.Tunnel);
        selected.Click += async (_, _) => await Copy(selection);
        all.Click += async (_, _) => await Copy(new CellRange(0, 0, result.Rows[0].Length, result.Rows.Length));
        export.Click += async (_, _) => {
            export.IsEnabled = false;
            try
            {
                var path = await PickWorkbook();
                if (path == null || lifetime.IsCancellationRequested) return;
                await SaveWorkbook(path);
            }
            catch (Exception ex) { notice.Text = ex.Message; }
            finally { export.IsEnabled = true; }
        };
        actions.Children.Add(merge);
        actions.Children.Add(split);
        actions.Children.Add(undoLayout);
        actions.Children.Add(redoLayout);
        actions.Children.Add(selected);
        actions.Children.Add(all);
        actions.Children.Add(export);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(actions, 2);
        panel.Children.Add(notice);
        panel.Children.Add(scroll);
        panel.Children.Add(actions);
        Content = panel;
    }

    private void AddCell(CellRange range, string text)
    {
        var field = new TextBox {
            Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 46, Padding = new Thickness(8), CornerRadius = new CornerRadius(0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        fields.Add(range, field);
        Grid.SetColumn(field, range.X);
        Grid.SetRow(field, range.Y);
        Grid.SetColumnSpan(field, range.Width);
        Grid.SetRowSpan(field, range.Height);
        CellRange Current() => new(range.X, range.Y, Grid.GetColumnSpan(field), Grid.GetRowSpan(field));
        field.AddHandler(PointerPressedEvent, (_, e) =>
            Select(Current(), e.KeyModifiers.HasFlag(KeyModifiers.Shift)), RoutingStrategies.Tunnel);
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

    private async Task SaveWorkbook(string path)
    {
        if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            notice.Text = "请使用 .xlsx 扩展名。";
            return;
        }
        string name = Path.GetFileName(path);
        try
        {
            await Export(path);
        }
        catch (UnauthorizedAccessException)
        {
            notice.Text = $"无权写入“{name}”。请重新点击“导出 Excel”，选择可写目录。";
            return;
        }
        catch (DirectoryNotFoundException)
        {
            notice.Text = "目录已不可用。请重新点击“导出 Excel”，选择其他目录。";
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

    private async Task<string?> PickWorkbook()
    {
        var cancel = lifetime.Token;
        string folder = await Task.Run(LastDirectory);
        string? initial = await SaveWindow.FolderAvailable(folder, 500, cancel) ? folder : null;
        cancel.ThrowIfCancellationRequested();
        if (DesktopCapture.UsesPortal)
        {
            var (available, path) = await FolderPortal.Choose(this, "导出表格", initial, cancel, "FlyPin.xlsx");
            if (available) return path;
            cancel.ThrowIfCancellationRequested();
        }
        using var start = initial == null ? null : await StorageProvider.TryGetFolderFromPathAsync(initial);
        cancel.ThrowIfCancellationRequested();
        using var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "导出表格", SuggestedFileName = "FlyPin.xlsx", DefaultExtension = "xlsx",
            SuggestedStartLocation = start, ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("Excel 工作簿") { Patterns = ["*.xlsx"] }]
        });
        if (target == null) return null;
        return target.TryGetLocalPath() ?? throw new IOException("请使用本地可写目录。");
    }

    private void Select(CellRange range, bool extend)
    {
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
        {
            field.Foreground = Brushes.Black;
            field.Background = selection.Contains(cell) ? Brush.Parse("#D5F0E9") : Brushes.White;
        }
        UpdateActions();
    }

    private string[][] Values()
    {
        var values = table.Rows.Select(row => new string[row.Length]).ToArray();
        foreach (var row in values) Array.Fill(row, "");
        foreach (var (cell, field) in fields) values[cell.Y][cell.X] = (field.Text ?? "").ReplaceLineEndings("\n");
        return values;
    }

    private string TextFor(CellRange range)
    {
        static string Quote(string text) => text.IndexOfAny(['\t','\n','"']) < 0
            ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
        return string.Join(Environment.NewLine, Values().Skip(range.Top).Take(range.Height)
            .Select(row => string.Join("\t", row.Skip(range.Left).Take(range.Width).Select(Quote))));
    }

    private async Task Copy(CellRange range)
    {
        try
        {
            var clipboard = Clipboard ?? throw new IOException("剪贴板不可用。");
            string text = TextFor(range);
            await clipboard.SetTextAsync(text);
            notice.Text = (await clipboard.TryGetTextAsync())?.ReplaceLineEndings() == text.ReplaceLineEndings()
                ? $"已复制 {range.Height} 行 × {range.Width} 列。" : "未能确认复制，请重试。";
        }
        catch (Exception ex) { notice.Text = ex.Message; }
    }

    internal Task Export(string path)
    {
        var values = Values();
        var merges = table.Merges;
        return Task.Run(() => SaveWindow.WriteConfirmedWorkbook(path,
            temp => TableGrid.SaveCells(temp, values, merges)));
    }
}
