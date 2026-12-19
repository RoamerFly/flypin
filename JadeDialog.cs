using System;
using System.Drawing;
using System.Windows.Forms;

internal static class JadeDialog
{
    public static DialogResult Show(string message, string title = "FlyPin", MessageBoxButtons buttons = MessageBoxButtons.OK)
    {
        return Show(Form.ActiveForm, message, title, buttons);
    }
    public static DialogResult Show(IWin32Window owner, string message, string title = "FlyPin",
                                    MessageBoxButtons buttons = MessageBoxButtons.OK)
    {
        return Open(owner, title, message, buttons, null);
    }
    public static string Ask(IWin32Window owner, string title, string label, string initial = "")
    {
        using (var edit = new TextBox { AccessibleName = label, Text = initial })
            return Open(owner, title, label, MessageBoxButtons.OKCancel, edit) == DialogResult.OK ? edit.Text : "";
    }

    static DialogResult Open(IWin32Window owner, string title, string message, MessageBoxButtons buttons, TextBox input)
    {
        using (var dialog = new AuroraWindow { Text = title, Banner = title, ShowInTaskbar = false, MinimizeBox = false,
            MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent })
        {
            int lines = TextRenderer.MeasureText(message, dialog.Font, new Size(365, 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int bodyHeight = Math.Min(220, Math.Max(32, lines + 10));
            dialog.ClientSize = new Size(410, bodyHeight + (input == null ? 76 : 117));
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = input == null ? 2 : 3,
                Padding = new Padding(14, 8, 14, 8) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(360, 0), Text = message, UseMnemonic = false });
            grid.Controls.Add(scroll, 0, 0);
            if (input != null)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
                grid.Controls.Add(new JadeField(input), 0, 1);
                dialog.Shown += (s,e) => input.Focus();
            }
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var foot = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            grid.Controls.Add(foot, 0, input == null ? 1 : 2);
            bool binary = buttons == MessageBoxButtons.YesNo;
            var accept = new SoftButton { Text = binary ? "是" : "确定", Size = new Size(85, 33),
                Primary = true, DialogResult = binary ? DialogResult.Yes : DialogResult.OK };
            foot.Controls.Add(accept);
            dialog.AcceptButton = accept;
            if (buttons != MessageBoxButtons.OK)
            {
                var cancel = new SoftButton { Text = binary ? "否" : "取消", Size = new Size(76, 33),
                    DialogResult = binary ? DialogResult.No : DialogResult.Cancel };
                foot.Controls.Add(cancel);
                dialog.CancelButton = cancel;
            }
            else dialog.CancelButton = accept;
            dialog.Controls.Add(grid);
            return dialog.ShowDialog(owner);
        }
    }
}
