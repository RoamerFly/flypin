using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private PinTransform effects;
    private Bitmap? adjusted;
    private MenuItem? effectsMenu;
    private static readonly string[] EffectLabels =
        ["重置处理","向右旋转","向左旋转","水平翻转","垂直翻转","黑白","反色","提高亮度","降低亮度"];

    private void AddEffects(List<MenuItem> menu)
    {
        effectsMenu = new MenuItem { Header = "图像处理" };
        foreach (int index in new[] {1,2,3,4,5,6,7,8,0})
        {
            var item = new MenuItem { Header = EffectLabels[index], InputGesture = new KeyGesture(Key.D0+index) };
            if (index is 5 or 6) item.ToggleType = MenuItemToggleType.CheckBox;
            item.Click += (_,_) => ChangeEffect(index);
            effectsMenu.Items.Add(item);
        }
        menu.Add(effectsMenu);
    }

    private bool EffectKey(KeyEventArgs e)
    {
        if (paths != null || e.KeyModifiers != KeyModifiers.None) return false;
        int index = e.Key switch
        {
            >= Key.D0 and <= Key.D8 => e.Key-Key.D0,
            >= Key.NumPad0 and <= Key.NumPad8 => e.Key-Key.NumPad0,
            _ => -1
        };
        if (index<0) return false;
        ChangeEffect(index);
        return true;
    }

    private void ShowAdjusted(Bitmap? result, Bitmap source)
    {
        var previous = adjusted;
        picture!.Source = result ?? source;
        if (textCard != null)
        {
            textCard.IsVisible = result == null;
            picture.IsVisible = result != null;
        }
        adjusted = result;
        previous?.Dispose();
    }

    private void SetEffects(PinTransform next)
    {
        if (next==effects || bitmap==null) return;
        ShowAdjusted(next.Render(bitmap,inkHidden ? null : marks),bitmap);
        effects = next;
        // The selected mark and unfinished nodes use source coordinates.
        // Mirroring or rotating a square need not trigger another layout.
        if (Editing) preview?.InvalidateVisual();
        UpdateCropMenu();
        ((MenuItem)effectsMenu!.Items[4]!).IsChecked = next.Gray;
        ((MenuItem)effectsMenu.Items[5]!).IsChecked = next.Inverse;
    }

    private void ChangeEffect(int index)
    {
        if (IsLive || !EnsureCardPixels()) return;
        try
        {
            var size = SnapshotSize;
            SetEffects(effects.Apply(index,bitmap!.PixelSize));
            // Reset the image and opacity, not the middle-button return point.
            // As in 1.0.1, only a new zoom/opacity gesture ends that round trip.
            if (index == 0) ChangeOpacity(defaultOpacity);
            if (size != SnapshotSize) ResizeTo(zoom);
            SaveLayout();
        }
        catch (Exception error) { report("图像处理失败。" + error.Message); }
    }
}
