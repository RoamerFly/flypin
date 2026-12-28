using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private int fontSize=Math.Clamp((int)Math.Round(DesktopTheme.TextPixels),8,128), badgeSize=14, numberStyle, numberShape, watermarkOpacity=45;

    private PinLabel NewLabel(string text,int orientation) =>
        new(text,StyleTarget==PinTool.Number ? badgeSize : fontSize,orientation,numberStyle,numberShape,watermarkOpacity);

    private void LoadStyle(PinLabel label)
    {
        if (StyleTarget==PinTool.Number)
        {
            badgeSize=label.Size;
            numberStyle=label.Style;
            numberShape=label.Shape;
        }
        else
        {
            fontSize=label.Size;
            if (StyleTarget==PinTool.Watermark) watermarkOpacity=label.Opacity;
        }
    }

    private void PlaceLabel(MarkPoint anchor)
    {
        var label=NewLabel("1",effects.Rotation+(effects.Mirror ? 4 : 0));
        var mark=new PinMark(tool,inkColor,thickness,[anchor,anchor]) { Label=label };
        if (tool==PinTool.Number) CommitInk([..marks,mark]);
        else EditLabel(mark,-1);
    }

    private async void EditLabel(PinMark mark,int index)
    {
        var before=marks;
        try
        {
            var dialog=new Window {
                Title=mark.Tool==PinTool.Watermark ? "编辑水印" : "编辑文字",
                Width=410, Height=220, MinWidth=300, MinHeight=190, Topmost=true,
                WindowStartupLocation=WindowStartupLocation.CenterOwner
            };
            var input=new TextBox { AcceptsReturn=true,MaxLength=2048, TextWrapping=TextWrapping.NoWrap,
                Text=index<0 ? "" : mark.Label!.Text, FontSize=17 };
            var ok=new Button { Content="确定", IsEnabled=index>=0 };
            var cancel=new Button { Content="取消" };
            input.TextChanged+=(_,_)=>ok.IsEnabled=!string.IsNullOrWhiteSpace(input.Text);
            ok.Click+=(_,_)=>dialog.Close(input.Text);
            cancel.Click+=(_,_)=>dialog.Close();
            dialog.AddHandler(KeyDownEvent,(_,e)=>{
                if (e.Key==Key.Escape) { e.Handled=true; dialog.Close(); }
                else if (e.Key==Key.Enter && (e.KeyModifiers & (KeyModifiers.Control|KeyModifiers.Meta))!=0 && ok.IsEnabled)
                    { e.Handled=true; dialog.Close(input.Text); }
            },Avalonia.Interactivity.RoutingStrategies.Tunnel);
            var actions=new StackPanel { Orientation=Orientation.Horizontal,Spacing=10,
                HorizontalAlignment=HorizontalAlignment.Right,Children={
                    new TextBlock { Text="Ctrl + Enter 确定",VerticalAlignment=VerticalAlignment.Center },cancel,ok } };
            var layout=new Grid { RowDefinitions=new RowDefinitions("*,Auto"),Margin=new Thickness(15),RowSpacing=12 };
            Grid.SetRow(actions,1);
            layout.Children.Add(input);
            layout.Children.Add(actions);
            dialog.Content=layout;
            dialog.Opened+=(_,_)=>{ input.Focus(); input.SelectAll(); };
            if (!editingForSave) palette!.IsOpen=false;
            var host = editingForSave ? Owner as SaveWindow : SessionOwner;
            string? text = host != null ? await host.ShowCapturableDialog<string?>(dialog, this) : await dialog.ShowDialog<string?>(this);
            if (!IsVisible || marks!=before) return;
            if (!editingForSave) palette!.IsOpen=true;
            Activate();
            Focus();
            if (string.IsNullOrWhiteSpace(text)) return;
            var changed=mark with { Label=mark.Label! with { Text=text } };
            if (index<0) CommitInk([..marks,changed]);
            else
            {
                var next=marks.ToArray();
                next[index]=changed;
                CommitInk(next);
            }
        }
        catch (Exception error)
        {
            if (IsVisible)
            {
                if (!editingForSave) palette!.IsOpen=true;
                ReportInk("文字标注失败。" + error.Message);
            }
        }
    }
}
