namespace FlyPin.Core;

// Only the program path is supplied by the installation. The file argument is
// always provided separately by the system file manager.
public static class FileAction
{
    public const string WindowsKey = @"Software\Classes\SystemFileAssociations\image\shell\FlyPin.OpenImage";
    public const string WindowsLabel = "用 FlyPin 置顶图片";
    public const string PreviousWindowsLabel = "使用 FlyPin 打开图片";
    public const string DesktopName = "app.flypin.desktop.open-image.desktop";
    public const string DocumentsName = "app.flypin.desktop.open-document.desktop";

    public static string Windows(string path, bool pin = false)
    {
        // A %1 inside the executable path would also be expanded by Explorer.
        if (string.IsNullOrEmpty(path) || path.Length < 4 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            path.Any(char.IsControl) || path.Contains('"') || path.Contains('%'))
            throw new IOException("请使用不含百分号的本地 FlyPin 程序路径。");
        return "\"" + path + "\"" + (pin ? " --pin-file" : "") + " \"%1\"";
    }

    private static string LinuxEntry(string path, string title, string options)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.Contains('=') || path.Any(char.IsControl))
            throw new IOException("当前程序路径不适用于文件管理器，请使用固定的完整路径。");
        // Apply Exec quoting first, then escape backslashes for the key-file
        // parser. A literal percent must survive desktop field expansion.
        var quoted = path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")
            .Replace("`", "\\`").Replace("%", "%%").Replace("\\", "\\\\");
        return "[Desktop Entry]\nType=Application\nName=FlyPin" + title +
            "\nNoDisplay=true\nTerminal=false\nExec=\"" + quoted + "\"" + options + "\n";
    }

    public static string LinuxDocuments(string path) =>
        LinuxEntry(path, "", " %F") + "MimeType=application/x-flypin;video/mp4;video/webm;\n";

    public static string Linux(string path, bool legacy = false, bool pin = false) =>
        LinuxEntry(path, pin ? " · 置顶图片" : "", (pin ? " --pin-file" : "") + (legacy ? " %f" : " %F")) +
            "MimeType=image/png;image/jpeg;image/webp;image/bmp;image/gif;image/tiff;" +
            (legacy ? "" : "image/vnd.microsoft.icon;image/x-icon;") + "\n";
}
