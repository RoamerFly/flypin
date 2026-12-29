#if CLASSIC_NATIVE
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;
using CellRange = System.Drawing.Rectangle;
using DBus = Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTableTransfer(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || !workbench || canReactivate || tray != null || registered.Count != 0 ||
            IsVisible || source != null || Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires detached workbench and fresh isolated data");
        string[] all = ["copy","files","suffix"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_TABLE_TRANSFER")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or repeated table transfer route");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        foreach (var route in routes)
        {
            var result = new TableResult([["北区,\"甲\"","","编号"],["","","001"],
                ["一\n二","表格","数据"],["中文","7","8"]],[new(0,0,2,2)]);
            var window = new OcrTableWindow(result);
            try
            {
                window.Show();
                await window.VerifyTableTransfer(route,deadline.Token);
            }
            finally { window.Close(); }
        }
    }
}

internal sealed partial class OcrTableWindow
{
    internal async Task VerifyTableTransfer(string route,CancellationToken token)
    {
        await InkUndoCase.Until(() => IsVisible && fields.Values.All(f => f.Bounds.Width > 20) &&
            selected.Bounds.Width > 0 && export.Bounds.Width > 0,"table toolbar layout",token);
        using var pointer = new Pointer(875,PointerType.Mouse,true);
        void ClickCell(CellRange area,KeyModifiers mods = 0)
        {
            var cell = fields[area];
            var pt = cell.TranslatePoint(new Point(cell.Bounds.Width-12,cell.Bounds.Height-12),this)!.Value;
            cell.RaiseEvent(new PointerPressedEventArgs(cell,pointer,this,pt,1,
                new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),mods,1));
            cell.RaiseEvent(new PointerReleasedEventArgs(cell,pointer,this,pt,2,
                new(0,PointerUpdateKind.LeftButtonReleased),mods,MouseButton.Left));
        }
        void RectangleSelection()
        {
            ClickCell(new(0,2,1,1));
            ClickCell(new(1,3,1,1),KeyModifiers.Shift);
            if (selection != new CellRange(0,2,2,2)) throw new IOException("Expected two rows and two columns");
        }
        static void Click(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new IOException("Unavailable "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        if (route == "copy")
        {
            // 5aa87bb RecognizedTable.ClipboardText uses CRLF between records,
            // quoted LF inside a cell, and empty slots beneath a merge.
            const string merged = "\"北区,\"\"甲\"\"\"\t\r\n\t";
            const string rectangle = "\"一\n二\"\t表格\r\n中文\t7";
            const string whole = "\"北区,\"\"甲\"\"\"\t\t编号\r\n\t\t001\r\n\"一\n二\"\t表格\t数据\r\n中文\t7\t8";
            var writes = new List<string>();
            TestTableCopy = text => { writes.Add(text); return text; };
            void Both(string scope,string label,string expected)
            {
                int before = writes.Count;
                Check(selected.Name == "copyOcr" && (string?)selected.Content == label &&
                    this.GetVisualDescendants().OfType<Button>().Count(b => b.Content is "复制表格" or "复制选区") == 1,
                    "F07-16 "+scope+" shared button "+label);
                Click(selected);
                var key = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Control };
                grid.RaiseEvent(key);
                Check(key.Handled && writes.Count == before+2 && writes[before] == expected && writes[before+1] == expected &&
                    notice.Text!.StartsWith("已复制"),"F07-16 "+scope+" button and Ctrl+C exact in-memory spreadsheet TSV");
            }
            Both("whole table","复制表格",whole);
            RectangleSelection();
            Both("rectangle","复制选区",rectangle);
            ClickCell(new(0,0,2,2));
            Both("merged lower-right","复制选区",merged);
            return;
        }

        if (route == "suffix")
        {
            string target = Path.Combine(Root,"过滤器.xlsx");
            string csvPath = Path.ChangeExtension(target,".csv");
            File.WriteAllText(target,"keep this workbook");
            async Task Filter(string path,string? pattern)
            {
                TestTablePicker = (_,_) => (path,pattern);
                Click(export);
                await InkUndoCase.Until(() => export.IsEnabled, "picker suffix", token);
            }
            await Filter(target, "*.csv");
            Check(File.ReadAllText(target)=="keep this workbook" && File.ReadAllText(csvPath).Contains("中文") &&
                notice.Text=="已导出 过滤器.csv","F07-17 CSV filter corrects unchanged XLSX suffix, workbook untouched");
            File.WriteAllText(csvPath,"preserve me");
            await Filter(target, "*.csv");
            Check(File.ReadAllText(csvPath)=="preserve me" && notice.Text!.StartsWith("未能保存") &&
                !Directory.EnumerateFiles(Root,".flypin-*.xlsx").Any(), "F07-17 unconfirmed CSV collision never replaces");
            string noExt = Path.Combine(Root,"无后缀");
            await Filter(noExt, "*.csv");
            await Filter(noExt, null);
            Check(File.ReadAllText(noExt + ".csv").Contains("中文") &&
                File.ReadAllBytes(noExt + ".xlsx") is [80,75, ..] && !File.Exists(noExt),
                "F07-17 missing extensions follow CSV filter or default XLSX");
            return;
        }
        RectangleSelection(); // Export the full document even with a smaller active range.
        // The layout engine rounds DIP edges to physical pixels at fractional scaling.
        bool Size(Button b,double w) => b.Width == w && b.Height == 37 &&
            Math.Abs(b.Bounds.Width - w)*RenderScaling <= 1.001 && Math.Abs(b.Bounds.Height - 37)*RenderScaling <= 1.001;
        Check((string?)export.Content == "导出文档…" && Size(selected,104) && Size(export,115),
            $"F07-17 original table transfer buttons {selected.Bounds.Size}, {export.Bounds.Size} at {RenderScaling}");
        var folder = Directory.CreateDirectory(Path.Combine(Root,"表格 导出")).FullName;
        async Task Pick(string? extension)
        {
            int calls = 0;
            string? destination = extension == null ? null : Path.Combine(folder,"识别表格"+extension);
            FilePickerSaveOptions? received = null;
            DBus.VariantValue? filters = null;
            TestTablePicker = (options,portal) =>
            {
                calls++;
                received = options;
                filters = portal;
                return (destination, extension == null ? null : "*" + extension);
            };
            Click(export);
            await InkUndoCase.Until(() => export.IsEnabled,"file picker completion",token);
            var choices = received?.FileTypeChoices;
            Check(calls == 1 && received?.Title == "导出表格" && received.SuggestedFileName == "识别表格.xlsx" &&
                received.DefaultExtension == "xlsx" && received.ShowOverwritePrompt == true &&
                choices is { Count: 2 } && choices[0].Name == "Excel 工作簿" && choices[0].Patterns!.SequenceEqual(["*.xlsx"]) &&
                choices[1].Name == "CSV 表格" && choices[1].Patterns!.SequenceEqual(["*.csv"]) &&
                selection == new CellRange(0,2,2,2),"F07-17 "+(extension ?? "cancel")+" intercepted dual-format picker "+notice.Text);
            if (DesktopCapture.UsesPortal)
            {
                static bool Match(DBus.VariantValue filter,string name,string glob) =>
                    filter.GetItem(0).GetString() == name && filter.GetItem(1).Count == 1 &&
                    filter.GetItem(1).GetItem(0).GetItem(0).GetUInt32() == 0 &&
                    filter.GetItem(1).GetItem(0).GetItem(1).GetString() == glob;
                Check(filters is { Count: 2 } f && Match(f.GetItem(0),"Excel 工作簿","*.xlsx") &&
                    Match(f.GetItem(1),"CSV 表格","*.csv"),"F07-17 Wayland save filters before portal dispatch");
            }
            Check(destination == null ? !File.Exists(DirectoryFile) && !Directory.EnumerateFileSystemEntries(folder).Any()
                : File.Exists(destination) && notice.Text == "已导出 "+Path.GetFileName(destination),
                "F07-17 picker "+(extension ?? "cancel")+" "+notice.Text);
        }
        await Pick(null);
        await Pick(".xlsx");
        using (var zip = ZipFile.OpenRead(Path.Combine(folder,"识别表格.xlsx")))
        using (var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open())
        {
            var sheet = XElement.Load(stream);
            XNamespace ns = sheet.Name.Namespace;
            var cells = sheet.Descendants(ns+"c").ToDictionary(c => c.Attribute("r")!.Value,c => c.Value);
            Check(sheet.Descendants(ns+"mergeCell").Single().Attribute("ref")!.Value == "A1:B2" &&
                cells.Count == 9 && cells["A1"] == "北区,\"甲\"" && cells["C1"] == "编号" && cells["C2"] == "001" &&
                cells["A3"] == "一\n二" && cells["B3"] == "表格" && cells["C3"] == "数据" &&
                cells["A4"] == "中文" && cells["B4"] == "7" && cells["C4"] == "8",
                "F07-17 button XLSX full sheet, A1:B2, exact nine text cells including Chinese and line break");
        }
        await Pick(".csv");
        const string csv = "\"北区,\"\"甲\"\"\",\"\",\"编号\"\r\n\"\",\"\",\"001\"\r\n" +
            "\"一\n二\",\"表格\",\"数据\"\r\n\"中文\",\"7\",\"8\"\r\n";
        var bytes = File.ReadAllBytes(Path.Combine(folder,"识别表格.csv"));
        Check(bytes.SequenceEqual(Encoding.UTF8.GetBytes("\uFEFF"+csv)) && Directory.GetFiles(folder).Length == 2,
            "F07-17 same button CSV, BOM, four records, quoted comma, doubled quotes, embedded LF and merge placeholders");
    }
}
#endif
