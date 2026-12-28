namespace FlyPin.Updates;

// Shared by macOS desktop and updater. Never create the data directory while
// deciding which generation owns it: it may temporarily be renamed.
internal static class BundleProfile
{
    internal static string? Root
    {
        get
        {
            if (!OperatingSystem.IsMacOS()) return null;
            var bin=new DirectoryInfo(AppContext.BaseDirectory);
            if (bin.Name!="MacOS" || bin.Parent?.Name!="Contents" ||
                bin.Parent.Parent?.Name.EndsWith(".app",StringComparison.OrdinalIgnoreCase)!=true) return null;
            return UserRoot;
        }
    }

    public static string UserRoot
    {
        get
        {
            string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(home)) throw new IOException("找不到 macOS 用户目录。");
            return Path.Combine(home,"Library","Application Support","FlyPin");
        }
    }

    internal const int RecordSize=32+3*64+4+1;
    internal static string Journal(string root) => Path.Combine(root,".bundle-pending");

    internal static FileStream Lease(string root,string name)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        string path=Path.Combine(root,name);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) ||
            new FileInfo(path).LinkTarget!=null) throw new IOException("不能通过链接切换资料。");
        // Windows may signal a dying process before its last handle is released.
        for (int attempt=0;;attempt++)
        {
            try { return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException e) when (OperatingSystem.IsWindows() && (e.HResult & 0xffff)==32 && attempt<10)
            {
                Thread.Sleep(20);
            }
        }
    }

    internal static FileStream Enter(string root,string? token)
    {
        var lease=Lease(root,".bundle-active");
        try
        {
            string journal=Journal(root);
            if (File.Exists(journal))
            {
                string marker=Path.Combine(root,"data",".trial-"+token);
                if (token==null || !Guid.TryParseExact(token,"N",out _) ||
                    new FileInfo(journal).LinkTarget!=null || new FileInfo(journal).Length!=RecordSize ||
                    !File.ReadAllText(journal).StartsWith(token+":",StringComparison.Ordinal) ||
                    !File.Exists(marker) || new FileInfo(marker).LinkTarget!=null ||
                    new FileInfo(marker).Length!=32 || File.ReadAllText(marker)!=token)
                    throw new IOException("更新尚未完成，请通过更新程序恢复。");
            }
            else if (!string.IsNullOrEmpty(token)) throw new IOException("更新记录缺失。");
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
}
