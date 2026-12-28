using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private const int TextLimit = 12000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string? original;
    private PixelSize textSize;

    internal PinWindow(string text, Action<string> report, Guid? restoredId = null)
        : this(null, report, restoredId, null, null, CheckedText(text)) { }

    private static string CheckedText(string text)
    {
        if (text.Length == 0) throw new IOException("文字贴图内容为空。");
        if (text.Length > TextLimit) throw new IOException("文本贴图最多支持 12000 个字符。");
        return text;
    }

    private static string ReadTextPin(string path)
    {
        if (new FileInfo(path).Length > TextLimit * 3) throw new IOException("文字贴图过长。");
        return StrictUtf8.GetString(File.ReadAllBytes(path));
    }

    private async void CopyText(string value)
    {
        try
        {
            if (PinInput.IsGnomeWayland(this))
                await GnomeClipboard.Publish("text/plain;charset=utf-8", StrictUtf8.GetBytes(value));
            else await (Clipboard ?? throw new IOException("剪贴板不可用。")).SetTextAsync(value);
            report("已复制文字。");
        }
        catch (Exception) { report("复制失败，请检查剪贴板后重试。"); }
    }

    private Control BuildTextPin(List<MenuItem> menu, string value)
    {
        bool color = PinColor.TryParse(value, out var parsed);
        string action = color ? "复制原始值" : "复制原文";
        var copy = new MenuItem { Header = action };
        copy.Click += (_,_) => CopyText(value);
        menu.Add(copy);
        var panel = new StackPanel { Width = 420, Background = Brushes.White };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 42,
            Background = Brush.Parse("#126450") };
        var title = new TextBlock { Text = color ? "颜色贴图" : "文字贴图", Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold, FontSize = 15, Padding = new Thickness(14,10) };
        title.PointerPressed += (_,e) => {
            if (e.GetCurrentPoint(title).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        var button = new Button { Content = new TextBlock { Text = action, FontSize = 13, Foreground = Brushes.White },
            Background = Brush.Parse("#185541"), Padding = new Thickness(10,4), Margin = new Thickness(0,0,8,0),
            BorderThickness = new Thickness(0), Focusable = false };
        AutomationProperties.SetName(button,action);
        button.Click += (_,_) => CopyText(value);
        Grid.SetColumn(button,1);
        header.Children.Add(title);
        header.Children.Add(button);
        panel.Children.Add(header);
        if (color)
        {
            var swatch = new Grid { Height = 64, ColumnDefinitions = new ColumnDefinitions("*,*") };
            var brush = new SolidColorBrush(Color.FromArgb(parsed.A, parsed.R, parsed.G, parsed.B));
            for (int i=0; i<2; i++)
            {
                var half = new Border { Background = i == 0 ? Brushes.White : Brushes.Black,
                    Child = new Border { Background = brush } };
                Grid.SetColumn(half,i);
                swatch.Children.Add(half);
            }
            panel.Children.Add(swatch);
            var formats = PinColor.Formats(parsed);
            for (int i=0; i<formats.Length; i++)
            {
                string output = formats[i];
                var item = new MenuItem { Header = PinColor.Names[i] + "   " + output };
                item.Click += (_,_) => CopyText(output);
                menu.Add(item);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("112,*") };
                row.Children.Add(new TextBlock { Text = PinColor.Names[i], Foreground = Brush.Parse("#446B60") });
                var code = new TextBlock { Text = output, Foreground = Brush.Parse("#123B31") };
                Grid.SetColumn(code,1);
                row.Children.Add(code);
                var format = new Button { Content = row, Height = 34, Padding = new Thickness(14,4),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = i%2 == 0 ? Brushes.White : Brush.Parse("#F1F7F4"),
                    BorderThickness = new Thickness(0), Focusable = false };
                ToolTip.SetTip(format,"点击复制 " + PinColor.Names[i]);
                format.Click += (_,_) => CopyText(output);
                panel.Children.Add(format);
            }
            panel.Children.Add(new TextBlock { Text = "原始值    " + value.Trim(), Height = 36,
                TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(14,7),
                Foreground = Brush.Parse("#446B60") });
            textSize = new PixelSize(420,346);
        }
        else
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = 16,
                Padding = new Thickness(15,12), Foreground = Brush.Parse("#123B31") };
            text.Measure(new Size(420,double.PositiveInfinity));
            int height = (int)Math.Clamp(Math.Ceiling(text.DesiredSize.Height),56,360);
            var viewer = new ScrollViewer { Content = text, Height = height,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            // At either scroll limit, keep the wheel from resizing the pin under the reader.
            viewer.PointerWheelChanged += (_,e) => {
                if (viewer.Extent.Height > viewer.Viewport.Height) e.Handled = true;
            };
            panel.Children.Add(viewer);
            textSize = new PixelSize(420,42+height);
        }
        panel.Height = textSize.Height;
        return new Viewbox { Child = panel };
    }
}
