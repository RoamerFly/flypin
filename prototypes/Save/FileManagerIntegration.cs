using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FlyPin.Core;
using Microsoft.Win32;
#if CLASSIC_NATIVE
using Registry = FlyPin.Desktop.RegistrationFixture;
#endif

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
                return MacDeclaresTypes() ? (true, MacNotice) : (false, "请使用支持图片打开方式的 FlyPin.app。");
            // This is an optional image-only pin command. A distribution's
            // general handler also opens videos and documents; leave it intact.
            bool registered = Registration(null);
            return (registered, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or NotSupportedException or XmlException)
        {
            return (false, ex.Message);
        }
    }

    internal static void Set(bool enabled) => Registration(enabled);

    internal static (bool Enabled, string? Unavailable) ReadDocuments()
    {
        if (OperatingSystem.IsMacOS())
            return (MacDeclaresTypes(documents:true), "由 Finder 根据应用包管理，可从“打开方式”选择 FlyPin。");
        if (OperatingSystem.IsLinux() && LoginStartup.Executable is "/opt/flypin/FlyPin.Save" or "/usr/bin/flypin")
        {
            const string desktop = "/usr/share/applications/flypin.desktop";
            bool registered = File.Exists(desktop) && File.ReadLines(desktop).Any(line =>
                line.StartsWith("MimeType=",StringComparison.Ordinal) &&
                new[] { "application/x-flypin", "video/mp4", "video/webm" }.All(line[9..].Split(';').Contains));
            return (registered, "由系统安装包管理截图记录和视频的打开方式。");
        }
        return (Documents(null),null);
    }

    internal static bool Documents(bool? enabled)
    {
        if (OperatingSystem.IsLinux())
        {
            var launcher = LoginStartup.Executable;
            if (launcher == null || Path.GetFileName(launcher) == "dotnet")
                throw new IOException("请使用安装版或便携版设置打开方式。");
            return Linux(launcher,enabled,documents:true);
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string exe = LoginStartup.Executable ?? throw new IOException("无法确定 FlyPin 程序路径。");
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用安装版或便携版设置打开方式。");
        const string path = @"Software\Classes";
        using var classes = enabled == true ? Registry.CurrentUser.CreateSubKey(path) :
            Registry.CurrentUser.OpenSubKey(path, writable: enabled == false);
        if (classes == null) return false;
        bool registered = WindowsDocumentRegistration.Apply(classes, exe, enabled);
        if (enabled != null) NotifyChanges();
        return registered;
    }

    private static bool Registration(bool? enabled)
    {
        if (OperatingSystem.IsMacOS()) throw new NotSupportedException(MacNotice);
        string exe = LoginStartup.Executable ?? throw new IOException("无法确定 FlyPin 程序路径。");
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用 FlyPin 应用设置文件管理器入口。");
        if (OperatingSystem.IsWindows()) return Windows(exe, enabled);
        if (OperatingSystem.IsLinux()) return Linux(exe, enabled);
        throw new NotSupportedException("当前系统暂不支持文件管理器入口。");
    }

    private static void NotifyChanges()
    {
#if !CLASSIC_NATIVE
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
#endif
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int change, uint flags, nint first, nint second);

    [SupportedOSPlatform("windows")]
    private static bool Windows(string exe, bool? enabled)
    {
        string expected = FileAction.Windows(exe, pin: true);
        string icon = $"\"{exe}\",0";
        const string key = FileAction.WindowsKey;
        static bool Match(RegistryKey root, string name, string value) =>
            string.Equals(root.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                value, StringComparison.OrdinalIgnoreCase) && root.GetValueKind(name) == RegistryValueKind.String;

        // 1.0.1 registered one verb per extension without an Owner value.
        // Check every field before removing any of them, even on a mixed upgrade.
        var previous = new List<string>();
        foreach (string extension in new[] { ".jpg", ".jpeg", ".bmp", ".png", ".gif", ".tif", ".tiff", ".ico" })
        {
            string path = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell\FlyPin.PinImage";
            using var verb = Registry.CurrentUser.OpenSubKey(path);
            if (verb == null) continue;
            using var command = verb.OpenSubKey("command");
            if (verb.ValueCount != 3 || verb.SubKeyCount != 1 ||
                !Match(verb, "", FileAction.WindowsLabel) || !Match(verb, "Icon", icon) ||
                !Match(verb, "MultiSelectModel", "Single") || command == null ||
                command.ValueCount != 1 || command.SubKeyCount != 0 || !Match(command, "", expected))
                throw new IOException(Conflict);
            previous.Add(path);
        }
        using var existing = Registry.CurrentUser.OpenSubKey(key, writable: enabled == false);
        if (existing != null)
        {
            using (var command = existing.OpenSubKey("command"))
            {
                if (existing.ValueCount != 4 || existing.SubKeyCount != 1 ||
                    !Match(existing, "Owner", exe) ||
                    !Match(existing, "Icon", icon) || !Match(existing, "MultiSelectModel", "Single") ||
                    command == null || command.ValueCount != 1 || command.SubKeyCount != 0 ||
                    !(Match(existing, "", FileAction.WindowsLabel) && Match(command, "", expected) ||
                      Match(existing, "", FileAction.PreviousWindowsLabel) && Match(command, "", FileAction.Windows(exe))))
                    throw new IOException(Conflict);
            }
        }
        if (existing != null || previous.Count > 0)
        {
            if (enabled != false) return true;
            foreach (string path in previous)
            {
                using (var owned = Registry.CurrentUser.OpenSubKey(path, writable: true))
                    owned?.DeleteSubKey("command");
                Registry.CurrentUser.DeleteSubKey(path);
            }
            if (existing != null)
            {
                existing.DeleteSubKey("command");
                Registry.CurrentUser.DeleteSubKey(key);
            }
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
        NotifyChanges();
        return enabled == true;
    }

    [SupportedOSPlatform("linux")]
    private static bool Linux(string exe, bool? enabled, bool documents = false)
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
        if (documents) return LinuxDocuments(exe,data,folder,enabled);
        // Older builds used the same desktop ID for a regular editor action.
        // Keep that entry (including any default association) intact. Register
        // the pin verb separately, and keep finding it if the old file goes away.
        var path = Path.Combine(folder,FileAction.DesktopName);
        var separate = Path.Combine(folder,"app.flypin.desktop.pin-image.desktop");
        string pin = FileAction.Linux(exe,pin:true);
        var original = new FileInfo(path);
        if (!original.Exists && (File.Exists(separate) || new FileInfo(separate).LinkTarget != null))
            path=separate;
        else if (original.Exists && original.LinkTarget == null)
        {
            foreach (string old in new[] { FileAction.Linux(exe,legacy:true), FileAction.Linux(exe) })
            {
                var bytes=Encoding.UTF8.GetBytes(old);
                if (original.Length==bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                {
                    path=separate;
                    break;
                }
            }
        }
        bool result = SetLinuxEntry(path,enabled,pin);
        if (enabled != null) RefreshLinux("/usr/bin/update-desktop-database",folder);
        return result;
    }

    // The image pin command and the document viewer are separate choices.
    // Only register the .flypin suffix, never a handler for arbitrary ZIPs.
    [SupportedOSPlatform("linux")]
    private static bool LinuxDocuments(string exe,string data,string folder,bool? enabled)
    {
        var command = FileAction.LinuxDocuments(exe);
        var entry = Path.Combine(folder,FileAction.DocumentsName);
        var mime = Path.Combine(data,"mime");
        var description = Path.Combine(mime,"packages","app.flypin.desktop.open-document.xml");
        const string definition = """
            <?xml version="1.0" encoding="UTF-8"?>
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="application/x-flypin">
                <comment>FlyPin screenshot</comment>
                <comment xml:lang="zh_CN">FlyPin 截图记录</comment>
                <sub-class-of type="application/zip"/>
                <glob pattern="*.flypin"/>
              </mime-type>
            </mime-info>
            """;
        bool registered = SetLinuxEntry(entry,null,command);
        bool declared = SetLinuxEntry(description,null,definition);
        if (enabled == null) return registered;
        if (enabled == registered && registered == declared) return registered;
        if (!registered && !enabled.Value) return false;
        SetLinuxEntry(description,enabled,definition);
        try { SetLinuxEntry(entry,enabled,command); }
        catch
        {
            if (declared != enabled) SetLinuxEntry(description,declared,definition);
            throw;
        }
        // GIO may rely on these caches. Leave mimeapps.list and defaults alone.
        RefreshLinux("/usr/bin/update-mime-database",mime);
        RefreshLinux("/usr/bin/update-desktop-database",folder);
        return enabled.Value;
    }

    [SupportedOSPlatform("linux")]
    private static bool SetLinuxEntry(string path,bool? enabled,string text)
    {
        var entry = new FileInfo(path);
        string folder = entry.DirectoryName!;
        byte[] contents = Encoding.UTF8.GetBytes(text);
        if (entry.LinkTarget != null || Directory.Exists(entry.FullName)) throw new IOException(Conflict);
        if (entry.Exists)
        {
            if (entry.Length!=contents.Length ||
                !File.ReadAllBytes(entry.FullName).AsSpan().SequenceEqual(contents)) throw new IOException(Conflict);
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
        return enabled == true;
    }

    private static void RefreshLinux(string update,string folder)
    {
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
    }

    private static bool MacDeclaresTypes(bool documents = false)
    {
        var contents = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if (contents?.Name != "Contents" || contents.Parent?.Extension != ".app") return false;
        using var reader = XmlReader.Create(Path.Combine(contents.FullName, "Info.plist"), new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
        });
        var dict = XElement.Load(reader).Element("dict");
        var types = dict?.Elements("key").FirstOrDefault(k => k.Value == "CFBundleDocumentTypes")?
            .ElementsAfterSelf().FirstOrDefault();
        if (types?.Name != "array") return false;
        var declarations = types.Descendants("string").Select(element => element.Value).ToHashSet();
        return documents ? declarations.IsSupersetOf(["app.flypin.desktop.document","public.mpeg-4","org.webmproject.webm"])
            : declarations.Overlaps(["public.png","public.image","png"]);
    }
}
