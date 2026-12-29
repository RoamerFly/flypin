using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private MenuItem? layerOutput;
    private Control? textCard;

    private List<Control> PinMenuEntries(List<MenuItem> commands, MenuItem more)
    {
        // 1.0.1 groups recognition, image output, editing and window commands.
        // Text and file cards have their own leading copy/file command.
        var entries = new List<Control>();
        foreach (var command in commands)
        {
            if (command==stopLive || command==effectsMenu && (original!=null || paths!=null))
                entries.Add(new Separator());
            entries.Add(command);
            if (command==more || command==solo) entries.Add(new Separator());
        }
        return entries;
    }

    private void RefreshPinMenu()
    {
        PopulateGroups();
        groupsItem.IsVisible = SessionOwner != null;
        topItem.IsChecked = Topmost;
        shadowItem.IsChecked = shadowEnabled;
        lockItem.IsChecked = locked;
        pass.ToggleType = MenuItemToggleType.CheckBox;
        pass.IsChecked = !IsHitTestVisible;
        if (cropMenu != null) cropMenu.IsEnabled = !IsLive && paths==null;
        if (effectsMenu != null) effectsMenu.IsEnabled = !IsLive && paths==null;
        if (layerOutput != null) layerOutput.IsEnabled = !IsLive && animation==null;
        if (editInk==null || hideInk==null) return;
        editInk.IsVisible = hideInk.IsVisible = !IsLive && animation==null && IsHitTestVisible;
        editInk.Header = "标注";
        hideInk.Header = "隐藏标注";
        editInk.ToggleType = hideInk.ToggleType = MenuItemToggleType.CheckBox;
        editInk.IsChecked = Editing;
        hideInk.IsChecked = inkHidden;
        hideInk.IsEnabled = marks.Length>0;
    }

    // Keep text selectable as its original payload. Rasterize the untransformed
    // card only when an image operation needs it, including a restored crop.
    private bool EnsureCardPixels()
    {
        if (bitmap!=null) return true;
        if (textCard==null) return false;
        try
        {
            DesktopCapture.CheckImageSize(textSize.Width,textSize.Height);
            if (textCard.Bounds.Width<=0 || textCard.Bounds.Height<=0)
            {
                var size = new Size(textSize.Width,textSize.Height);
                textCard.Measure(size);
                textCard.Arrange(new Rect(size));
            }
            using var view = new RenderTargetBitmap(textSize,new Vector(
                96*textSize.Width/textCard.Bounds.Width,96*textSize.Height/textCard.Bounds.Height));
            view.Render(textCard);
            using var input = new MemoryStream(EncodePinPng(view));
            bitmap = new Bitmap(input);
            return true;
        }
        catch (Exception error)
        {
            report("无法处理文字贴图。" + error.Message);
            return false;
        }
    }
}
