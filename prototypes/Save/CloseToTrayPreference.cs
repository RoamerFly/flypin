using FlyPin.Core;

namespace FlyPin.Desktop;

internal static class CloseToTrayPreference
{
    private static readonly SwitchPreference Setting = new(ProfilePreferences.CloseToTrayFile,
        "CloseToTray", "关闭主窗口时的托盘", true);

    internal static bool Read(string data) => Setting.Read(data);
    internal static void Write(string data, bool enabled) => Setting.Write(data, enabled);
}

// A one-byte desktop override takes precedence over its portable XML field.
internal sealed class SwitchPreference(string fileName, string field, string label, bool fallback)
{
    private string Location(string data, string name)
    {
        var file = new FileInfo(Path.Combine(data, name));
        if (file.LinkTarget != null || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            Directory.Exists(file.FullName))
            throw new IOException(label + "设置不能是链接或目录。");
        return file.FullName;
    }

    internal bool Read(string data)
    {
        try
        {
            using var input = File.Open(Location(data, fileName),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            int value = input.ReadByte();
            if (value is not ('0' or '1') || input.ReadByte() != -1)
                throw new InvalidDataException(label + "设置无效。");
            return value == '1';
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        // Only a missing override inherits the Windows profile or its first-run default.
        Location(data, "settings.xml");
        return LegacyPreferences.Load(data).Value(field)?.Trim() switch
        {
            null => fallback,
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new InvalidDataException("旧版" + label + "设置无效。")
        };
    }

    internal void Write(string data, bool enabled)
    {
        Directory.CreateDirectory(data);
        var path = Location(data, fileName);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                output.WriteByte(enabled ? (byte)'1' : (byte)'0');
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
