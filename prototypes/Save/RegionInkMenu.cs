using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private void ShowInkMenu()
    {
        var owner = toolButtons.GetValueOrDefault(RegionAction.Annotate) ?? moreButton;
        if (owner == null) return;
        var items = new List<Control>();
        MenuItem Add(string label, Action invoke, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => { invoke(); RefreshInk(); };
            items.Add(item);
            return item;
        }
        void Option(string label, PinTool? tool)
        {
            var item = Add(label, () => UseTool(tool, false));
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = (inkMode ? ink?.Tool : null) == tool;
        }
        Option("调整选区", null);
        Option("选择标注", PinTool.Select);
        Add("编辑选中样式", async () => await EditInkStyle(), ink is { Selected: >= 0 });
        items.Add(new Separator());
        Option("矩形", PinTool.Box);
        Option("椭圆", PinTool.Ellipse);
        Option("箭头", PinTool.Arrow);
        Option("折线", PinTool.Polyline);
        Option("曲线", PinTool.Curve);
        Option("画笔", PinTool.Pen);
        Option("文字", PinTool.Text);
        Option("序号", PinTool.Number);
        Option("高亮", PinTool.Highlight);
        Option("马赛克", PinTool.Mosaic);
        Option("实色遮挡", PinTool.Cover);
        Option("聚光灯", PinTool.Spotlight);
        Option("水印", PinTool.Watermark);
        Option("局部放大", PinTool.Magnify);
        Option("橡皮擦", PinTool.Erase);
        items.Add(new Separator());
        Add("重做", () => ink?.Redo(), ink?.CanRedo == true);
        Add("清空标注", () => ink?.Clear(), ink is { Marks.Length: > 0 });
        new MenuFlyout { ItemsSource = items }.ShowAt(owner);
    }

    private async Task EditInkStyle()
    {
        if (ink is not { Selected: >= 0 } model || TopLevel.GetTopLevel(this) is not Window owner) return;
        var mark = model.Marks[model.Selected];
        var panel = new StackPanel { Margin = new(20), Spacing = 8 };
        var dialog = new Window { Title = "编辑选中样式", Width = 340, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        void Row(string title, Control editor)
        {
            var row = new Grid { ColumnDefinitions = new("96,*") };
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(editor,1);
            row.Children.Add(editor);
            panel.Children.Add(row);
        }
        var color = new TextBox { Text = $"#{mark.Color:X8}", MaxLength = 9 };
        var width = new NumericUpDown { Minimum = 1, Maximum = 128, Value = mark.Width, FormatString = "0" };
        var arrow = new ComboBox { ItemsSource = new[] { "实心箭头", "空心箭头", "双向箭头" },
            SelectedIndex = mark.ArrowStyle };
        var factor = new NumericUpDown { Minimum = 2, Maximum = 5, Value = mark.Factor, FormatString = "0" };
        var size = new NumericUpDown { Minimum = 8, Maximum = mark.Tool == PinTool.Number ? 96 : 128,
            Value = mark.Label?.Size, FormatString = "0" };
        var opacity = new NumericUpDown { Minimum = 5, Maximum = 100, Value = mark.Label?.Opacity, FormatString = "0" };
        var number = new ComboBox { ItemsSource = new[] { "1、2、3", "A、B、C", "a、b、c" }, SelectedIndex = mark.Label?.Style ?? 0 };
        var badge = new ComboBox { ItemsSource = new[] { "圆形", "方形", "纯文字" }, SelectedIndex = mark.Label?.Shape ?? 0 };
        if (!mark.Samples) Row("颜色",color);
        if (mark.Label == null && mark.Tool is not (PinTool.Magnify or PinTool.Cover or PinTool.Spotlight))
            Row(mark.Tool == PinTool.Mosaic ? "马赛克大小" : "线宽",width);
        if (mark.Tool == PinTool.Arrow) Row("箭头样式",arrow);
        if (mark.Tool == PinTool.Magnify) Row("放大倍数",factor);
        if (mark.Label != null) Row("字号",size);
        if (mark.Tool == PinTool.Watermark) Row("不透明度 %",opacity);
        if (mark.Tool == PinTool.Number) { Row("序号格式",number); Row("外形",badge); }
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var apply = new Button { Content = "确定", IsDefault = true };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            if (!Color.TryParse(color.Text,out var parsed)) { feedback.Text = "请输入有效颜色，例如 #E7462A。"; return; }
            var change = mark with { Color = parsed.ToUInt32(), Width = (int)(width.Value ?? mark.Width),
                Factor = (int)(factor.Value ?? mark.Factor), ArrowStyle = arrow.SelectedIndex };
            if (mark.Label is { } label)
                change = change with { Label = label with { Size = (int)(size.Value ?? label.Size),
                    Opacity = (int)(opacity.Value ?? label.Opacity), Style = number.SelectedIndex, Shape = badge.SelectedIndex } };
            if (change != mark && !model.Replace(change))
            {
                feedback.Text = "无法应用样式，请检查标注大小。";
                return;
            }
            dialog.Close();
        };
        panel.Children.Add(feedback);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10, Children = { cancel, apply } });
        await dialog.ShowDialog(owner);
        RefreshInk();
        Focus();
    }
}
