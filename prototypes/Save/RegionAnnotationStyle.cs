using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System.Globalization;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // JadeDialog.Ask in 1.0.1 accepts the initial single line in a separate
    // window. Multiline edits belong to the selected mark's style dialog.
    internal static Window AnnotationPrompt(TextBox input,bool watermark)
    {
        string title=watermark ? "添加水印" : "添加文字";
        string label=watermark ? "输入水印文字" : "要写在图上的文字";
        // JadeDialog.Ask reserves 32+117 px for a single line and AuroraWindow
        // adds the 41 px banner without shrinking the entry or button rows.
        var dialog=new Window { Title=title, Width=410, Height=32+117+41,
            CanResize=false,CanMaximize=false,CanMinimize=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        ClassicCaptureFields.Apply(dialog);
        input.Name="annotationText";
        input.AcceptsReturn=false;
        input.MaxLength=2048;
        input.Margin=new Thickness(3);
        input.CornerRadius=new CornerRadius(10);
        input.VerticalContentAlignment=VerticalAlignment.Center;
        input.Bind(TextBox.BorderBrushProperty,input.GetResourceObservable("FlyPinEdge"));
        ConfigureEditor(input);
        AutomationProperties.SetName(input,label);
        var cancel=ClassicButton("取消",()=>dialog.Close(false));
        var accept=ClassicButton("确定",()=>dialog.Close(true),true);
        cancel.IsCancel=true;
        accept.IsDefault=true;
        cancel.Width=76;
        accept.Width=85;
        cancel.Height=accept.Height=33;
        cancel.VerticalContentAlignment=accept.VerticalContentAlignment=VerticalAlignment.Center;
        var body=new Grid { Margin=new Thickness(14,8),RowDefinitions=new("*,40,42") };
        var hint=Place(body,ClassicText(label));
        hint.FontSize=12;
        hint.Margin=new Thickness(3);
        hint.VerticalAlignment=VerticalAlignment.Top;
        Place(body,input,row:1);
        Place(body,new StackPanel { Orientation=Orientation.Horizontal,Spacing=6,
            HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(6,0),Children={cancel,accept} },row:2);
        dialog.Content=new StackPanel { Children={ ClassicTitleStrip(title),body } };
        if (OperatingSystem.IsLinux() && !DesktopCapture.UsesPortal)
        {
            // On X11 Opened can precede native focus and the IBus input context.
            // Focus only on first activation, never when returning to an edit.
            void FirstActivation(object? sender,EventArgs args)
            {
                dialog.Activated-=FirstActivation;
                Avalonia.Threading.Dispatcher.UIThread.Post(()=>
                {
                    if (!dialog.IsActive || !dialog.IsVisible || dialog.FocusManager?.GetFocusedElement()!=null) return;
                    input.Focus();
                    input.SelectAll();
                },Avalonia.Threading.DispatcherPriority.Background);
            }
            dialog.Activated+=FirstActivation;
        }
        else dialog.Opened+=(_,_)=>{ input.Focus(); input.SelectAll(); };
        return dialog;
    }

    // The selection and the workbench edit a copy of one selected mark.
    // Only Apply creates a history entry. The model can change while a modal
    // dialog is open, for example when a capture replaces the document.
    internal static async Task<bool> EditAnnotationStyle(Window owner,RegionInk model,Func<bool> current)
    {
        if (!model.CanEditStyle) return false;
        int index = model.Selected;
        var mark = model.Marks[index];
        var label = mark.Label;
        bool text = mark.Tool is PinTool.Text or PinTool.Watermark;
        bool mosaic = mark.Tool == PinTool.Mosaic;
        bool fill = mark.Tool is PinTool.HighlightBox or PinTool.Cover;
        var fields = new StackPanel { Margin = new(16,12,20,14),Spacing = 12 };
        var dialog = new Window { Title = "编辑标注", Width = 402, SizeToContent = SizeToContent.Height,
            CanResize = false, CanMaximize = false, CanMinimize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Children = { ClassicTitleStrip("编辑标注"),fields } } };
        ClassicCaptureFields.Apply(dialog);

        void Row(string caption,Control input)
        {
            var row = new Grid { ColumnDefinitions = new("104,*"),Height = 36 };
            Place(row,new TextBlock { Text = caption,VerticalAlignment = VerticalAlignment.Center });
            Place(row,input,1);
            fields.Children.Add(row);
        }

        var values = new List<Func<bool>>();
        Func<decimal> Number(string title,string id,decimal value,decimal min,decimal max,bool fraction = false)
        {
            var culture = CultureInfo.CurrentCulture;
            string Format(decimal v) => v.ToString(fraction ? "0.00" : "0",culture);
            var input = new TextBox { Name = id, Text = Format(value), MaxLength = 10,
                BorderThickness = new(0), TextAlignment = TextAlignment.Center, Padding = new(1,0),
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(input,title);
            decimal next = value;
            bool Read()
            {
                // 1.0.1 displayed two decimals but retained the actual point
                // size (e.g. 16.603) when only the text or colour changed.
                if (fraction && input.Text==Format(next)) return true;
                if (!decimal.TryParse(input.Text?.Trim(),NumberStyles.AllowDecimalPoint,culture,out var n) ||
                    n < min || n > max || (!fraction && decimal.Truncate(n) != n) ||
                    fraction && decimal.Round(n,3) != n)
                {
                    input.Focus();
                    input.SelectAll();
                    return false;
                }
                next = n;
                return true;
            }
            values.Add(Read);
            void Step(int sign)
            {
                Read();
                input.Text = Format(next = Math.Clamp(next+sign,min,max));
            }
            var row = new Grid { ColumnDefinitions = new("30,*,30") };
            row.Bind(Grid.BackgroundProperty,row.GetResourceObservable("FlyPinField"));
            void Stepper(int sign)
            {
                var button = ClassicButton(sign < 0 ? "−" : "+",()=>Step(sign));
                button.Height = 36;
                button.VerticalContentAlignment = VerticalAlignment.Center;
                button.Padding = new(0);
                button.Focusable = false;
                AutomationProperties.SetName(button,title+(sign < 0 ? "，减少" : "，增加"));
                Place(row,button,sign < 0 ? 0 : 2);
            }
            Stepper(-1);
            Stepper(1);
            Place(row,input,1);
            input.AddHandler(InputElement.KeyDownEvent,(_,e) =>
            {
                if (e.KeyModifiers!=KeyModifiers.None || e.Key is not (Key.Up or Key.Down)) return;
                Step(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            },RoutingStrategies.Tunnel);
            Row(title,row);
            return () => next;
        }

        ComboBox Choice(string title,string id,string[] items,int selected)
        {
            var input = new ComboBox { Name = id,ItemsSource = items, SelectedIndex = selected,
                HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new(12) };
            input.Bind(ComboBox.BorderBrushProperty,input.GetResourceObservable("FlyPinEdge"));
            AutomationProperties.SetName(input,title);
            Row(title,input);
            return input;
        }

        var color = new TextBox { Name = "markColor", Text = $"#{mark.Color & 0xffffff:X6}", MaxLength = 7,
            VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new(10) };
        if (!mosaic) Row("颜色",AnnotationColor(color));
        var pixels = !fill && label == null
            ? Number(mosaic ? "块大小（像素）" : "线宽（像素）","markWidth",mark.Width,mosaic ? 2 : 1,128)
            : null;
        var size = label != null
            ? Number("字号（像素）","markSize",(decimal)label.EffectiveSize,8,text ? 128 : 96,text) : null;
        var opacity = mark.Tool == PinTool.Watermark
            ? Number("不透明度（%）","markOpacity",label!.Opacity,5,100) : null;
        var factor = mark.Tool == PinTool.Magnify
            ? Number("放大倍率","markFactor",mark.Factor,2,5) : null;
        var arrow = mark.Tool == PinTool.Arrow
            ? Choice("箭头样式","markArrow",["实心箭头","线形箭头","双向箭头"],mark.ArrowStyle) : null;
        var sequence = mark.Tool == PinTool.Number
            ? Choice("序号格式","markSequence",["1、2、3","A、B、C","a、b、c"],label!.Style) : null;
        var shape = mark.Tool == PinTool.Number
            ? Choice("序号外形","markShape",["实心圆","空心圆","圆角方形"],label!.Shape) : null;
        var message = new TextBox { Name = "markText",Text = label?.Text,MaxLength = 2048,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, CornerRadius = new(10), Padding = new(8,3) };
        if (text)
        {
            ConfigureEditor(message);
            ScrollViewer.SetVerticalScrollBarVisibility(message,ScrollBarVisibility.Visible);
            Row("文字",message);
        }
        var status = ClassicText("");
        status.Bind(TextBlock.ForegroundProperty,status.GetResourceObservable("FlyPinWarning"));
        status.IsVisible = false;
        fields.Children.Add(status);
        void Problem(string reason) { status.Text = reason; status.IsVisible = true; }
        void Apply()
        {
            if (!current() || model.Selected != index || model.Marks[index] != mark)
            {
                dialog.Close(false);
                return;
            }
            if (!TryAnnotationColor(color.Text,out uint rgb))
            {
                Problem("请输入六位十六进制颜色，例如 #D84A2F。");
                color.Focus();
                return;
            }
            if (!values.All(validate => validate()))
            {
                Problem("请检查所选数值，字号可保留三位小数。");
                return;
            }
            var next = mark with { Color = mosaic ? mark.Color : rgb, Width = (int)(pixels?.Invoke() ?? mark.Width),
                Factor = (int)(factor?.Invoke() ?? mark.Factor), ArrowStyle = arrow?.SelectedIndex ?? mark.ArrowStyle };
            if (label != null)
            {
                var updated = label.WithSize((float)size!()) with {
                    Text = text ? message.Text ?? "" : label.Text,
                    Opacity = (int)(opacity?.Invoke() ?? label.Opacity),
                    Style = sequence?.SelectedIndex ?? label.Style,
                    Shape = shape?.SelectedIndex ?? label.Shape };
                next = next with { Label = updated };
            }
            if (next == mark) { dialog.Close(false); return; }
            if (!model.Replace(next)) { Problem("请检查文字是否为空或超出标注范围。"); return; }
            dialog.Close(true);
        }
        var cancel = ClassicButton("取消",()=>dialog.Close(false));
        var apply = ClassicButton("应用",Apply,true);
        cancel.Name = "cancelMarkStyle";
        apply.Name = "applyMarkStyle";
        cancel.Width = apply.Width = 96;
        cancel.Height = apply.Height = 36;
        cancel.VerticalContentAlignment = apply.VerticalContentAlignment = VerticalAlignment.Center;
        cancel.IsCancel = apply.IsDefault = true;
        fields.Children.Add(new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel,apply } });
        return owner is SaveWindow window
            ? await window.ShowCapturableDialog<bool>(dialog,owner) : await dialog.ShowDialog<bool>(owner);
    }

    private static bool TryAnnotationColor(string? text,out uint rgb)
    {
        var input = text?.Trim().TrimStart('#');
        rgb = 0;
        if (input?.Length != 6 || !uint.TryParse(input,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out rgb))
            return false;
        rgb |= 0xff000000;
        return true;
    }

    private static Grid AnnotationColor(TextBox field)
    {
        var line = new Grid { ColumnDefinitions = new("*,44"),ColumnSpacing = 6 };
        var chip = new Border { Width = 24,Height = 18,CornerRadius = new(4) };
        var picker = new Button { Name = "chooseMarkColor",Content = chip,Padding = new(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = new(10) };
        AutomationProperties.SetName(picker,"选择颜色");
        var channels = new StackPanel { Width = 224,Spacing = 6 };
        var popup = new Flyout { Content = channels };
        picker.SetValue(FlyoutBase.AttachedFlyoutProperty,popup);
        var bars = new List<Slider>();
        bool syncing = false;
        foreach (string name in new[] { "红","绿","蓝" })
        {
            var bar = new Slider { Minimum = 0,Maximum = 255,TickFrequency = 1,IsSnapToTickEnabled = true };
            var row = new Grid { ColumnDefinitions = new("24,*,38") };
            var number = ClassicText("");
            AutomationProperties.SetName(bar,name);
            bars.Add(bar);
            Place(row,ClassicText(name));
            Place(row,bar,1);
            Place(row,number,2);
            channels.Children.Add(row);
            bar.ValueChanged += (_,_) =>
            {
                number.Text = ((int)bar.Value).ToString(CultureInfo.InvariantCulture);
                if (!syncing) field.Text = $"#{(int)bars[0].Value:X2}{(int)bars[1].Value:X2}{(int)bars[2].Value:X2}";
            };
            number.Text = "0";
        }
        void Sync()
        {
            if (!TryAnnotationColor(field.Text,out uint rgb)) return;
            chip.Background = new SolidColorBrush(Color.FromUInt32(rgb));
            syncing = true;
            for (int i=0;i<3;i++) bars[i].Value = (rgb >> (16-8*i)) & 255;
            syncing = false;
        }
        field.TextChanged += (_,_) => Sync();
        picker.Click += (_,_) => { Sync(); FlyoutBase.ShowAttachedFlyout(picker); };
        Sync();
        Place(line,field);
        Place(line,picker,1);
        return line;
    }
}
