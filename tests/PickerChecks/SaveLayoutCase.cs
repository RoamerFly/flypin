#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckSaveLayoutDetails(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null)
            throw new IOException("Requires a detached desktop and a fresh data directory");
        using var strip=new SKBitmap(97,6400,SKColorType.Bgra8888,SKAlphaType.Premul);
        strip.Erase(SKColors.DarkGreen);
        var page=new SaveWindow { pinExport=true, ShowInTaskbar=false };
        try
        {
            page.ConfigureImageSave();
            page.FitImageSave(new Size(536,500));
            page.LoadSelection(strip,null,[],null,null);
            page.Show();
            await page.pendingPreview;
            await Task.Delay(120);
            page.UpdateLayout();
            var viewport=(ScrollViewer)page.Content!;
            var manager=page.FocusManager!;
            bool Reachable(Control control)
            {
                var corner=control.TranslatePoint(default,page);
                return corner is Point p && control.IsEffectivelyVisible && control.Bounds.Height>0 &&
                    control.Bounds.Width>0 && p.X>=-1 && p.Y>=-1 &&
                    p.X+control.Bounds.Width<=page.ClientSize.Width+1 &&
                    p.Y+control.Bounds.Height<=page.ClientSize.Height+1;
            }
            async Task TabTo(Control expected,bool backwards=false)
            {
                var previous=manager.GetFocusedElement();
                bool moved=manager.TryMoveFocus(backwards ? NavigationDirection.Previous : NavigationDirection.Next,new());
                await Task.Delay(45);
                page.UpdateLayout();
                if (!moved || !expected.IsKeyboardFocusWithin || !Reachable(expected))
                    throw new IOException($"Tab from {previous} to {expected.Name ?? expected.ToString()} got "+
                        $"{manager.GetFocusedElement()}, offset {viewport.Offset}, pos {expected.TranslatePoint(default,page)}, "+
                        $"bounds {expected.Bounds}, client {page.ClientSize}");
            }
            Check(app.Windows.Contains(page) && page.Title=="保存图片" && !page.CanMinimize &&
                page.Save.IsDefault && page.CancelExport.IsCancel && page.Stem.IsKeyboardFocusWithin &&
                page.Stem.SelectedText==page.Stem.Text && !string.IsNullOrWhiteSpace(page.Stem.Text),
                "F03-02 save title, default and cancel, select complete stem");
            Check(page.ClientSize.Width<=521 && page.ClientSize.Height<=453 && viewport.Extent.Height<1100 &&
                viewport.ScrollBarMaximum.X<1 && viewport.ScrollBarMaximum.Y>0 && Reachable(page.Stem),
                $"F03-02 small work area, 6400px image contained: {page.ClientSize}, {viewport.Extent}, {viewport.Offset}");
            var buttons=((Grid)page.JpegQuality.Parent!).GetVisualDescendants().OfType<RepeatButton>()
                .Where(button=>button.Content is Avalonia.Controls.Shapes.Path).ToArray();
            var arrows=(Grid)buttons[0].Parent!;
            var original=page.JpegQuality.Value;
            foreach (var button in buttons)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (page.JpegQuality.Value!=original) throw new IOException("Disabled quality changed");
            }
            Check(buttons.Length==2 && buttons.All(b=>!b.IsEffectivelyEnabled && !b.IsTabStop) &&
                arrows.Opacity<.5 && page.JpegQuality.Opacity>arrows.Opacity,
                "F03-02 PNG disabled arrows muted, not focusable, no value change");
            await TabTo(page.Format);
            await TabTo(page.PixelsWide);
            await TabTo(page.PixelsHigh);
            await TabTo(page.Units);
            await TabTo(page.Locked);
            await TabTo(page.Save);
            await TabTo(page.CancelExport);
            Check(viewport.Offset.Y>0,"F03-02 tab skips disabled quality and reveals cancel");
            await TabTo(page.Save,true);
            page.Format.SelectedIndex=1;
            await page.pendingPreview;
            await Task.Delay(70);
            Check(buttons.All(b=>b.IsEffectivelyEnabled) && arrows.Opacity==1 && page.JpegQuality.Opacity==1,
                "F03-02 JPEG quality and arrows regain contrast");
            page.Locked.Focus();
            await TabTo(page.JpegQuality);
            await TabTo(page.Save);
            await TabTo(page.CancelExport);
            var tools=((StackPanel)page.Crop.Parent!).Children.OfType<Button>().ToArray();
            foreach(var tool in tools) await TabTo(tool);
            await TabTo(page.Folder);
            Check(tools.Length==5 && Reachable(page.Crop),"F03-02 tool row reachable after tab wraps");
            page.FitImageSave(new Size(940,530));
            await Task.Delay(140);
            page.UpdateLayout();
            page.CancelExport.Focus();
            await Task.Delay(65);
            Check(page.ClientSize.Height<=483 && Reachable(page.CancelExport) && Reachable(page.Save) &&
                viewport.Extent.Height<700 && page.PreviewArea.Bounds.Width>400,
                $"F03-02 short landscape work area returns to two columns {page.ClientSize}, {viewport.Extent}");
            page.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!page.IsVisible && page.exportedPath==null,"F03-02 keyboard-reachable cancel dismisses long-image form");
        }
        finally { if (!page.closed) page.Close(); }
    }
}
#endif
