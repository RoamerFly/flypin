namespace FlyPin.Core;

// Only the program path is supplied by the installation. The file argument is
// always provided separately by the system file manager.
public static class FileAction
{
    public const string WindowsKey = @"Software\Classes\SystemFileAssociations\image\shell\FlyPin.OpenImage";
    public const string WindowsLabel = "使用 FlyPin 打开图片";
    public const string DesktopName = "app.flypin.desktop.open-image.desktop";

    public static string Windows(string path)
    {
        // A %1 inside the executable path would also be expanded by Explorer.
        if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            path.Any(char.IsControl) || path.Contains('"') || path.Contains('%'))
            throw new IOException("请使用不含百分号的本地 FlyPin 程序路径。");
        return "\"" + path + "\" \"%1\"";
    }

    public static string Linux(string path, bool legacy = false)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.Contains('=') || path.Any(char.IsControl))
            throw new IOException("当前程序路径不适用于文件管理器，请使用固定的完整路径。");
        // Apply Exec quoting first, then escape backslashes for the key-file
        // parser. A literal percent must survive desktop field expansion.
        var quoted = path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")
            .Replace("`", "\\`").Replace("%", "%%").Replace("\\", "\\\\");
        return "[Desktop Entry]\nType=Application\nName=FlyPin\nNoDisplay=true\nTerminal=false\n" +
            "Exec=\"" + quoted + (legacy ? "\" %f\n" : "\" %F\n") +
            "MimeType=image/png;image/jpeg;image/webp;image/bmp;image/gif;image/tiff;" +
            (legacy ? "" : "image/vnd.microsoft.icon;image/x-icon;") + "\n";
    }
}
