using FlyPin.Core;

internal static class FileActionChecks
{
    internal static void Run()
    {
        const string exe = @"D:\中文 & 图像\FlyPin.exe";
        if (FileAction.Windows(exe) != "\"" + exe + "\" \"%1\"" ||
            !FileAction.WindowsKey.EndsWith(@"\image\shell\FlyPin.OpenImage", StringComparison.Ordinal))
            throw new InvalidOperationException("Explorer single-file argument changed");
        if (FileAction.Windows(exe, pin: true) != "\"" + exe + "\" --pin-file \"%1\"" ||
            !FileAction.Linux("/home/中文 100%/FlyPin", pin: true).Contains("Exec=\"/home/中文 100%%/FlyPin\" --pin-file %F\n"))
            throw new InvalidOperationException("File manager pin action must pass --pin-file separately");
        var entry = FileAction.Linux("/home/下载 100%/$pin/FlyPin.AppImage");
        string[] fields = entry.Split('\n');
        if (fields.Single(s => s.StartsWith("Exec=")) != "Exec=\"/home/下载 100%%/\\\\$pin/FlyPin.AppImage\" %F" ||
            !fields.Contains("NoDisplay=true") || !fields.Contains("Terminal=false") ||
            !fields.Single(s => s.StartsWith("MimeType=")).Contains("image/vnd.microsoft.icon;") ||
            !FileAction.Linux("/opt/owner/FlyPin.Save", legacy: true).EndsWith(
                "Exec=\"/opt/owner/FlyPin.Save\" %f\nMimeType=image/png;image/jpeg;image/webp;image/bmp;image/gif;image/tiff;\n"))
            throw new InvalidOperationException("Open With entry or quoting changed");
        Reject(() => FileAction.Windows("FlyPin.exe"));
        Reject(() => FileAction.Windows(@"C:\%1\FlyPin.exe"));
        Reject(() => FileAction.Windows("D:\\bin\\a\" --arg FlyPin.exe"));
        Reject(() => FileAction.Linux("FlyPin.Save"));
        Reject(() => FileAction.Linux("/opt/app\nExec=other"));
        Reject(() => FileAction.Linux("/opt/apps\rBad"));
    }

    private static void Reject(Func<string> render)
    {
        try { render(); }
        catch (IOException) { return; }
        throw new InvalidOperationException("Invalid file-manager path accepted");
    }
}
