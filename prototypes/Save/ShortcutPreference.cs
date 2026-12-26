using Avalonia.Controls;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private GlobalShortcut? shortcut;
    private static string ShortcutPath => Path.Combine(Portable.Data, "global-f1");

    // Only the instance serving activation requests owns the desktop shortcut.
    // Secondary image editors still handle F1 locally when the key isn't grabbed.
    internal void SetupShortcut(bool owner)
    {
        GlobalF1.IsVisible = owner && !DesktopCapture.UsesPortal;
        if (!GlobalF1.IsVisible) return;
        try
        {
            using var stream = File.OpenRead(ShortcutPath);
            int value = stream.ReadByte();
            if (value is not ('0' or '1') || stream.ReadByte() != -1)
                throw new InvalidDataException("全局 F1 设置已损坏，本次未启用。");
            if (value == '1')
            {
                GlobalF1.IsChecked = true;
                try { RegisterF1(); }
                catch (Exception error)
                {
                    GlobalF1.Content = "全局 F1 · 冲突";
                    ToolTip.SetTip(GlobalF1, "已保留设置。释放快捷键后，取消勾选再重新启用。");
                    Report(error.Message);
                }
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) { Report("未能读取全局 F1 设置。" + error.Message); }
        GlobalF1.IsCheckedChanged += ChangeShortcut;
    }

    private void RegisterF1()
    {
        GlobalShortcut? registration = null;
        registration = GlobalShortcut.Register(this, () => {
            if (registration != null && shortcut == registration) ActivateEditor(true);
        });
        shortcut = registration;
    }

    private void ChangeShortcut(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        GlobalF1.Content = "全局 F1";
        ToolTip.SetTip(GlobalF1, null);
        if (GlobalF1.IsChecked == true)
        {
            try { RegisterF1(); }
            catch (Exception error)
            {
                GlobalF1.IsCheckedChanged -= ChangeShortcut;
                try { GlobalF1.IsChecked = false; }
                finally { GlobalF1.IsCheckedChanged += ChangeShortcut; }
                Report(error.Message);
                return;
            }
        }
        else
        {
            shortcut?.Dispose();
            shortcut = null;
        }

        try
        {
            Directory.CreateDirectory(Portable.Data);
            string temp = ShortcutPath + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, shortcut != null ? "1" : "0");
                File.Move(temp, ShortcutPath, true);
            }
            finally { File.Delete(temp); }
            Report("");
        }
        catch (Exception error)
        {
            Report("全局 F1 已在本次生效，无法保存到下次启动。" + error.Message);
        }
    }
}
