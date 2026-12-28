using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;
using CellRange = System.Drawing.Rectangle;

namespace FlyPin.Desktop;

internal sealed partial class OcrWindow
{
    internal async Task CheckTable(string folder, string name)
    {
        await Reading;
        table.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Reading;
        var grid = OwnedWindows.OfType<OcrTableWindow>().SingleOrDefault()
                   ?? throw new IOException("Missing table: " + Notice);
        await grid.CheckCells(folder, name);
        grid.Close();
    }
}

internal sealed partial class OcrTableWindow
{
    private async Task CheckWorkbookRetry(string folder)
    {
        string root = Path.GetFullPath(Path.Combine(folder, "retry"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "occupied.xlsx");
        var before = File.Exists(DirectoryFile) ? File.ReadAllText(DirectoryFile) : null;
        string selected = TextFor(selection);
        async Task Rejected(string destination, string message)
        {
            await SaveWorkbook(destination);
            if (!notice.Text!.StartsWith(message) || selected != TextFor(selection) ||
                before != (File.Exists(DirectoryFile) ? File.ReadAllText(DirectoryFile) : null) ||
                Directory.EnumerateFiles(root, ".flypin-*").Any())
                throw new IOException("Failed workbook retry invariant: " + notice.Text);
        }
        await Rejected(Path.Combine(root, "missing", "lost.xlsx"), "目录已不可用");
        await Rejected(Path.Combine(root, "wrong.xls"), "请使用 .xlsx");
        File.WriteAllText(path, "keep");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try { await Rejected(path, "未能保存"); }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Rejected(path, "未能保存");
        if (File.ReadAllText(path) != "keep") throw new IOException("Overwrote protected file");
        File.Delete(path);
        await SaveWorkbook(path);
        if (LastDirectory() != root || !File.Exists(path) || !notice.Text!.StartsWith("已导出 "))
            throw new IOException("Retry failed: " + notice.Text);
    }

    internal async Task CheckCells(string folder, string name)
    {
        await Export(Path.Combine(folder, name + ".xlsx"));
        var all = new CellRange(0, 0, table.Rows[0].Length, table.Rows.Length);
        File.WriteAllText(Path.Combine(folder, name + ".tsv"), TextFor(all));
        if (name != "merged") return;
        if (fields.Count != 14 || table.Merges.Length != 6)
            throw new IOException($"Unexpected layout: {fields.Count} fields and {table.Merges.Length} merges");
        var cell = new CellRange(2, 3, 1, 1);
        fields[cell].Text = "校对\n第一行\nA & B";
        Select(cell, false);
        Select(new CellRange(3, 4, 1, 1), true);
        if (selection != new CellRange(2, 3, 3, 2)) throw new IOException("Selection split merged range");
        File.WriteAllText(Path.Combine(folder, "selected.tsv"), TextFor(selection));
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_OCR_CLIPBOARD") == "1")
        {
            await Copy(selection);
            if (!notice.Text!.StartsWith("已复制")) throw new IOException(notice.Text);
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_WORKBOOK_PICKER") == "1")
        {
            for (int i = 0; i < 6; i++)
            {
                if (i == 3)
                {
                    // Disambiguate our start folder from GTK's own last-directory cache.
                    string other = Path.Combine(Portable.Data, "另一目录");
                    Directory.CreateDirectory(other);
                    if (!RememberFolder(other)) throw new IOException("Failed to change saved directory");
                }
                export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!export.IsEnabled) await Task.Delay(50);
                if (i == 0 && File.Exists(DirectoryFile)) throw new IOException("Cancellation saved a path");
                if (i == 4)
                {
                    if (!notice.Text!.StartsWith("无权写入") || File.ReadAllText(DirectoryFile) != "env/data/另一目录")
                        throw new IOException("Expected write denial with unchanged history: " + notice.Text);
                }
                else if (i > 0 && !notice.Text!.StartsWith("已导出 ")) throw new IOException(notice.Text);
                if (fields[cell].Text?.ReplaceLineEndings("\n") != "校对\n第一行\nA & B")
                    throw new IOException("Lost edits after picker");
            }
        }
        await CheckWorkbookRetry(folder);
        string path = Path.Combine(folder, "edited.xlsx");
        File.WriteAllText(path, "earlier");
        await Export(path);
        foreach (bool existed in new[] { false, true })
        {
            string conflict = Path.Combine(folder, existed ? "changed.xlsx" : "new.xlsx");
            if (existed) File.WriteAllText(conflict, "before");
            try
            {
                SaveWindow.WriteConfirmedWorkbook(conflict, temp => {
                    File.Copy(path, temp);
                    File.WriteAllText(conflict, "external");
                });
                throw new InvalidOperationException("Overwrote a concurrent edit");
            }
            // Exception filters run before ReplaceConfirmed releases its exclusive handle.
            catch (IOException)
            {
                if (File.ReadAllText(conflict) != "external") throw;
            }
        }
        if (Directory.GetFiles(folder, ".flypin-*").Length != 0) throw new IOException("Export temporary file remains");
    }
}

public partial class SaveWindow
{
    internal async Task CheckTables(string samples, string folder)
    {
        foreach (var name in new[] { "table", "merged" })
        {
            await OpenImageAsync(Path.GetFullPath(Path.Combine(samples, name + ".png")));
            if (source == null) throw new IOException("Image not loaded");
            ReadText.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = OwnedWindows.OfType<OcrWindow>().Single(w => w.IsVisible);
            await Task.Delay(100);
            await dialog.CheckTable(folder, name);
            dialog.Close();
        }
        if (Directory.EnumerateDirectories(Path.Combine(Portable.Data, "temp"), "ocr-*").Any())
            throw new IOException("Table images not removed");
        File.WriteAllText(Path.Combine(folder, "done.txt"), "PASS edit, merge selection and export");
    }
}
