using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Like Preferences.ColorDialog in 1.0.1, this modal edits a local color.
    // Confirming it changes the draft only. Applying settings is a second step.
    private async Task<Color?> PickAnnotationColor(Window owner, Color initial)
    {
        var dialog = new Window { Title = "颜色", Width = 402, CanResize = false,
            SizeToContent = SizeToContent.Height, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var basic = new UniformGrid { Columns = 8, Rows = 6 };
        var value = Color.FromRgb(initial.R, initial.G, initial.B);
        var preview = new Border { Width = 68, Height = 34, CornerRadius = new(5),
            BorderBrush = Brushes.Gray, BorderThickness = new(1) };
        var label = ClassicText("");
        label.Name = "selectedColor";
        label.VerticalAlignment = VerticalAlignment.Center;
        var list = new StackPanel { Spacing = 6 };
        var bars = new Slider[3];
        bool syncing = false;
        void Select(Color next)
        {
            value = next;
            preview.Background = new SolidColorBrush(next);
            label.Text = $"#{next.R:X2}{next.G:X2}{next.B:X2}";
            syncing = true;
            bars[0].Value = next.R;
            bars[1].Value = next.G;
            bars[2].Value = next.B;
            syncing = false;
        }
        foreach (string hex in new[] {
            "FF8080","FFFF80","80FF80","00FF80","80FFFF","0080FF","FF80C0","FF80FF",
            "FF0000","FFFF00","80FF00","00FF40","00FFFF","0080C0","8080C0","FF00FF",
            "804040","FF8040","00FF00","008080","004080","8080FF","800040","FF0080",
            "800000","FF8000","008000","008040","0000FF","0000A0","800080","8000FF",
            "400000","804000","004000","004040","000080","000040","400040","400080",
            "000000","808000","808040","808080","408080","C0C0C0","D84A2F","FFFFFF" })
        {
            var color = Color.Parse("#" + hex);
            var button = new Button { Padding = new(2), Margin = new(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new Border { Background = new SolidColorBrush(color), Height = 18,
                    BorderThickness = new(1), BorderBrush = Brushes.Gray } };
            AutomationProperties.SetName(button,"#" + hex);
            ToolTip.SetTip(button,"#" + hex);
            button.Click += (_,_) => Select(color);
            basic.Children.Add(button);
        }
        for (int i=0; i<3; i++)
        {
            string channel = new[] { "红","绿","蓝" }[i];
            var bar = bars[i] = new Slider { Minimum = 0, Maximum = 255,
                TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1 };
            AutomationProperties.SetName(bar,channel);
            var number = ClassicText("0");
            var row = new Grid { ColumnDefinitions = new("26,*,38"), ColumnSpacing = 8 };
            Place(row,ClassicText(channel));
            Place(row,bar,1);
            Place(row,number,2);
            list.Children.Add(row);
            bar.ValueChanged += (_,_) =>
            {
                number.Text = ((int)bar.Value).ToString();
                if (!syncing) Select(Color.FromRgb((byte)bars[0].Value,(byte)bars[1].Value,(byte)bars[2].Value));
            };
        }
        Select(value);
        var ok = ClassicButton("确定", () => dialog.Close(true), true);
        var cancel = ClassicButton("取消", () => dialog.Close(false));
        ok.IsDefault = cancel.IsCancel = true;
        ok.Width = cancel.Width = 80;
        var footer = new Grid { ColumnDefinitions = new("Auto,*,80,80"), ColumnSpacing = 8 };
        Place(footer,preview);
        Place(footer,label,1);
        Place(footer,ok,2);
        Place(footer,cancel,3);
        dialog.Content = new StackPanel { Margin = new Thickness(18), Spacing = 10, Children =
            { ClassicText("基本颜色"), basic, ClassicText("自定义颜色"), list, footer } };
        return await ShowSettingsDialog(dialog,owner) ? value : null;
    }
}
