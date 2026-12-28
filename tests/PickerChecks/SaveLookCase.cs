using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // This isolates the post-0.0.31 visual changes. Render scale is not a
    // substitute for moving the window between two physical desktop monitors.
    internal async Task CheckSaveLook()
    {
        if (Portable.Data!=Path.Combine(Root,"env","data") || IsVisible || tray!=null)
            throw new IOException("Detached test profile required");
        using var input=new SKBitmap(465,471);
        input.Erase(SKColors.White);
        var editor=new SaveWindow { pinExport=true,ShowInTaskbar=false };
        try
        {
            editor.ConfigureImageSave();
            editor.LoadSelection(input,null,[],null,null);
            editor.Show();
            await editor.pendingPreview;
            var toggle=editor.Locked;
            var mark=toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
            var square=(Border)mark.Parent!;
            var stepper=(Grid)editor.PixelsWide.Parent!;
            var frame=stepper.Children.OfType<Border>().Single();
            bool Visible(Control control)=>control.IsEffectivelyVisible && control.Bounds.Width>0 && control.Bounds.Height>0;
            // An edge can round to an adjacent device pixel at fractional DPI.
            editor.UpdateLayout();
            bool Match(double actual,double expected) => Math.Abs(actual-expected)*editor.RenderScaling<=.51;
            Check(square.Width==13 && square.Height==13 && stepper.Height==23 &&
                Match(square.Bounds.Width,13) && Match(square.Bounds.Height,13) && mark.IsVisible &&
                Match(stepper.Bounds.Height,23) && frame.Bounds==new Rect(stepper.Bounds.Size) && !frame.IsHitTestVisible,
                $"F03-02 mark {square.Bounds}, stepper {stepper.Bounds}, outline {frame.Bounds} at {editor.RenderScaling}x");
            void Press()
            {
                toggle.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Space });
                toggle.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyUpEvent,Key=Key.Space });
            }
            toggle.Focus();
            Press();
            await Task.Delay(50);
            Check(toggle.IsKeyboardFocusWithin && toggle.IsChecked==false && !mark.IsVisible,
                "F03-02 Space clears lock and visual mark");
            Press();
            await Task.Delay(50);
            Check(toggle.IsChecked==true && mark.IsVisible,"F03-02 second Space restores visible lock");
            foreach (var theme in new[]{ThemeVariant.Light,ThemeVariant.Dark})
            {
                editor.RequestedThemeVariant=theme;
                editor.PixelsWide.Focus();
                await Task.Delay(90);
                editor.UpdateLayout();
                var active=frame.BorderBrush;
                editor.Stem.Focus();
                editor.Stem.SelectAll();
                await Task.Delay(80);
                Check(editor.ActualThemeVariant==theme && !Equals(active,frame.BorderBrush) &&
                    Visible(square) && Visible(editor.Stem) && editor.Stem.SelectionForegroundBrush is ISolidColorBrush fg &&
                    fg.Color==Colors.White && editor.Stem.SelectionBrush is ISolidColorBrush bg && bg.Color!=fg.Color,
                    "F03-02 "+theme+" field outline and filename selection contrast");
                var size=editor.ClientSize;
                double scale=theme==ThemeVariant.Light?1.5:2;
                var pixels=new PixelSize((int)Math.Ceiling(size.Width*scale),(int)Math.Ceiling(size.Height*scale));
                using var surface=new RenderTargetBitmap(pixels,new Vector(96*scale,96*scale));
                surface.Render(editor);
                string path=Path.Combine(Root,theme==ThemeVariant.Light?"light-150.png":"dark-200.png");
                surface.Save(path,new PngBitmapEncoderOptions());
                using var decoded=SKBitmap.Decode(path);
                var at=square.TranslatePoint(default,editor)!.Value;
                int blue=0;
                for(int y=0;y<13*scale;y++)
                for(int x=0;x<13*scale;x++)
                {
                    var p=decoded.GetPixel((int)(at.X*scale)+x,(int)(at.Y*scale)+y);
                    if(p.Blue>150 && p.Red<70 && p.Green<170) blue++;
                }
                Check(blue>75*scale*scale,$"F03-02 {theme} {pixels} lock visible at {scale}x with {blue} blue pixels");
            }
        }
        finally { if(!editor.closed) editor.Close(); }
    }
}
