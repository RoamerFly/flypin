using System;
using System.Linq;
using System.Windows.Forms;

internal sealed class RecognizedTable : DataGridView
{
    internal RecognizedTable()
    {
        Name = "recognizedCells";
        AccessibleName = "识别到的表格";
        Dock = DockStyle.Fill;
        BackgroundColor = Aurora.Night;
        GridColor = Aurora.Edge;
        BorderStyle = BorderStyle.None;
        EnableHeadersVisualStyles = false;
        ColumnHeadersDefaultCellStyle.BackColor = RowHeadersDefaultCellStyle.BackColor = Aurora.Panel;
        ColumnHeadersDefaultCellStyle.ForeColor = RowHeadersDefaultCellStyle.ForeColor = Aurora.Light;
        DefaultCellStyle.BackColor = Aurora.Field;
        DefaultCellStyle.ForeColor = Aurora.Light;
        DefaultCellStyle.SelectionBackColor = Aurora.Mint;
        DefaultCellStyle.SelectionForeColor = Aurora.Night;
        AllowUserToAddRows = AllowUserToDeleteRows = false;
        SelectionMode = DataGridViewSelectionMode.CellSelect;
        ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
        RowHeadersWidth = 52;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
    }
    internal void LoadText(string text)
    {
        Columns.Clear();
        if (string.IsNullOrWhiteSpace(text)) return;
        var rows = text.Replace("\r","").Split('\n').Select(row => row.Split('\t')).ToArray();
        for (int c=0; c<rows.Max(row => row.Length); c++)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "列 " + (c+1), MinimumWidth = 72,
                SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var row in rows)
        {
            int index = Rows.Add(row);
            Rows[index].HeaderCell.Value = (index+1).ToString();
        }
        ClearSelection();
    }
    internal string[][] Values(bool selectedOnly)
    {
        EndEdit();
        var selected = SelectedCells.Cast<DataGridViewCell>().ToArray();
        bool subset = selectedOnly && selected.Length > 0;
        int left = subset ? selected.Min(c=>c.ColumnIndex) : 0, right = subset ? selected.Max(c=>c.ColumnIndex)+1 : ColumnCount;
        int top = subset ? selected.Min(c=>c.RowIndex) : 0, bottom = subset ? selected.Max(c=>c.RowIndex)+1 : RowCount;
        var values = new string[bottom-top][];
        for (int row=top; row<bottom; row++)
        {
            var line = new string[right-left];
            for (int col=left; col<right; col++)
            {
                var cell = this[col,row];
                line[col-left] = !subset || cell.Selected ? Convert.ToString(cell.Value) : "";
            }
            values[row-top] = line;
        }
        return values;
    }
    internal string ClipboardText()
    {
        return string.Join("\r\n",Values(true).Select(row => string.Join("\t",row.Select(value =>
            value.IndexOfAny(new[]{'\t','\r','\n','"'}) < 0 ? value : "\"" + value.Replace("\"","\"\"") + "\""))));
    }
}
