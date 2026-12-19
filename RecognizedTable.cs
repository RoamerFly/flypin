using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class RecognizedTable : DataGridView
{
    internal Rectangle[] Merges { get; private set; }
    internal RecognizedTable()
    {
        Merges = new Rectangle[0];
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
        DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        AllowUserToAddRows = AllowUserToDeleteRows = false;
        SelectionMode = DataGridViewSelectionMode.CellSelect;
        ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
        RowHeadersWidth = 52;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        var actions = new CapturePrivateMenu { Renderer = new JadeMenuRenderer(), BackColor = Aurora.Panel,
            ForeColor = Aurora.Light, ShowImageMargin = false };
        var editLines = actions.Items.Add("编辑多行文字", null, (s,e) => EditLines(CurrentCellAddress));
        var merge = actions.Items.Add("合并所选单元格", null, (s,e) => MergeSelection());
        var split = actions.Items.Add("拆分合并单元格", null, (s,e) => SplitCurrent());
        merge.ToolTipText = "保留左上角的文字。其它格有内容时，请先整理文字。";
        actions.Opening += (s,e) =>
        {
            editLines.Enabled = !ReadOnly && CurrentCell != null;
            merge.Enabled = !ReadOnly && SelectionToMerge() != Rectangle.Empty;
            split.Enabled = !ReadOnly && !SpanAt(CurrentCellAddress).IsEmpty;
        };
        ContextMenuStrip = actions;
    }
    internal void LoadResult(TableResult table)
    {
        Merges = new Rectangle[0];
        Columns.Clear();
        if (table == null) return;
        var rows = table.Rows;
        for (int c = 0; c < rows[0].Length; c++)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "列 " + (c+1), MinimumWidth = 72,
                SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var row in rows)
        {
            int index = Rows.Add(row);
            Rows[index].HeaderCell.Value = (index+1).ToString();
            GrowRow(index, row.Max(value => (value ?? "").Count(ch => ch == '\n') + 1));
        }
        ApplyMerges(table.Merges);
        ClearSelection();
        Invalidate();
    }
    void GrowRow(int row, int lines)
    {
        Rows[row].Height = Math.Min(360, Math.Max(Rows[row].Height, 10 + Font.Height * lines));
    }
    Rectangle SpanAt(Point address)
    {
        return Merges.FirstOrDefault(span => span.Contains(address));
    }
    void ApplyMerges(Rectangle[] spans)
    {
        Merges = spans.OrderBy(span => span.Top).ThenBy(span => span.Left).ToArray();
        for (int y = 0; y < RowCount; y++)
            for (int x = 0; x < ColumnCount; x++)
                this[x,y].ReadOnly = !SpanAt(new Point(x,y)).IsEmpty;
        Invalidate();
    }
    Rectangle SelectionToMerge()
    {
        var selected = SelectedCells.Cast<DataGridViewCell>().ToArray();
        if (selected.Length < 2) return Rectangle.Empty;
        var range = Rectangle.FromLTRB(selected.Min(c => c.ColumnIndex), selected.Min(c => c.RowIndex),
            selected.Max(c => c.ColumnIndex) + 1, selected.Max(c => c.RowIndex) + 1);
        if (range.Width * range.Height != selected.Length || Merges.Any(span => span.IntersectsWith(range)) ||
            selected.Any(c => (c.ColumnIndex != range.Left || c.RowIndex != range.Top) &&
                               !string.IsNullOrEmpty(Convert.ToString(c.Value))))
            return Rectangle.Empty;
        return range;
    }
    void MergeSelection()
    {
        EndEdit();
        var range = SelectionToMerge();
        if (!range.IsEmpty) ApplyMerges(Merges.Concat(new[] { range }).ToArray());
    }
    void SplitCurrent()
    {
        var span = SpanAt(CurrentCellAddress);
        if (!span.IsEmpty) ApplyMerges(Merges.Where(range => range != span).ToArray());
    }
    void EditLines(Point address)
    {
        if (ReadOnly || address.X < 0 || address.Y < 0) return;
        var span = SpanAt(address);
        if (!span.IsEmpty) address = span.Location;
        var cell = this[address.X, address.Y];
        using (var dialog = new AuroraWindow { Banner = "编辑单元格", Text = "编辑单元格",
            ClientSize = new Size(450, 240), StartPosition = FormStartPosition.CenterParent, Padding = new Padding(10) })
        {
            var value = Convert.ToString(cell.Value).Replace("\r\n", "\n").Replace("\n", "\r\n");
            var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true,
                ScrollBars = ScrollBars.Vertical, Text = value };
            var done = new SoftButton { Name = "applyCell", Text = "应用", Primary = true, Dock = DockStyle.Bottom,
                Height = 38, DialogResult = DialogResult.OK };
            dialog.Controls.Add(new JadeField(text));
            dialog.Controls.Add(done);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            cell.Value = text.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            GrowRow(address.Y, Convert.ToString(cell.Value).Count(ch => ch == '\n') + 1);
            Invalidate();
        }
    }
    protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseDown(e);
        if (e.Button == MouseButtons.Right && e.ColumnIndex >= 0 && e.RowIndex >= 0)
        {
            var cell = this[e.ColumnIndex, e.RowIndex];
            if (!cell.Selected) CurrentCell = cell;
        }
    }
    protected override void OnCellDoubleClick(DataGridViewCellEventArgs e)
    {
        base.OnCellDoubleClick(e);
        var address = new Point(e.ColumnIndex, e.RowIndex);
        if (!SpanAt(address).IsEmpty) EditLines(address);
    }
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.F2 && !SpanAt(CurrentCellAddress).IsEmpty)
        {
            EditLines(CurrentCellAddress);
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }
    protected override void OnSelectionChanged(EventArgs e)
    {
        base.OnSelectionChanged(e);
        if (Merges != null && Merges.Length > 0) Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        foreach (var span in Merges)
        {
            Rectangle visible = Rectangle.Empty;
            bool selected = false;
            for (int y = span.Top; y < span.Bottom; y++)
                for (int x = span.Left; x < span.Right; x++)
                {
                    var part = GetCellDisplayRectangle(x, y, true);
                    if (part.Width > 0 && part.Height > 0)
                        visible = visible.IsEmpty ? part : Rectangle.Union(visible, part);
                    selected |= this[x,y].Selected;
                }
            if (visible.IsEmpty) continue;
            using (var fill = new SolidBrush(selected ? Aurora.Mint : Aurora.Panel))
            using (var pen = new Pen(Aurora.Edge))
            {
                e.Graphics.FillRectangle(fill, visible);
                e.Graphics.DrawRectangle(pen, visible.X, visible.Y, visible.Width - 1, visible.Height - 1);
            }
            visible.Inflate(-5, -2);
            if (visible.Width > 0 && visible.Height > 0)
                TextRenderer.DrawText(e.Graphics, Convert.ToString(this[span.Left, span.Top].Value), Font, visible,
                    selected ? Aurora.Night : Aurora.Light, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        }
    }
    internal string[][] Values(bool selectedOnly)
    {
        EndEdit();
        var selected = SelectedCells.Cast<DataGridViewCell>().ToArray();
        bool subset = selectedOnly && selected.Length > 0;
        int left = subset ? selected.Min(c=>c.ColumnIndex) : 0, right = subset ? selected.Max(c=>c.ColumnIndex)+1 : ColumnCount;
        int top = subset ? selected.Min(c=>c.RowIndex) : 0, bottom = subset ? selected.Max(c=>c.RowIndex)+1 : RowCount;
        var selectedMerges = subset ? Merges.Where(span => selected.Any(cell =>
            span.Contains(cell.ColumnIndex, cell.RowIndex))).ToArray() : new Rectangle[0];
        foreach (var span in selectedMerges)
        {
            left = Math.Min(left, span.Left);
            right = Math.Max(right, span.Right);
            top = Math.Min(top, span.Top);
            bottom = Math.Max(bottom, span.Bottom);
        }
        var values = new string[bottom-top][];
        for (int row=top; row<bottom; row++)
        {
            var line = new string[right-left];
            for (int col=left; col<right; col++)
            {
                var cell = this[col,row];
                line[col-left] = !subset || cell.Selected || selectedMerges.Any(span => span.Location == new Point(col,row))
                    ? Convert.ToString(cell.Value) : "";
            }
            values[row-top] = line;
        }
        return values;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && ContextMenuStrip != null) ContextMenuStrip.Dispose();
        base.Dispose(disposing);
    }
    internal string ClipboardText()
    {
        return string.Join("\r\n",Values(true).Select(row => string.Join("\t",row.Select(value =>
            value.IndexOfAny(new[]{'\t','\r','\n','"'}) < 0 ? value : "\"" + value.Replace("\"","\"\"") + "\""))));
    }
}
