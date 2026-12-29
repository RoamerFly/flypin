#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;
using CellRange = System.Drawing.Rectangle;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTableEdits(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || IsVisible || canReactivate || tray != null || registered.Count != 0 ||
            Portable.Data != Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires empty isolated data and detached workbench");
        string[] all = ["multiline","merge"];
        var parts = Environment.GetEnvironmentVariable("FLYPIN_TABLE_EDITS")?.Split(',') ?? all;
        if (parts.Except(all).Any() || parts.Distinct().Count() != parts.Length)
            throw new ArgumentException("Unknown or repeated table edit case");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var part in parts)
        {
            var result = part == "multiline"
                ? new TableResult([["北区","","普通"],["","","保留"],["甲","乙","丙"]],[new(0,0,2,2)])
                : new TableResult([["","",""],["","",""],["保留","另有值","尾"]],[]);
            var window = new OcrTableWindow(result);
            try
            {
                window.Show();
                await window.ExerciseCellEdits(part,deadline.Token);
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close();
            }
        }
    }
}

internal sealed partial class OcrTableWindow
{
    internal async Task ExerciseCellEdits(string part,CancellationToken token)
    {
        using var mouse = new Pointer(842,PointerType.Mouse,true);
        var expected = table.Rows.Select(row => row.ToArray()).ToArray();
        bool Unchanged() => Values().SelectMany(row => row).SequenceEqual(expected.SelectMany(row => row));
        var span = new CellRange(0,0,2,2);
        TextBox At(int x,int y) => fields[new CellRange(x,y,1,1)];
        Task Wait(Func<bool> ready,string detail) => InkUndoCase.Until(ready,part+" "+detail,token);
        await Wait(() => IsVisible && fields.Values.All(f => f.Bounds.Width > 30 && f.Bounds.Height > 30),"table layout");

        // Use the lower-right quadrant so the merged-cell edit hits a covered cell.
        void Press(TextBox field,KeyModifiers mods = 0,bool right = false,int clicks = 1)
        {
            var at = field.TranslatePoint(new Point(field.Bounds.Width-14,field.Bounds.Height-14),this)!.Value;
            var down = new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed);
            var up = new PointerPointProperties(0,right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased);
            field.RaiseEvent(new PointerPressedEventArgs(field,mouse,this,at,1,down,mods,clicks));
            field.RaiseEvent(new PointerReleasedEventArgs(field,mouse,this,at,2,up,mods,right ? MouseButton.Right : MouseButton.Left));
        }

        async Task Choose(TextBox field,string label,bool enabled = true)
        {
            Press(field,right:true);
            var menu = field.ContextMenu ?? throw new IOException("Missing cell context menu");
            if (!menu.IsOpen) menu.Open(field);
            await Wait(() => menu.IsOpen && menu.Bounds.Height > 0,"open "+label);
            var item = menu.Items.OfType<MenuItem>().Single(m => (string?)m.Header == label);
            Check(item.IsEnabled == enabled && item.IsVisible,$"{part} {label} enabled={enabled}");
            menu.Close();
            await Wait(() => !menu.IsOpen,"dismiss "+label);
            if (enabled) item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        if (part == "merge")
        {
            const string join = "合并所选单元格", divide = "拆分合并单元格";
            Press(At(0,0));
            Press(At(1,1),KeyModifiers.Shift);
            await Choose(At(1,1),join);
            await Wait(() => fields.TryGetValue(span,out var cell) && cell.Bounds.Width > 200 && cell.Bounds.Height > 70,
                "render joined cells");
            var joined = fields[span];
            Check(fields.Count == 6 && joined.IsReadOnly && table.Merges.SequenceEqual([span]) &&
                Grid.GetColumnSpan(joined) == 2 && Grid.GetRowSpan(joined) == 2 && Unchanged(),
                "F07-15 right click inside Shift selection joins four blank cells");
            Press(At(2,1));
            Press(joined,KeyModifiers.Shift);
            await Choose(At(2,1),join,false);
            Check(selection == new CellRange(0,0,3,2) && notice.Text!.Contains("已有的合并") &&
                table.Merges.SequenceEqual([span]) && Unchanged(),"F07-15 overlapping merge refused");
            Press(joined);
            await Choose(joined,divide);
            Check(fields.Count == 9 && table.Merges.Length == 0 && fields.Values.All(f => !f.IsReadOnly &&
                Grid.GetColumnSpan(f) == 1 && Grid.GetRowSpan(f) == 1) && Unchanged(),
                "F07-15 split restores four editable cells");
            Press(At(0,2));
            Press(At(1,2),KeyModifiers.Shift);
            await Choose(At(1,2),join,false);
            Check(selection == new CellRange(0,2,2,1) && notice.Text!.Contains("其他格") &&
                table.Merges.Length == 0 && Unchanged(),"F07-15 populated neighbor blocks merge without data loss");
            return;
        }

        async Task Edit(TextBox cell,string route,string first,string second,bool apply)
        {
            await Wait(() => OwnedWindows.Any(w => w.IsVisible),route+" editor");
            var dialog = OwnedWindows.Single(w => w.IsVisible);
            await Wait(() => dialog.GetVisualDescendants().OfType<TextBox>().Any(t =>
                t.Name == "cellText" && t.Bounds.Height > 0),route+" editor layout");
            var editor = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "cellText");
            var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "applyCell");
            Check(dialog.Title == "编辑单元格" && editor.AcceptsReturn && editor.Text == cell.Text &&
                (string?)button.Content == "应用" && button.IsEnabled,"F07-14 "+route+" opens current cell");
            editor.SelectAll();
            void Input(string text) => editor.RaiseEvent(new TextInputEventArgs { RoutedEvent=InputElement.TextInputEvent,Text=text });
            Input(first);
            InkUndoCase.KeyPress(editor,Key.Enter);
            Input(second);
            string lines = first+"\n"+second;
            Check(dialog.IsVisible && editor.Text?.ReplaceLineEndings("\n") == lines && Unchanged(),
                "F07-14 "+route+" Enter inserts a newline in the draft only");
            if (apply)
            {
                if (cell.IsReadOnly) await Snap(dialog,"table-multiline");
                expected[Grid.GetRow(cell)][Grid.GetColumn(cell)] = lines;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else dialog.Close();
            await Wait(() => !dialog.IsVisible && Unchanged(),route+" close and settle");
            Check(table.Merges.SequenceEqual([span]) && fields.Count == 6 && Unchanged(),
                "F07-14 "+route+(apply ? " applied to anchor only" : " close discarded draft"));
        }

        var ordinary = At(2,0);
        ordinary.Focus();
        await Wait(() => ordinary.IsKeyboardFocusWithin,"ordinary cell focus");
        InkUndoCase.KeyPress(ordinary,Key.F2);
        Check(!ordinary.IsReadOnly && !OwnedWindows.Any(w => w.IsVisible),"F07-14 F2 keeps ordinary cell inline");
        await Choose(ordinary,"编辑多行文字");
        await Edit(ordinary,"ordinary menu","普通","第二行",true);
        await Choose(ordinary,"编辑多行文字");
        await Edit(ordinary,"ordinary menu","取消","不写入",false);
        var merged = fields[span];
        merged.Focus();
        await Wait(() => merged.IsKeyboardFocusWithin,"merged cell focus");
        Check(merged.IsReadOnly,"F07-14 merged cell protected from inline replacement");
        InkUndoCase.KeyPress(merged,Key.F2);
        await Edit(merged,"merged F2","北区","NORTH",true);
        Press(merged,clicks:2);
        await Edit(merged,"merged lower-right double click","取消","不写入",false);
    }
}
#endif
