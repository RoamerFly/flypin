using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FlyPin.Core;
using Microsoft.Win32;

namespace FlyPin.Desktop;

internal static class FileManagerIntegration
{
    private const string Conflict = "另一个 FlyPin 安装或自定义菜单已占用此入口，请在原安装中关闭。";
    private const string MacNotice = "macOS 由 Finder 管理“打开方式”，可右键图片选择 FlyPin。";

    internal static (bool Enabled, string? Unavailable) Read()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                return MacDeclaresImages() ? (true, MacNotice) : (false, "请使用支持图片打开方式的 FlyPin.app。");
            bool registered = Registration(null);
            if (!registered && OperatingSystem.IsLinux() &&
                Environment.ProcessPath is "/opt/flypin/FlyPin.Save" or "/usr/bin/flypin")
            {
                // The distribution owns this entry. Never shadow it with a
                // second .desktop file or remove it from a user preference.
                const string desktop = "/usr/share/applications/flypin.desktop";
                if (File.Exists(desktop) && File.ReadLines(desktop).Contains("Exec=/usr/bin/flypin %F"))
                    return (true, "此入口由系统安装包提供。默认应用可在文件管理器中选择。");
            }
            return (registered, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or NotSupportedException or XmlException)
        {
            return (false, ex.Message);
        }
    }

    internal static void Set(bool enabled) => Registration(enabled);

    internal static bool Documents(bool? enabled)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string exe = Environment.ProcessPath ?? throw new IOException("无法确定 FlyPin 程序路径。");
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用安装版或便携版设置打开方式。");
        const string path = @"Software\Classes";
        using var classes = enabled == true ? Registry.CurrentUser.CreateSubKey(path) :
            Registry.CurrentUser.OpenSubKey(path, writable: enabled == false);
        if (classes == null) return false;
        bool registered = WindowsDocumentRegistration.Apply(classes, exe, enabled);
        if (enabled != null) SHChangeNotify(0x08000000, 0, 0, 0);
        return registered;
    }

    private static bool Registration(bool? enabled)
    {
        if (OperatingSystem.IsMacOS()) throw new NotSupportedException(MacNotice);
        string exe = Environment.ProcessPath ?? throw new IOException("无法确定 FlyPin 程序路径。");
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 FlyPin 应用设置文件管理器入口。");
        if (OperatingSystem.IsWindows()) return Windows(exe, enabled);
        if (OperatingSystem.IsLinux()) return Linux(exe, enabled);
        throw new NotSupportedException("当前系统暂不支持文件管理器入口。");
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int change, uint flags, nint first, nint second);

    [SupportedOSPlatform("windows")]
    private static bool Windows(string exe, bool? enabled)
    {
        string expected = FileAction.Windows(exe);
        string icon = $"\"{exe}\",0";
        const string key = FileAction.WindowsKey;
        using var existing = Registry.CurrentUser.OpenSubKey(key, writable: enabled == false);
        if (existing != null)
        {
            static bool Match(RegistryKey root, string name, string value) =>
                string.Equals(root.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                    value, StringComparison.OrdinalIgnoreCase) && root.GetValueKind(name) == RegistryValueKind.String;
            using (var command = existing.OpenSubKey("command"))
            {
                if (existing.ValueCount != 4 || existing.SubKeyCount != 1 ||
                    !Match(existing, "Owner", exe) || !Match(existing, "", FileAction.WindowsLabel) ||
                    !Match(existing, "Icon", icon) || !Match(existing, "MultiSelectModel", "Single") ||
                    command == null || command.ValueCount != 1 || command.SubKeyCount != 0 ||
                    !Match(command, "", expected)) throw new IOException(Conflict);
            }
            if (enabled != false) return true;
            existing.DeleteSubKey("command");
            Registry.CurrentUser.DeleteSubKey(key);
        }
        else
        {
            if (enabled != true) return false;
            using var created = Registry.CurrentUser.CreateSubKey(key);
            if (created.ValueCount != 0 || created.SubKeyCount != 0) throw new IOException(Conflict);
            try
            {
                created.SetValue("Owner", exe, RegistryValueKind.String);
                created.SetValue("Icon", icon, RegistryValueKind.String);
                created.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
                created.SetValue("", FileAction.WindowsLabel, RegistryValueKind.String);
                using var command = created.CreateSubKey("command");
                command.SetValue("", expected, RegistryValueKind.String);
            }
            catch
            {
                if (created.GetValue("Owner") as string == exe)
                {
                    created.DeleteSubKey("command", false);
                    Registry.CurrentUser.DeleteSubKey(key, false);
                }
                throw;
            }
        }
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
        return enabled == true;
    }

    [SupportedOSPlatform("linux")]
    private static bool Linux(string exe, bool? enabled)
    {
        string? mount = Environment.GetEnvironmentVariable("APPDIR");
        if (!string.IsNullOrEmpty(mount) && Path.IsPathFullyQualified(mount) &&
            Path.GetFullPath(mount) != "/" && exe.StartsWith(Path.TrimEndingDirectorySeparator(mount) + "/", StringComparison.Ordinal))
        {
            string? outer = Environment.GetEnvironmentVariable("APPIMAGE");
            if (string.IsNullOrEmpty(outer) || !Path.IsPathFullyQualified(outer) ||
                !outer.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
                throw new IOException("无法确定 AppImage 所在位置，请从原始文件启动。");
            exe = Path.GetFullPath(outer);
        }
        if (!File.Exists(exe) || exe.Contains("/.mount_", StringComparison.Ordinal) ||
            (File.GetUnixFileMode(exe) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            throw new IOException("找不到可长期使用的 FlyPin 程序，请检查文件位置及执行权限。");

        string? data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data) || !Path.IsPathFullyQualified(data))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(home)) throw new IOException("无法确定用户目录。");
            data = Path.Combine(home, ".local", "share");
        }
        string folder = Path.Combine(data, "applications");
        var entry = new FileInfo(Path.Combine(folder, FileAction.DesktopName));
        byte[] contents = Encoding.UTF8.GetBytes(FileAction.Linux(exe));
        if (entry.LinkTarget != null || Directory.Exists(entry.FullName)) throw new IOException(Conflict);
        if (entry.Exists)
        {
            // Recognize the old single-file command for this binary only.
            // An edited entry or a different installation still owns its file.
            var legacy = Encoding.UTF8.GetBytes(FileAction.Linux(exe, legacy: true));
            if (entry.Length != contents.Length && entry.Length != legacy.Length) throw new IOException(Conflict);
            var current = File.ReadAllBytes(entry.FullName).AsSpan();
            if (!current.SequenceEqual(contents) && !current.SequenceEqual(legacy)) throw new IOException(Conflict);
            if (enabled != false) return true;
            entry.Delete();
        }
        else
        {
            if (enabled != true) return false;
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string temporary = Path.Combine(folder, ".flypin-" + Guid.NewGuid().ToString("N"));
            using var output = new FileStream(temporary, new FileStreamOptions {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
            try
            {
                output.Write(contents);
                output.Close();
                File.Move(temporary, entry.FullName, overwrite: false);
            }
            catch { File.Delete(temporary); throw; }
        }
        // GIO may rely on mimeinfo.cache. Do not modify mimeapps.list or a default application.
        const string update = "/usr/bin/update-desktop-database";
        if (File.Exists(update))
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(update) {
                    UseShellExecute = false, ArgumentList = { folder }
                });
            }
            catch (System.ComponentModel.Win32Exception) { } // Desktop may also refresh on its next login.
        }
        return enabled == true;
    }

    private static bool MacDeclaresImages()
    {
        var contents = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if (contents?.Name != "Contents" || contents.Parent?.Extension != ".app") return false;
        using var reader = XmlReader.Create(Path.Combine(contents.FullName, "Info.plist"), new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
        });
        var dict = XElement.Load(reader).Element("dict");
        var types = dict?.Elements("key").FirstOrDefault(k => k.Value == "CFBundleDocumentTypes")?
            .ElementsAfterSelf().FirstOrDefault();
        return types?.Name == "array" && types.Descendants("string").Any(s => s.Value is "public.png" or "public.image" or "png");
    }
}
