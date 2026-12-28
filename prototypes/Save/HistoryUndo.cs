public partial class ImageSaveHistory
{
    internal string ConfiguredFolder() => DefaultFolderSpecified ? DefaultFolder :
        FlyPin.Core.LegacyPreferences.Load(Portable.Data).Value("SaveFolder") ?? "";

    internal Action SetDefaultFolder(string folder) => UpdateWithUndo(next =>
    {
        next.DefaultFolderSpecified = true;
        next.DefaultFolder = folder;
    }, allowCreate: true);

    internal Action UpdateWithUndo(Action<ImageSaveHistory> change, bool allowCreate = false)
    {
        string path = FilePath;
        Update(change, true, out var before, out var after, allowCreate);
        // Keep the original bytes in this editor. Never import an arbitrary .bak file.
        return () =>
        {
            if (!Paths.Equals(path, FilePath)) throw new IOException("保存配置已切换，无法撤销。");
            using var held = Acquire(path, 60);
            using (var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (current.Length != after.Length)
                    throw new IOException("保存记录已变更，无法撤销。");
                var bytes = new byte[after.Length];
                current.ReadExactly(bytes);
                if (!bytes.AsSpan().SequenceEqual(after))
                    throw new IOException("保存记录已变更，无法撤销。");
            }
            // The first preferences edit may have created this file. Restore
            // absence only after matching the exact revision our edit wrote.
            if (before.Length == 0)
            {
                File.Delete(path);
                Adopt(new ImageSaveHistory());
                return;
            }
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(before);
                    stream.Flush(true);
                }
                var original = Read(temp);
                File.Replace(temp, path, null);
                Adopt(original);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        };
    }
}
