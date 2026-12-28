using System.Runtime.Versioning;
using FlyPin.Core;
using Microsoft.Win32;

namespace FlyPin.Desktop;

// Register secondary handlers only. The caller owns the classes root, which
// lets the integration case use a private hive without redirecting HKCU.
[SupportedOSPlatform("windows")]
internal static class WindowsDocumentRegistration
{
    private sealed record Handler(string Id, string Name, params string[] Extensions);
    private static readonly Handler[] Handlers =
    [
        new("FlyPin.Desktop.Document", "FlyPin 截图记录", ".flypin"),
        new("FlyPin.Desktop.Video", "FlyPin 视频", ".mp4", ".webm")
    ];
    private const string Command = @"\shell\open\command";
    private const string Choices = @"\OpenWithProgids";
    private const string Conflict = "其他安装或自定义命令已占用此打开方式。请先在原安装中关闭。";

    private static bool Matches(RegistryKey key, string name, string value) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string actual &&
        value.Equals(actual, StringComparison.OrdinalIgnoreCase) && key.GetValueKind(name) == RegistryValueKind.String;

    internal static bool Apply(RegistryKey classes, string exe, bool? enabled)
    {
        string command = FileAction.Windows(exe);
        var missing = new List<(string Path, string Name, string Value)>();
        var existing = new List<(string Path, string Name, string Value)>();

        // Check ownership of both handlers before changing either one.
        foreach (var handler in Handlers)
        {
            using var root = classes.OpenSubKey(handler.Id);
            if (root != null)
            {
                using var open = classes.OpenSubKey(handler.Id + Command);
                if (!Matches(root, "Owner", exe) || !Matches(root, "", handler.Name) ||
                    open == null || !Matches(open, "", command)) throw new IOException(Conflict);
            }
            var values = root == null ? missing : existing;
            values.Add((handler.Id, "Owner", exe));
            values.Add((handler.Id, "", handler.Name));
            values.Add((handler.Id + Command, "", command));

            foreach (string extension in handler.Extensions)
            {
                string path = extension + Choices;
                using var choices = classes.OpenSubKey(path);
                if (choices?.GetValue(handler.Id) == null) missing.Add((path, handler.Id, ""));
                else if (root == null || !Matches(choices, handler.Id, "")) throw new IOException(Conflict);
                else existing.Add((path, handler.Id, ""));
            }
        }
        if (enabled == null) return missing.Count == 0;
        if (!enabled.Value)
        {
            foreach (var value in existing.AsEnumerable().Reverse()) Remove(value);
            return false;
        }
        int written = 0;
        try
        {
            foreach (var (path, name, value) in missing)
            {
                using var key = classes.CreateSubKey(path);
                if (key.GetValue(name) != null) throw new IOException(Conflict);
                key.SetValue(name, value, RegistryValueKind.String);
                written++;
            }
            return true;
        }
        catch
        {
            for (int i = written - 1; i >= 0; i--)
            {
                try { Remove(missing[i]); }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
            }
            throw;
        }

        void Remove((string Path, string Name, string Value) value)
        {
            using (var key = classes.OpenSubKey(value.Path, writable: true))
            {
                if (key == null || !Matches(key, value.Name, value.Value)) throw new IOException(Conflict);
                key.DeleteValue(value.Name);
            }
            // Never delete an extension key, another app's values or custom verbs.
            string path = value.Path;
            while (!path.StartsWith('.') || path.EndsWith(Choices, StringComparison.Ordinal))
            {
                using (var key = classes.OpenSubKey(path))
                    if (key == null || key.ValueCount != 0 || key.SubKeyCount != 0) break;
                classes.DeleteSubKey(path, throwOnMissingSubKey: false);
                int separator = path.LastIndexOf('\\');
                if (separator < 0) break;
                path = path[..separator];
            }
        }
    }
}
