using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class StagedUpdate
{
    internal readonly string DirectoryPath, Token, Catalog, Incoming, Helper, Backup;
    internal string ReadyEvent { get { return @"Local\FlyPin.UpdateReady." + Token; } }

    StagedUpdate(string path, string token)
    {
        DirectoryPath = path;
        Token = token;
        Catalog = Path.Combine(path, "latest.json");
        Incoming = Path.Combine(path, "update.exe");
        Helper = Path.Combine(path, "updater.exe");
        Backup = Path.Combine(path, "previous.exe");
    }

    internal static StagedUpdate At(string temp, string token)
    {
        Guid id;
        if (!Guid.TryParseExact(token, "N", out id))
            throw new InvalidDataException("更新事务编号无效。");
        return new StagedUpdate(Path.Combine(temp, "update-" + id.ToString("N")), id.ToString("N"));
    }

    internal static StagedUpdate Create()
    {
        CheckLocal(Portable.Root);
        CheckLocal(Portable.Temp);
        var stage = At(Portable.Temp, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage.DirectoryPath);
        return stage;
    }

    internal static void CheckLocal(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("更新目录或程序使用了链接，请从便携包手动更新。");
    }

    internal void Cleanup()
    {
        if (File.Exists(Backup))
            return;
        foreach (string file in new[] { Helper, Incoming, Catalog })
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        try { Directory.Delete(DirectoryPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class UpdateInstaller
{
    internal static Process Start(StagedUpdate stage)
    {
        string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FlyPin.exe");
        if (!SamePath(Application.ExecutablePath, target))
            throw new IOException("请将程序文件名恢复为 FlyPin.exe 后重试。");
        StagedUpdate.CheckLocal(stage.DirectoryPath);
        StagedUpdate.CheckLocal(target);
        File.Copy(target, stage.Helper);
        using (var original = Process.GetCurrentProcess())
            return Launch(stage.Helper, stage.DirectoryPath,
                          "--apply-update " + original.Id.ToString(CultureInfo.InvariantCulture) + " " +
                          original.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
    }

    internal static int Apply(string[] args)
    {
        StagedUpdate stage = null;
        string target = null;
        bool replaced = false;
        try
        {
            int pid;
            long ticks;
            if (args.Length != 3 || !Int32.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) ||
                !Int64.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || pid <= 0 || ticks <= 0)
                return 2;
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if (!folder.Name.StartsWith("update-", StringComparison.Ordinal) || folder.Parent == null ||
                folder.Parent.Name != "temp" || folder.Parent.Parent == null || folder.Parent.Parent.Name != "env" ||
                folder.Parent.Parent.Parent == null)
                return 2;
            var candidate = StagedUpdate.At(folder.Parent.FullName, folder.Name.Substring("update-".Length));
            if (!SamePath(Application.ExecutablePath, candidate.Helper))
                return 2;
            StagedUpdate.CheckLocal(folder.FullName);
            StagedUpdate.CheckLocal(folder.Parent.FullName);
            StagedUpdate.CheckLocal(folder.Parent.Parent.FullName);
            stage = candidate;
            string root = folder.Parent.Parent.Parent.FullName;
            target = Path.Combine(root, "FlyPin.exe");
            using (var gate = new Mutex(false, @"Local\FlyPin.ApplyUpdate"))
            {
                try
                {
                    if (!gate.WaitOne(0))
                        throw new IOException("另一个 FlyPin 更新正在安装。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    StagedUpdate.CheckLocal(stage.Catalog);
                    StagedUpdate.CheckLocal(stage.Incoming);
                    StagedUpdate.CheckLocal(target);
                    if (File.Exists(stage.Backup))
                        throw new IOException("此更新目录已包含备份。");
                    var catalog = new FileInfo(stage.Catalog);
                    if (catalog.Length > UpdateInfo.CatalogLimit)
                        throw new InvalidDataException("更新清单超出大小限制。");
                    var update = UpdateInfo.Read(File.ReadAllBytes(stage.Catalog));
                    if (update.Version <= FlyPinInfo.Version || !update.CheckRuntime(root))
                        throw new InvalidDataException("更新版本或运行组件与当前安装不兼容。");
                    update.VerifyProgram(stage.Incoming);
                    WaitForOriginal(pid, ticks, target);
                    if (AssemblyName.GetAssemblyName(target).Version.ToString(3) != FlyPinInfo.Version.ToString(3))
                        throw new IOException("当前程序版本已变化，请重新检查更新。");
                    if (!update.CheckRuntime(root))
                        throw new InvalidDataException("运行组件已变化，请下载完整安装包或便携 ZIP。");
                    using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, stage.ReadyEvent))
                    {
                        File.Replace(stage.Incoming, target, stage.Backup);
                        replaced = true;
                        using (var next = Launch(target, root, "--update-ready " + stage.Token))
                        {
                            if (!WaitUntilReady(next, ready))
                            {
                                if (!next.HasExited)
                                {
                                    next.Kill();
                                    if (!next.WaitForExit(5000))
                                        throw new IOException("无法关闭启动失败的新版进程。");
                                }
                                throw new IOException("新版未能正常启动。");
                            }
                        }
                    }
                    replaced = false;
                    try { File.Delete(stage.Backup); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    return 0;
                }
                catch
                {
                    if (replaced)
                    {
                        File.Replace(stage.Backup, target, null);
                        replaced = false;
                    }
                    throw;
                }
                finally { gate.ReleaseMutex(); }
            }
        }
        catch (Exception ex)
        {
            if (!replaced && target != null && File.Exists(target) && !OriginalIsRunning(args))
            {
                try { using (Launch(target, Path.GetDirectoryName(target), "")) { } }
                catch (Exception restartError) { ex = new IOException(ex.Message + "\n旧版重启失败。" + restartError.Message); }
            }
            JadeDialog.Show("安装未完成。" + (replaced ? "\n旧版备份位于 " + stage.Backup : "") + "\n" + ex.Message, "FlyPin 更新");
            return 1;
        }
        finally { if (stage != null) stage.Cleanup(); }
    }

    static bool OriginalIsRunning(string[] args)
    {
        try
        {
            using (var process = Process.GetProcessById(Int32.Parse(args[1], CultureInfo.InvariantCulture)))
                return !process.HasExited && process.StartTime.ToUniversalTime().Ticks ==
                       Int64.Parse(args[2], CultureInfo.InvariantCulture);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    static void WaitForOriginal(int pid, long ticks, string target)
    {
        Process old;
        try { old = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (old)
        {
            try
            {
                if (old.HasExited || old.StartTime.ToUniversalTime().Ticks != ticks)
                    return;
                if (!SamePath(old.MainModule.FileName, target))
                    throw new InvalidDataException("等待的进程与安装目录不符。");
            }
            catch (InvalidOperationException) { if (old.HasExited) return; throw; }
            catch (System.ComponentModel.Win32Exception) { if (old.HasExited) return; throw; }
            if (!old.WaitForExit(45000))
                throw new IOException("原 FlyPin 仍在运行，请关闭后重试。");
        }
    }

    static bool WaitUntilReady(Process process, EventWaitHandle ready)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(25))
        {
            if (ready.WaitOne(100))
                return !process.HasExited;
            if (process.HasExited)
                return false;
        }
        return false;
    }

    internal static void ConfirmReady(string token)
    {
        Guid id;
        if (!Guid.TryParseExact(token, "N", out id))
            return;
        var stage = StagedUpdate.At(Portable.Temp, id.ToString("N"));
        EventWaitHandle ready;
        if (!EventWaitHandle.TryOpenExisting(stage.ReadyEvent, out ready))
            return;
        using (ready) ready.Set();
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 12 && Directory.Exists(stage.DirectoryPath); attempt++)
            {
                await Task.Delay(500);
                if (!File.Exists(stage.Backup))
                    stage.Cleanup();
            }
        });
    }

    internal static void CleanCompletedStages()
    {
        // A running helper holds its executable open. Preserve any backup for recovery.
        foreach (var folder in Directory.EnumerateDirectories(Portable.Temp, "update-*"))
        {
            Guid token;
            if (Guid.TryParseExact(Path.GetFileName(folder).Substring("update-".Length), "N", out token) &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0 &&
                Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1))
                StagedUpdate.At(Portable.Temp, token.ToString("N")).Cleanup();
        }
    }

    static bool SamePath(string a, string b)
    {
        return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }

    static Process Launch(string file, string workingDirectory, string arguments)
    {
        return Process.Start(new ProcessStartInfo(file, arguments) { WorkingDirectory = workingDirectory, UseShellExecute = false });
    }
}
