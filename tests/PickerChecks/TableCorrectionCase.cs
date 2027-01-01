using System.IO.Compression;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CellRange = System.Drawing.Rectangle;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task<string> CheckTableCorrection(string directory, CancellationToken stop)
    {
        var rows = Enumerable.Range(0, 4).Select(_ => new[] { "", "", "", "" }).ToArray();
        rows[1][1] = "初稿";
        var window = new OcrTableWindow(new TableResult(rows, [new(0, 2, 1, 2), new(1, 1, 1, 2)]));
        window.Show(this);
        try
        {
            await window.CheckCorrection(Path.Combine(directory, "表格校对.xlsx"), stop);
            return "PASS table correction, merge boundaries, layout undo/redo, TSV and XLSX";
        }
        finally { window.Close(); }
    }
}

internal sealed partial class OcrTableWindow
{
    internal async Task CheckCorrection(string path, CancellationToken stop)
    {
        static CellRange Cell(int x, int y) => new(x, y, 1, 1);
        static void Click(Button button)
        {
            if (!button.IsEnabled) throw new IOException("Disabled table action " + button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        Select(Cell(0, 1), false);
        Select(Cell(1, 0), true);
        if (selection != new CellRange(0, 0, 2, 4) || merge.IsEnabled || split.IsEnabled)
            throw new IOException("Selection cut through chained merged cells");
        var existing = new CellRange(1, 1, 1, 2);
        Select(existing, false);
        fields[existing].Text = "已校对";
        Click(split);
        fields[Cell(1, 2)].Text = "必须保留";
        Click(undoLayout);
        if (fields[Cell(1, 2)].Text != "必须保留" || merge.IsEnabled)
            throw new IOException("Layout undo concealed a correction");
        fields[Cell(1, 2)].Text = "";
        Click(undoLayout);
        Click(redoLayout);
        if (fields[Cell(1, 1)].Text != "已校对") throw new IOException("Split lost edited text");

        Select(Cell(2, 0), false);
        Select(Cell(3, 1), true);
        Click(merge);
        const string corrected = "项目\nA & \"B\"";
        fields[selection].Text = corrected;
        Click(undoLayout);
        Click(redoLayout);
        if (TextFor(selection) != "\"项目\nA & \"\"B\"\"\"\t" + Environment.NewLine + "\t")
            throw new IOException("Copied range lost text or span placeholders");
        var writing = Export(path);
        Click(split);
        await writing.WaitAsync(stop);
        using var book = ZipFile.OpenRead(path);
        using var sheet = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XElement.Load(sheet);
        XNamespace ns = xml.Name.Namespace;
        var spans = xml.Descendants(ns + "mergeCell").Select(node => (string?)node.Attribute("ref"));
        var cells = xml.Descendants(ns + "c").ToDictionary(node => node.Attribute("r")!.Value, node => node.Value);
        if (!spans.SequenceEqual(["C1:D2", "A3:A4"]) || cells["C1"] != corrected ||
            cells["B2"] != "已校对" || cells.ContainsKey("D2"))
            throw new IOException("Workbook did not preserve the corrected layout at export time");
    }
}
