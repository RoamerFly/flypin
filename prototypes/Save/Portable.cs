internal static class Portable
{
    private sealed record Profile(string Path, string? Notice = null, bool External = false);
    private static Profile? profile;
    private static Profile Current => profile ??= Resolve();

    public static string Data
    {
        get => Current.Path;
        set => profile = new Profile(value);
    }

    internal static string? Notice => Current.Notice;

    // Portable profiles keep data, tools and temp side by side in env.
    // On read-only mounts use the same layout in the external profile root.
    internal static string Workspace(string child, bool create = true)
    {
        if (child is not ("tools" or "temp")) throw new ArgumentOutOfRangeException(nameof(child));
        var data = new DirectoryInfo(Data);
        var root = data.Name == "data" && (Current.External || data.Parent?.Name == "env")
            ? data.Parent! : data;
        var folder = new DirectoryInfo(Path.Combine(root.FullName,child));
        if (root.LinkTarget!=null || root.Exists && root.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            folder.LinkTarget!=null || folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("录屏工作目录不能是链接。请选择完整的可写目录。");
        if (create && !folder.Exists)
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder.FullName);
            else Directory.CreateDirectory(folder.FullName,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        }
        return folder.FullName;
    }

    // App mounts change on every launch. Installations sharing the same
    // external profile should have a single shortcut and tray owner.
    internal static string ActivationScope => FlyPin.Updates.BundleProfile.Root is { } root
        ? "profile:" + Path.Combine(root,"data")
        : Current.External
        ? "profile:" + Path.GetFullPath(Current.Path)
        : AppContext.BaseDirectory;

    private static Profile Resolve()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "env", "data");
        if (OperatingSystem.IsWindows()) return new(local);

        // Signed .app contents must stay unchanged even when owned by the user.
        if (FlyPin.Updates.BundleProfile.Root is { } bundle)
            return External(Path.Combine(bundle,"data"));
        if (Writable(local)) return new(local);
        // Never hide an old portable profile on permission errors or a full disk.
        if (HasDataOrUnknown(local))
            return new(local, "便携数据目录不可写，设置可能无法保留。请检查权限");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify);
        string? root = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (OperatingSystem.IsMacOS()) root = Path.Combine(home, "Library", "Application Support");
        else if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            root = Path.Combine(home, ".local", "share");
        if (!Path.IsPathFullyQualified(root))
            return new(local, "找不到可写的用户目录，设置可能无法保留");
        return External(Path.Combine(root, "FlyPin", "data"));
    }

    private static Profile External(string external)
    {
        return new(external, Writable(external)
            ? "设置、贴图和保存记录存放在用户目录"
            : "用户数据目录不可写，设置可能无法保留。请检查权限", External: true);
    }

    private static bool HasDataOrUnknown(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (DirectoryNotFoundException) { return File.Exists(folder); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return true; }
    }

    private static bool Writable(string folder)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return true;
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var file = new FileStream(Path.Combine(folder, ".write-" + Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }
}
