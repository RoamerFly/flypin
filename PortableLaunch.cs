using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;

// Shared by the .NET Framework desktop and the cross-platform editor.
// Only the stable sibling launcher creates the lifetime lock file.
internal static class PortableLaunch
{
    private static Stream lifetime = Stream.Null;
    private static string channel = String.Empty;
    private static string bundleHost = String.Empty;
    internal static bool ManagedBundle { get { return bundleHost.Length != 0; } }

    internal static bool Enter(bool externalBundle = false)
    {
        var value = Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_READY");
        Environment.SetEnvironmentVariable("FLYPIN_PORTABLE_READY", null);
        Guid id;
        if (!string.IsNullOrEmpty(value))
        {
            if (!Guid.TryParseExact(value, "N", out id)) return false;
            channel = "flypin-ready-" + id.ToString("N");
        }
        if (externalBundle)
        {
            // Only opt in when launched by the sibling installation host.
            // Opening a standalone .app must not discover a nearby executable.
            var host = Environment.GetEnvironmentVariable("FLYPIN_BUNDLE_HOST");
            Environment.SetEnvironmentVariable("FLYPIN_BUNDLE_HOST", null);
            var contents = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Parent;
            var app = contents == null ? null : contents.Parent;
            if (app != null && app.Name == "FlyPin.app" && app.Parent != null &&
                host == Path.Combine(app.Parent.FullName,"host","FlyPin.Host") && File.Exists(host))
                bundleHost = host;
            return true;
        }
        var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        if (root.Name != "FlyPin" || root.Parent == null) return channel.Length == 0;
        // An installed copy may live next to a portable launcher. Only its
        // installer may replace that directory or select an uninstall path.
        if (Environment.OSVersion.Platform == PlatformID.Win32NT &&
            (File.Exists(Path.Combine(root.FullName, ".flypin-desktop-install")) ||
             File.Exists(Path.Combine(root.FullName, "Uninstall.exe")) ||
             File.Exists(Path.Combine(root.FullName, ".flypin-install.lock")) ||
             Directory.Exists(Path.Combine(root.FullName, ".flypin-install"))))
            return channel.Length == 0;
        string path = Path.Combine(root.Parent.FullName, ".FlyPin.active");
        if (!File.Exists(path)) return channel.Length == 0;
        try
        {
            lifetime = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (channel.Length == 0 && File.Exists(Path.Combine(root.Parent.FullName, ".FlyPin.flypin-pending")))
            {
                lifetime.Dispose();
                return false;
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool Confirm()
    {
        if (channel.Length == 0) return true;
        try
        {
            using (var pipe = new NamedPipeClientStream(".", channel, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                pipe.Connect(5000);
                byte[] pid = BitConverter.GetBytes(Process.GetCurrentProcess().Id);
                pipe.Write(pid, 0, pid.Length);
                pipe.Flush();
                byte[] response = new byte[1];
                Task<int> read = pipe.ReadAsync(response, 0, 1);
                return read.Wait(15000) && read.Result == 1 && response[0] == 1;
            }
        }
        catch (Exception) { return false; }
    }

    internal static bool Managed { get { return ManagedBundle || lifetime != Stream.Null; } }

    internal static string FailureNotice()
    {
        bool failed = Managed && Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_RESULT") == "failed";
        bool rollback = Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_OPERATION") == "rollback";
        Environment.SetEnvironmentVariable("FLYPIN_PORTABLE_RESULT", null);
        Environment.SetEnvironmentVariable("FLYPIN_PORTABLE_OPERATION", null);
        if (!failed) return String.Empty;
        return rollback ? "回退未完成，已重新打开新版。新版数据和旧版备份均已保留。"
            : "更新失败，已重新打开原版本。请检查便携包和磁盘空间。";
    }

    internal sealed class Pending : IDisposable
    {
        private readonly Process host;
        internal readonly string VersionText;

        private readonly string backup;
        internal string RollbackPrompt
        {
            get
            {
                if (ManagedBundle)
                    return "回退到 " + VersionText + " 并恢复升级前的设置和历史记录？\n\n" +
                        "升级后的新增资料将单独保留在 ~/Library/Application Support/FlyPin 内，不会合并到旧版。";
                return "回退到 " + VersionText + " 并恢复升级前的设置和历史记录？\n\n" +
                    "升级后的新增数据不会合并到旧版。新版及其数据将保留在便携包根目录下的隐藏文件夹\n.FlyPin.flypin-" + backup + ".newer";
            }
        }

        internal Pending(Process process, string version, string token = "")
        {
            host = process;
            backup = token;
            VersionText = version;
        }

        internal void Accept()
        {
            if (host.HasExited) throw new IOException("更新确认已过期，请重新检查。");
            host.StandardInput.WriteLine(backup.Length == 0 ? "APPLY" : "ROLLBACK " + backup);
            host.StandardInput.Flush();
        }

        public void Dispose()
        {
            try { host.StandardInput.Close(); }
            catch (IOException) { }
            finally { host.Dispose(); }
        }
    }

    private static string HostPath()
    {
        if (ManagedBundle) return bundleHost;
        var parent = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Parent;
        if (parent == null) throw new IOException("未找到便携目录。");
        return Path.Combine(parent.FullName, "host",
            Environment.OSVersion.Platform == PlatformID.Win32NT ? "FlyPin.Host.exe" : "FlyPin.Host");
    }

    internal static void Skip(string data, string version)
    {
        SavePreference(data, "update-skip.txt", Version.Parse(version).ToString(3));
    }

    internal static bool? ReadStartupCheck(string data)
    {
        string path = Path.Combine(data, "update-startup.txt");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            new FileInfo(path).Length > 16)
            throw new InvalidDataException("更新设置无法识别。");
        return System.Xml.XmlConvert.ToBoolean(File.ReadAllText(path).Trim());
    }

    internal static void SaveStartupCheck(string data, bool enabled)
    {
        SavePreference(data, "update-startup.txt", enabled ? "1" : "0");
    }

    private static void SavePreference(string data, string name, string normalized)
    {
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, name);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("更新设置不能写入链接。");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = System.Text.Encoding.ASCII.GetBytes(normalized);
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string ReadSkipped(string data, string legacySkip)
    {
        string preference = Path.Combine(data, "update-skip.txt");
        var skip = default(Version);
        if (File.Exists(preference) && new FileInfo(preference).Length <= 48 &&
            (File.GetAttributes(preference) & FileAttributes.ReparsePoint) == 0)
        {
            string local = File.ReadAllText(preference).Trim();
            if (Version.TryParse(local, out skip) && skip.Build >= 0 && skip.Revision < 0)
                return skip.ToString(3);
        }
        return Version.TryParse(legacySkip, out skip) && skip.Build >= 0 ? skip.ToString(3) : "";
    }

    internal static async Task<string> OfferAsync(string data, string legacySkip)
    {
        if (!Managed) return "";
        try
        {
            string path = HostPath();
            string folder = Path.GetDirectoryName(path) ?? "";
            if (!File.Exists(Path.Combine(folder, "..", "incoming", "catalog.json"))) return "";
            string argument = ReadSkipped(data, legacySkip);
            if (argument.Length == 0) argument = "-";
            var start = new ProcessStartInfo(path, "--offer " + argument) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using (var process = Process.Start(start))
            {
                if (process == null) return "";
                var read = process.StandardOutput.ReadLineAsync();
                if (await Task.WhenAny(read, Task.Delay(30000)) != read) return "";
                var line = await read;
                var version = default(Version);
                if (line != null && line.StartsWith("OFFER ", StringComparison.Ordinal) &&
                    Version.TryParse(line.Substring(6), out version) && version.Build >= 0 &&
                    version.ToString(3) != argument) return version.ToString(3);
            }
        }
        catch (Exception) { } // Startup stays usable. Manual checks report errors.
        return "";
    }

    internal static async Task<Pending> PrepareAsync(bool rollback = false)
    {
        if (!Managed) throw new InvalidOperationException("请从便携启动器打开 FlyPin。");
        string path = HostPath();
        var directory = new FileInfo(path).Directory;
        var parent = directory == null ? null : directory.Parent;
        if (parent == null) throw new IOException("未找到便携目录。");
        bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;
        if (!File.Exists(path)) throw new IOException("找不到便携更新程序，请完整解压 FlyPin。");
        using (var self = Process.GetCurrentProcess())
        {
            string identity;
            if (win || ManagedBundle) identity = self.StartTime.ToUniversalTime().Ticks.ToString();
            else
            {
                string stat = File.ReadAllText("/proc/self/stat");
                identity = stat.Substring(stat.LastIndexOf(')') + 2).Split(' ')[19];
            }
            var start = new ProcessStartInfo(path, (rollback ? "--client-rollback " : "--client ") + self.Id + " " + identity) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = parent.FullName,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            var process = Process.Start(start);
            if (process == null) throw new IOException("无法启动便携更新程序。");
            try
            {
                var read = process.StandardOutput.ReadLineAsync();
                if (await Task.WhenAny(read, Task.Delay(120000)) != read)
                    throw new TimeoutException("更新检查超时。");
                var line = await read;
                if (rollback && line != null && line.StartsWith("BACKUP ",StringComparison.Ordinal))
                {
                    string[] parts = line.Split(' ');
                    Guid id;
                    if (parts.Length != 3 || !Guid.TryParseExact(parts[1], "N", out id))
                        throw new IOException("旧版备份标识无效。");
                    return new Pending(process, Version.Parse(parts[2]).ToString(), id.ToString("N"));
                }
                if (rollback || line == null || !line.StartsWith("READY ",StringComparison.Ordinal))
                    throw new IOException(line != null && line.StartsWith("ERROR ",StringComparison.Ordinal)
                        ? line.Substring(6) : "未能验证更新，当前窗口已保留。");
                return new Pending(process,Version.Parse(line.Substring(6)).ToString());
            }
            catch
            {
                try { process.StandardInput.Close(); }
                finally { process.Dispose(); }
                throw;
            }
        }
    }
}
