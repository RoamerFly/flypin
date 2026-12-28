using Avalonia.Controls;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    private MenuFlyout? inkMenu;
    private MenuFlyout? OpenMenu => inkMenu?.IsOpen == true ? inkMenu :
        moreMenu?.IsOpen == true ? moreMenu : null;

    private void ShowInkMenu()
    {
        var owner = toolButtons.GetValueOrDefault(RegionAction.Annotate) ?? moreButton;
        if (owner == null || inkMenu?.IsOpen == true) return;
        ClearCaption();
        var menu = inkMenu = new MenuFlyout { ItemsSource = InkChoices() };
        menu.Closed += (_,_) => { if (inkMenu==menu) inkMenu=null; };
        menu.ShowAt(owner);
    }

    private List<Control> InkChoices()
    {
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
        Add("编辑选中样式", async () => await EditInkStyle(), ink?.CanEditStyle == true);
        items.Add(new Separator());
        Option("矩形", PinTool.Box);
        Option("椭圆", PinTool.Ellipse);
        Option("箭头", PinTool.Arrow);
        Option("折线", PinTool.Polyline);
        Option("曲线", PinTool.Curve);
        Option("画笔", PinTool.Pen);
        Option("文字", PinTool.Text);
        Option("序号", PinTool.Number);
        Option("高亮", PinTool.HighlightBox);
        Option("马赛克", PinTool.Mosaic);
        Option("实色遮挡", PinTool.Cover);
        Option("聚光灯", PinTool.Spotlight);
        Option("水印", PinTool.Watermark);
        Option("局部放大", PinTool.Magnify);
        Option("橡皮擦", PinTool.Erase);
        items.Add(new Separator());
        Add("重做", () => ink?.Redo(), ink?.CanRedo == true);
        Add("清空标注", () => ink?.Clear(), ink is { Marks.Length: > 0 });
        return items;
    }

    private async Task EditInkStyle()
    {
        if (ink is not { CanEditStyle: true } model || TopLevel.GetTopLevel(this) is not Window owner) return;
        await SaveWindow.EditAnnotationStyle(owner,model,() => ink == model);
        RefreshInk();
        if (!passive) Focus();
    }
}
