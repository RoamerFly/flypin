using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static async Task CheckToolbarStyle(IClassicDesktopStyleApplicationLifetime app)
    {
        var path=Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE");
        using Bitmap sample = !string.IsNullOrEmpty(path) ? new Bitmap(path) : new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        var themes=Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_STYLE") switch
        {
            "reference" => new[]{false}, "night" => new[]{true}, "day" => new[]{false}, null or "both" => new[]{false,true},
            _ => throw new ArgumentException("Bad toolbar theme filter")
        };
        foreach (var dark in themes)
        {
            var p = new RegionPicker(sample,_=>throw new IOException("unexpected output")) {
                Focusable=true, picked=_=>{}, regionAction=_=>{}, primary=RegionAction.Copy,
                recalled=new PixelRect(61,100,873,295)
            };
            var window = new Window { RequestedThemeVariant=dark ? ThemeVariant.Dark : ThemeVariant.Light,
                Content=p.Surface(),Width=1024,Height=544,WindowDecorations=WindowDecorations.None };
            window.Show();
            try
            {
                p.UpdateActionBar();
                if (Environment.GetEnvironmentVariable("FLYPIN_TOOLBAR_STYLE")=="reference")
                {
                    await Snap(window,"toolbar-original-position");
                    Check(p.toolButtons.Values.All(b=>b.IsVisible) && !p.inkMode,
                        "F01-21 default neutral reference for ink outline comparison");
                    continue;
                }
                p.UseTool(PinTool.Arrow);
                await Snap(window,"toolbar-selected-"+(dark?"night":"day"));
                var strip = (SelectionButtons)((Border)p.Child!).Child!;
                var dividers = strip.Children.OfType<Border>().ToArray();
                bool ColorIs(IBrush? brush,string hex) => brush is ISolidColorBrush s && s.Color==Color.Parse(hex);
                Check(p.Dark==dark && ColorIs(((Border)p.Child!).Background,dark?"#071D20":"#F3F8F6") &&
                      dividers.Length==2 &&
                      dividers.Zip(new[]{p.toolButtons[RegionAction.Edit],p.moreButton!}).All(pair=>
                          ColorIs(pair.First.Background,dark?"#39635F":"#9AB9AE") &&
                          pair.First.Bounds==new Rect(pair.Second.Bounds.X-5,pair.Second.Bounds.Y+9,1,16)),
                      "F01-21 dividers before workbench and more track the icons in "+window.ActualThemeVariant);
                string mod = OperatingSystem.IsMacOS()?"Cmd":"Ctrl";
                string[] hints = ["矩形（再次点击可调整选区）","箭头（再次点击可调整选区）","画笔（再次点击可调整选区）",
                    "橡皮擦（再次点击可调整选区）","标注工具",$"撤销标注（{mod}+Z）","送到工作台","长截图（L）","录屏（G）",
                    $"贴图（{mod}+T）",$"保存（{mod}+S）","翻译","识字（Shift+C）","问答","刷新（F5）",$"复制（{mod}+C）","取消（Esc）","更多"];
                Check(strip.Children.OfType<Button>().Select(AutomationProperties.GetHelpText).SequenceEqual(hints),
                    "F01-21 every regular button and More has the original hint");
                int glyphs=0;
                foreach (var button in strip.Children.OfType<Button>())
                {
                    bool active = button.Tag is RegionAction.Ask or RegionAction.Arrow;
                    bool disabled = button.Tag is RegionAction.Undo or RegionAction.Refresh;
                    var icon=(Avalonia.Controls.Shapes.Path)button.Content!;
                    string color = active ? dark?"#7CEEC0":"#14684F" : disabled ? dark?"#9DB9B2":"#506B62" : dark?"#EFFAF2":"#152F2A";
                    var presenter=button.GetVisualDescendants().OfType<ContentPresenter>().Single();
                    var fill=((Grid)presenter.GetVisualParent()!).Children.OfType<Border>().Single();
                    Check(button.IsEnabled!=disabled && ColorIs(icon.Stroke,color) &&
                        icon.Data!.Bounds.Width>0 && (button.Tag==null || icon.Data.Bounds.Height>0) && icon.Bounds.Size==new Size(22,22) &&
                        fill.CornerRadius==new CornerRadius(9) && fill.Bounds==new Rect(1.5,1.5,31,30) &&
                        (button.IsPointerOver || ColorIs(fill.Background,active ? dark?"#275951":"#D0E0DB" : "#00FFFFFF")),
                        "F01-21 icon, inset, active and disabled states "+(button.Tag??"more")+" "+fill.Bounds+" "+fill.Background+" "+icon.Stroke);
                    ++glyphs;
                }
                p.UseTool(PinTool.Arrow);
                Check(glyphs==18 && p.toolButtons[RegionAction.Arrow].Background==Brushes.Transparent &&
                      p.toolButtons[RegionAction.Ask].Background!=Brushes.Transparent,
                      "F01-21 second click restores adjustment and retains the primary question color");
            }
            finally { window.Close(); }
        }
    }
}
