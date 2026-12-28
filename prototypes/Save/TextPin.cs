using System.Text;
using Avalonia;
using Avalonia.Controls;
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

#if CLASSIC_NATIVE
    private Action<string>? textCopyFixture;
#endif
    private async void CopyText(string value)
    {
#if CLASSIC_NATIVE
        if (textCopyFixture != null) { textCopyFixture(value); return; }
#endif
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
        if (PinColor.TryParse(value, out var parsed))
        {
            textSize = new PixelSize(346,288);
            var group = new MenuItem { Header = "复制色值" };
            menu.Add(group);
            var panel = new StackPanel { Width = textSize.Width, Height = textSize.Height };
            panel.Children.Add(CardHeader("颜色贴图"));
            panel.Children.Add(new ColorSwatch(Color.FromArgb(parsed.A, parsed.R, parsed.G, parsed.B)) { Height = 62 });
            var outputs = new[] { value.Trim() }.Concat(PinColor.Formats(parsed)).ToArray();
            for (int i = 0; i < outputs.Length; i++)
            {
                string label = i == 0 ? "原始值" : PinColor.Names[i-1];
                string output = outputs[i];
                var item = new MenuItem { Header = label + "　" + output };
                if (i == 0) item.InputGesture = new KeyGesture(Key.C,KeyModifiers.Control);
                item.Click += (_,_) => CopyText(output);
                group.Items.Add(item);
                // The card has the original value plus four rows. The menu
                // exposes all conversions, including CMYK and normalized RGBA.
                if (i >= 5) continue;
                var code = CardLabel(output,15);
                code.FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace");
                var row = new Grid { ColumnDefinitions = new("68,*"), Margin = new(14,0),
                    Children = { CardLabel(label,13,"FlyPinMint"), code } };
                Grid.SetColumn(code,1);
                var line = new Border { Height = 34, Child = row, BorderThickness = new(0,0,0,i == 4 ? 0 : 1) };
                line.Bind(Border.BorderBrushProperty,line.GetResourceObservable("FlyPinEdge"));
                panel.Children.Add(line);
            }
            return CardSurface(panel);
        }
        var copy = new MenuItem { Header = "复制原文", InputGesture = new KeyGesture(Key.C,KeyModifiers.Control) };
        copy.Click += (_,_) => CopyText(value);
        menu.Add(copy);
        var text = CardLabel(value,17);
        text.LineHeight = 24;
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        text.Measure(new Size(560,double.PositiveInfinity));
        int width = Math.Clamp(34 + (int)Math.Ceiling(text.DesiredSize.Width),160,592);
        int height = Math.Clamp(30 + (int)Math.Ceiling(text.DesiredSize.Height),48,32000);
        text.VerticalAlignment = VerticalAlignment.Top;
        textSize = new PixelSize(width,height+36);
        var body = new Border { Child = text, Padding = new(16,14,16,0), Height = height, ClipToBounds = true };
        return CardSurface(new StackPanel { Width = width, Height = textSize.Height,
            Children = { CardHeader("文字贴图",small:true),body } });
    }

    private static TextBlock CardLabel(string text, double size = 14, string key = "FlyPinLight")
    {
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty,label.GetResourceObservable(key));
        return label;
    }

    private static Grid CardHeader(string title, TextBlock? detail = null, bool small = false)
    {
        var label = CardLabel(title,small ? 14 : 17);
        if (!small) label.FontWeight = FontWeight.Bold;
        label.Margin = new Thickness(small ? 13 : 16,0);
        var shade = new Border { Opacity = small ? 0 : .41 };
        shade.Bind(Border.BackgroundProperty,shade.GetResourceObservable("FlyPinNight"));
        var header = new Grid { Height = small ? 36 : 54, Children = { new AuroraSky(), shade, label } };
        if (detail != null)
        {
            detail.HorizontalAlignment = HorizontalAlignment.Right;
            detail.Margin = new(0,0,16,0);
            header.Children.Add(detail);
        }
        return header;
    }

    private static Viewbox CardSurface(Control content)
    {
        var shell = new Border { Child = content, ClipToBounds = true, CornerRadius = new(10) };
        shell.Bind(Border.BackgroundProperty,shell.GetResourceObservable("FlyPinNight"));
        return new Viewbox { Child = shell, Stretch = Stretch.Fill };
    }

    private sealed class ColorSwatch(Color color) : Control
    {
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White,new Rect(Bounds.Size));
            const int side = 8;
            for (int y = 0; y < Bounds.Height; y += side)
                for (int x = (y/side % 2)*side; x < Bounds.Width; x += side*2)
                    context.FillRectangle(Brushes.Silver,new Rect(x,y,Math.Min(side,Bounds.Width-x),Math.Min(side,Bounds.Height-y)));
            context.FillRectangle(new SolidColorBrush(color),new Rect(Bounds.Size));
        }
    }
}
