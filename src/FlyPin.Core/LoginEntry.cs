using System.Xml.Linq;

namespace FlyPin.Core;

// The desktop adapter resolves the installation path. No registration format
// uses a command shell, and no caller-supplied switches are interpolated.
public static class LoginEntry
{
    public const string Label = "app.flypin.desktop.login";

    private static void Check(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
            throw new IOException("无法使用此路径设置登录启动。");
    }

    public static string Windows(string path, bool managed)
    {
        Check(path);
        string value = "\"" + path + "\"" + (managed ? " --launch" : "");
        if (path.Contains('"') || value.Length > 260)
            throw new IOException("程序路径不适用于 Windows 登录启动，请使用较短的安装路径。");
        return value;
    }

    public static string Linux(string path, bool managed)
    {
        Check(path);
        if (!path.StartsWith('/') || path.Contains('='))
            throw new IOException("程序路径不适用于桌面启动项。");
        // Exec quoting is applied after desktop-entry string unescaping.
        var quoted = path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")
            .Replace("`", "\\`").Replace("%", "%%").Replace("\\", "\\\\");
        return "[Desktop Entry]\nType=Application\nName=FlyPin\nTerminal=false\nExec=\"" +
            quoted + "\"" + (managed ? " --launch" : "") + "\n";
    }

    public static string Mac(string path, bool managed)
    {
        Check(path);
        if (!path.StartsWith('/')) throw new IOException("登录启动需要完整路径。");
        string[] args = managed ? [path, "--launch"] :
            path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? ["/usr/bin/open", path] : [path];
        var plist = new XElement("plist", new XAttribute("version", "1.0"),
            new XElement("dict",
                new XElement("key", "Label"), new XElement("string", Label),
                new XElement("key", "ProgramArguments"),
                new XElement("array", args.Select(arg => new XElement("string", arg))),
                new XElement("key", "RunAtLoad"), new XElement("true"),
                new XElement("key", "LimitLoadToSessionType"), new XElement("string", "Aqua")));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + plist.ToString(SaveOptions.DisableFormatting) + "\n";
    }
}
