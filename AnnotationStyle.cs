using System;
using System.Drawing;
using System.Windows.Forms;

internal partial class Workbench
{
    void EditSelected()
    {
        var original = canvas.Selected;
        if (original == null || !original.CanEditStyle)
            return;
        var mark = ChooseMarkStyle(this, original);
        if (mark == null) return;
        review.EditMarks(review.Info.Marks.IndexOf(original), 1, mark);
        canvas.SelectMark(mark);
        Changed();
    }
    internal static Mark ChooseMarkStyle(Form owner, Mark original)
    {
        var mark = original.Copy();
        using (var dialog = new AuroraWindow { Text = "编辑标注", Banner = "编辑标注", ClientSize = new Size(402, 200),
                                               FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false,
                                               MaximizeBox = false, MinimizeBox = false,
                                               StartPosition = FormStartPosition.CenterParent })
        {
            int y = 12;
            Action<string, Control> row = (label, field) =>
            {
                dialog.Controls.Add(new Label { Text = label, Bounds = new Rectangle(16, y, 100, 36),
                                                TextAlign = ContentAlignment.MiddleLeft });
                field.Dock = DockStyle.None;
                field.Bounds = new Rectangle(120, y, 262, 36);
                dialog.Controls.Add(field);
                y += 48;
            };
            bool fill = mark.Kind == "cover" || mark.Kind == "highlight";
            if (mark.Kind != "mosaic")
            {
                var color = Color.FromArgb(mark.ColorArgb);
                if (fill && !mark.CustomFill)
                    color = mark.Kind == "cover" ? Color.Black : Color.FromArgb(85, 255, 127);
                var ink = new SoftButton { Text = "#" + (color.ToArgb() & 0xffffff).ToString("X6"), Swatch = color };
                ink.Click += (s, e) =>
                {
                    using (var picker = new ColorDialog { Color = color })
                    {
                        if (picker.ShowDialog(dialog) != DialogResult.OK)
                            return;
                        color = picker.Color;
                        ink.Swatch = color;
                        ink.Text = "#" + (color.ToArgb() & 0xffffff).ToString("X6");
                        mark.ColorArgb = color.ToArgb();
                        mark.CustomFill = fill;
                        ink.Invalidate();
                    }
                };
                row("颜色", ink);
            }
            bool watermark = mark.Kind == "watermark", magnify = mark.Kind == "magnify";
            bool text = mark.Kind == "text" || watermark, mosaic = mark.Kind == "mosaic";
            if (!fill && mark.Kind != "number")
            {
                int min = text ? 8 : mosaic ? 2 : 1;
                decimal initial = text                   ? (decimal)mark.TextSize
                                  : mosaic               ? mark.BlockSize
                                  : mark.Width > 0       ? mark.Width
                                  : mark.Kind == "arrow" ? 8
                                                         : 5;
                var number = new NumericUpDown { Minimum = min, Maximum = 128, DecimalPlaces = text ? 2 : 0,
                                                 Value = Math.Max(min, Math.Min(128, initial)) };
                string label = text ? "字号（像素）" : mosaic ? "块大小（像素）" : "线宽（像素）";
                number.ValueChanged += (s, e) =>
                {
                    if (text)
                        mark.TextSize = (float)number.Value;
                    else if (mosaic)
                        mark.BlockSize = (int)number.Value;
                    else
                        mark.Width = (int)number.Value;
                };
                row(label, new JadeStepper(number, label));
            }
            if (watermark || magnify)
            {
                string label = watermark ? "不透明度（%）" : "放大倍率";
                int minimum = watermark ? 5 : 2, maximum = watermark ? 100 : 5;
                int value = watermark ? mark.OpacityPercent : mark.Magnification;
                var number = new NumericUpDown { Minimum=minimum, Maximum=maximum,
                    Value=Math.Max(minimum,Math.Min(maximum,value)) };
                number.ValueChanged += (s,e) => {
                    if (watermark) mark.OpacityPercent=(int)number.Value;
                    else mark.Magnification=(int)number.Value;
                };
                row(label,new JadeStepper(number,label));
            }
            if (mark.Kind == "arrow")
            {
                var style = new JadeSelect("实心箭头","线形箭头","双向箭头") {
                    AccessibleName="箭头样式", SelectedIndex=Math.Max(0,Math.Min(2,mark.ArrowStyle)) };
                style.SelectedIndexChanged += (s,e) => mark.ArrowStyle=style.SelectedIndex;
                row("箭头样式",style);
            }
            if (text)
            {
                var value = new TextBox { Text = mark.Text, Multiline = true, ScrollBars = ScrollBars.Vertical };
                value.TextChanged += (s, e) => mark.Text = value.Text;
                row("文字", new JadeField(value));
            }
            var ok = new SoftButton { Text = "应用", Primary = true, Bounds = new Rectangle(286, y, 96, 36),
                                      DialogResult = DialogResult.OK };
            var cancel = new SoftButton { Text = "取消", Bounds = new Rectangle(182, y, 96, 36),
                                          DialogResult = DialogResult.Cancel };
            dialog.Controls.AddRange(new Control[] { ok, cancel });
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            dialog.ClientSize = new Size(402, y + 50);
            if (dialog.ShowDialog(owner) != DialogResult.OK)
                return null;
        }
        if (mark.Width == original.Width && mark.BlockSize == original.BlockSize &&
            mark.TextSize == original.TextSize && mark.Text == original.Text && mark.ColorArgb == original.ColorArgb &&
            mark.CustomFill == original.CustomFill && mark.OpacityPercent == original.OpacityPercent &&
            mark.Magnification == original.Magnification && mark.ArrowStyle == original.ArrowStyle)
            return null;
        return mark;
    }
}
