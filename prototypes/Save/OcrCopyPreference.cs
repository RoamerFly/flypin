using Avalonia.Controls;
using Avalonia.Media;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class OcrCopyPreference
{
    private const string FileName = ProfilePreferences.OcrCopyFile;

    private static string Location(string data, string name)
    {
        var file = new FileInfo(Path.Combine(data, name));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName)) throw new IOException("识字复制设置不能是链接或目录。");
        return file.FullName;
    }

    internal static bool Read(string data)
    {
        try
        {
            using var input = File.Open(Location(data, FileName), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            int value = input.ReadByte();
            if ((value != '0' && value != '1') || input.ReadByte() != -1)
                throw new InvalidDataException("识字复制设置无法识别。");
            return value == '1';
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        // Never fall back to a legacy opt-in when a desktop override is corrupt.
        Location(data, "settings.xml");
        return LegacyPreferences.Load(data).Value("OcrDirectCopy")?.Trim() switch
        {
            null or "0" or "false" => false,
            "1" or "true" => true,
            _ => throw new InvalidDataException("旧版识字复制设置无法识别。")
        };
    }

    internal static void Write(string data, bool enabled)
    {
        Directory.CreateDirectory(data);
        string path = Location(data, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.WriteByte(enabled ? (byte)'1' : (byte)'0');
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public partial class SaveWindow
{
    private Control OcrCopySwitch(TextBlock status)
    {
        var check = new CheckBox { Content = "选区识字后直接复制全文" };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var retry = new Button { IsVisible = false };
        bool current = false, pending = false;

        void Display()
        {
            check.IsChecked = current;
            hint.Text = current
                ? "识字成功后会替换剪贴板内容。取消勾选即可恢复校对窗口。"
                : "识字后先打开校对窗口，确认文字后再复制。";
            retry.IsVisible = false;
        }
        void Failed(string message, bool target)
        {
            pending = target;
            check.IsChecked = current;
            hint.Text = message;
            retry.Content = target ? "重新保存为开启" : "重新保存为关闭";
            retry.IsVisible = true;
        }
        void Save(bool enabled)
        {
            status.Text = "";
            try
            {
                OcrCopyPreference.Write(Portable.Data, enabled);
                current = enabled;
                Display();
                status.Text = enabled ? "已开启识字后直接复制" : "已关闭识字后直接复制";
            }
            catch (Exception error) { Failed("未能保存识字复制设置。" + error.Message, enabled); }
        }

        try
        {
            current = OcrCopyPreference.Read(Portable.Data);
            Display();
        }
        catch (Exception error) { Failed("无法读取设置，已暂停直接复制。" + error.Message, false); }
        check.Click += (_, _) => Save(check.IsChecked == true);
        retry.Click += (_, _) => Save(pending);
        return new StackPanel { Spacing = 6, Children = { check, hint, retry } };
    }
}
