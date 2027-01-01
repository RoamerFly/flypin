using System.Xml.Linq;
using FlyPin.Core;

internal static class LoginChecks
{
    internal static void Run()
    {
        const string exe = @"D:\工具 目录\FlyPin.Save.exe";
        if (LoginEntry.Windows(exe, false) != "\"" + exe + "\"" ||
            LoginEntry.Windows(exe, true) != "\"" + exe + "\" --launch")
            throw new InvalidDataException("Windows FlyPin launcher quoting");

        var linux = LoginEntry.Linux("/home/下载 A/100%$x/FlyPin.AppImage", false);
        if (!linux.EndsWith("Exec=\"/home/下载 A/100%%\\\\$x/FlyPin.AppImage\"\n", StringComparison.Ordinal) ||
            !LoginEntry.Linux("/home/FlyPin.Host", true).EndsWith("Exec=\"/home/FlyPin.Host\" --launch\n", StringComparison.Ordinal))
            throw new InvalidDataException("Linux Exec escaping");

        static IEnumerable<string> Args(string entry) =>
            XElement.Parse(entry).Descendants("array").Single().Elements("string").Select(node => node.Value);
        const string app = "/Applications/图 & 截图/FlyPin.app";
        if (!Args(LoginEntry.Mac(app, false)).SequenceEqual(["/usr/bin/open", app]) ||
            !Args(LoginEntry.Mac("/Users/Me/host/FlyPin.Host", true)).SequenceEqual(["/Users/Me/host/FlyPin.Host", "--launch"]))
            throw new InvalidDataException("macOS startup program arguments");

        Reject(() => LoginEntry.Linux("/folder\nHidden=true", false));
        Reject(() => LoginEntry.Linux("/a=b/program", false));
        Reject(() => LoginEntry.Windows(exe + "\" --extra", false));
        Reject(() => LoginEntry.Windows(exe + new string('x', 260), false));
        Reject(() => LoginEntry.Mac("relative/FlyPin.app", false));
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new InvalidOperationException("Accepted invalid login launcher");
    }
}
