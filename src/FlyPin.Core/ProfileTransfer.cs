using System.Security.Cryptography;
using System.Text.Json;

namespace FlyPin.Core;

// Staging and backups live on the same volume as the active profile. Only the
// single instance owner may switch files, before editor preferences or pins load.
public sealed class ProfileTransfer
{
    private readonly string data, root;
    private const string ClosedQueue = "closed-pins/queue-v1.bin";
    private readonly record struct Entry(string Name, string? Before, string After, string? QueuePolicy = null);
    private static readonly string[] Settings =
    [
        "theme.txt", "history-limit.txt", "region-limit.txt", "shortcuts.json", "global-f1", "pause-fullscreen",
        "capture-setup.json", "quick-save.json", "image-save.xml", RegionHistoryStore.FileName,
        ProfilePreferences.PinSessionFile, ProfilePreferences.DisplayPrivacyFile,
        ProfilePreferences.CloseToTrayFile, ProfilePreferences.OpenAsPinsFile, ProfilePreferences.RegionReleaseFile,
        ProfilePreferences.OcrCopyFile, ProfilePreferences.GuideFile, ProfilePreferences.MouseFile,
        ProfilePreferences.ToolbarFile, ProfilePreferences.LongCaptureFile
    ];
    public ProfileTransfer(string data)
    {
        this.data = Path.GetFullPath(data);
        root = Path.Combine(this.data, ".profile-import");
    }

    public bool Pending => File.Exists(Path.Combine(root, "pending")) || File.Exists(Path.Combine(root, "undo"));
    public bool RecoveryRequired => File.Exists(Path.Combine(root,"applying")) || File.Exists(Path.Combine(root,"restoring"));
    public bool CanUndo => !Pending && File.Exists(Path.Combine(root, "last"));
    public string BackupDirectory => root;

    private static string Safe(string parent, string name)
    {
        string path = Path.Combine(parent, name);
        if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
            throw new IOException("资料目录中存在链接，已停止迁移。");
        return path;
    }

    private static string Target(string folder, string name)
    {
        if (Settings.Contains(name)) return Safe(folder, name);
        if (name == ClosedQueue) return Safe(Safe(folder, "closed-pins"), "queue-v1.bin");
        var parts = name.Split('/');
        if (parts.Length == 2 && parts[1].Length <= 180 && !parts[1].Any(c => char.IsControl(c) ||
            c is '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*'))
        {
            if (parts[0] == "history" && parts[1].EndsWith(".flypin", StringComparison.Ordinal) &&
                !parts[1].StartsWith('.') ||
                (parts[0] is "pin-prototype" or "auto-pins") && Guid.TryParseExact(Path.GetFileNameWithoutExtension(parts[1]), "N", out _) &&
                Path.GetExtension(parts[1]) is ".json" or ".ink" or ".png" or ".gif" or ".files" or ".text")
                return Safe(Safe(folder, parts[0]), parts[1]);
        }
        throw new InvalidDataException("迁移文件名不受支持。");
    }

    private static bool IsPin(string name) => name.StartsWith("pin-prototype/", StringComparison.Ordinal) ||
        name.StartsWith("auto-pins/", StringComparison.Ordinal);

    private static bool NeedsSession(string name) => name == ClosedQueue ||
        name.StartsWith("auto-pins/", StringComparison.Ordinal);

    private static string PinStem(string name) => name[..name.LastIndexOf('.')];

    // One ID can only live in one store. Check even unstaged parts (including
    // ink added locally after preview) before changing any files.
    private void CheckPinConflicts(IEnumerable<string> names, CancellationToken cancel = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stem in names.Where(IsPin).Select(PinStem).Distinct())
        {
            cancel.ThrowIfCancellationRequested();
            string id = Path.GetFileName(stem);
            if (!seen.Add(id)) throw new IOException("手动和自动贴图包含相同编号，请检查来源。");
            foreach (string folder in new[] { "pin-prototype/", "auto-pins/" })
                foreach (string suffix in new[] { ".json", ".ink", ".png", ".gif", ".files", ".text" })
                {
                    string path = Target(data, folder + id + suffix);
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new IOException("本机已存在同编号贴图，请重新检查副本。");
                }
        }
    }

    private static string? Hash(string path, CancellationToken cancel = default)
    {
        if (Directory.Exists(path)) throw new IOException("迁移目标文件被同名目录占用。");
        if (!File.Exists(path)) return null;
        using var input = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64*1024];
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // A user may disable session recovery while an import is pending. Compare
    // the local policy observed before the merge. A staged setting also gets
    // its own hash check and can only be installed into a vacant destination.
    private string QueuePolicy()
    {
        var path = Safe(data, ProfilePreferences.PinSessionFile);
        if (new FileInfo(path) is { Exists: true, Length: > 4096 })
            throw new InvalidDataException("贴图会话设置文件过大。");
        return Hash(path) ?? (LegacyPreferences.Load(data).Value("RestoreSession")?.Trim() switch
        {
            null or "true" or "1" => "legacy",
            _ => throw new IOException("贴图会话恢复未开启，请取消待办并重新选择。")
        });
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(Safe(data, ".profile-import"));
        return File.Open(Safe(root, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private string Folder(string id) => Guid.TryParseExact(id, "N", out _)
        ? Safe(root, id) : throw new InvalidDataException("迁移编号无效。");

    private void Mark(string name, string id)
    {
        string temp = Safe(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.ASCII.GetBytes(id));
                stream.Flush(true);
            }
            File.Move(temp, Safe(root, name), true);
        }
        finally { File.Delete(temp); }
    }

    public sealed class Draft : IDisposable
    {
        private readonly ProfileTransfer owner;
        private readonly string id = Guid.NewGuid().ToString("N");
        private readonly List<Entry> entries = [];
        private (string? Before, string Policy)? queueSnapshot;
        private bool queued;
        public string Staging { get; }
        public int Count => entries.Count;
        public IReadOnlyList<string> Changes => entries.Select(entry => entry.Name).ToArray();
        public int Replacements => entries.Count(e => e.Before != null);

        internal Draft(ProfileTransfer owner)
        {
            this.owner = owner;
            using var gate = owner.Lock();
            owner.CheckIdle();
            Staging = Directory.CreateDirectory(Path.Combine(owner.Folder(id), "new")).FullName;
        }

        public void PrepareClosedPinMerge(CancellationToken cancel)
        {
            if (queued || queueSnapshot != null) throw new InvalidOperationException();
            queueSnapshot = (Hash(Target(owner.data, ClosedQueue), cancel), owner.QueuePolicy());
        }

        public void Inspect(CancellationToken cancel)
        {
            if (queued) throw new InvalidOperationException();
            entries.Clear();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(Staging, "*", new EnumerationOptions {
                RecurseSubdirectories = true, MaxRecursionDepth = 1, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false }))
            {
                cancel.ThrowIfCancellationRequested();
                string name = Path.GetRelativePath(Staging, file).Replace(Path.DirectorySeparatorChar, '/');
                if (!names.Add(name) || names.Count > 120000) throw new IOException("迁移文件过多或重名。");
                var after = Hash(Target(Staging, name), cancel) ?? throw new IOException("迁移副本缺失。");
                var before = Hash(Target(owner.data, name), cancel);
                if (after == before) continue;
                if (name == ProfilePreferences.PinSessionFile && before != null)
                    throw new IOException("本机贴图会话设置已变化，请重新检查副本。");
                if (NeedsSession(name))
                {
                    if (queueSnapshot is not { } snapshot ||
                        (name == ClosedQueue ? before != snapshot.Before : before != null) ||
                        owner.QueuePolicy() != snapshot.Policy)
                        throw new IOException("本机最近关闭的贴图或恢复设置已变化，请重新检查副本。");
                    entries.Add(new(name, before, after, snapshot.Policy));
                    continue;
                }
                if (before != null && name.Contains('/')) throw new IOException("本机同名截图或贴图已经修改，不会覆盖。");
                entries.Add(new(name, before, after));
            }
            owner.CheckPinConflicts(entries.Select(i => i.Name), cancel);
        }

        public void Queue()
        {
            if (queued || Count == 0) throw new InvalidOperationException("没有需要迁移的文件。");
            using var gate = owner.Lock();
            owner.CheckIdle();
            using (var file = File.Create(Safe(owner.Folder(id), "entries.json")))
            {
                JsonSerializer.Serialize(file, entries);
                file.Flush(true);
            }
            owner.Mark("pending", id);
            queued = true;
        }

        public void Dispose()
        {
            if (queued) return;
            var path = owner.Folder(id);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
    }

    public Draft Begin() => new(this);

    private void CheckIdle()
    {
        if (Pending || RecoveryRequired)
            throw new IOException("已有迁移操作，请先重启或取消待办。");
    }

    public void UndoOnRestart()
    {
        using var gate = Lock();
        CheckIdle();
        var id = File.ReadAllText(Safe(root,"last"));
        Folder(id);
        Mark("undo", id);
    }

    public void CancelPending()
    {
        using var gate = Lock();
        var pending = Safe(root,"pending");
        if (File.Exists(pending))
        {
            var id = File.ReadAllText(pending);
            var dir = Folder(id);
            File.Delete(pending);
            // Only discard the queued copy, never an applied backup.
            if (Directory.Exists(dir) && !Directory.Exists(Safe(dir,"old")) &&
                !File.Exists(Safe(root,"applying"))) Directory.Delete(dir, true);
        }
        File.Delete(Safe(root,"undo"));
    }

    private Entry[] Read(string id)
    {
        using var stream = File.OpenRead(Safe(Folder(id), "entries.json"));
        if (stream.Length > 64L * 1024 * 1024) throw new InvalidDataException("迁移清单过大。");
        var items = JsonSerializer.Deserialize<Entry[]>(stream) ?? throw new InvalidDataException();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            Target(data, item.Name);
            if (!names.Add(item.Name) || item.After?.Length != 64 ||
                NeedsSession(item.Name) != (item.QueuePolicy != null) ||
                item.Before != null && (item.Before.Length != 64 || item.Name == ProfilePreferences.PinSessionFile ||
                    item.Name.Contains('/') && item.Name != ClosedQueue))
                throw new InvalidDataException("迁移清单异常。");
        }
        return items;
    }

    private int Restore(string id, Entry[] items, bool undo)
    {
        string dir = Folder(id), old = Safe(dir,"old"), staging = Safe(dir,"new");
        int retained = 0;
        // A persisted pin consists of a layout, pixels/text and optional ink.
        // Keep the whole group if any part has been edited since the import.
        var changedPins = new HashSet<string>();
        if (undo)
        {
            foreach (var group in items.Where(i => IsPin(i.Name)).GroupBy(i => PinStem(i.Name)))
            {
                if (group.Any(i => !File.Exists(Target(staging, i.Name)) && Hash(Target(data, i.Name)) != i.After) ||
                    (!group.Any(i => i.Name.EndsWith(".ink", StringComparison.Ordinal)) &&
                        File.Exists(Target(data, group.Key + ".ink"))))
                    changedPins.Add(group.Key);
            }
        }
        foreach (var item in items.Reverse())
        {
            if (IsPin(item.Name) && changedPins.Contains(PinStem(item.Name))) { retained++; continue; }
            var path = Target(data, item.Name);
            var backup = Target(old, item.Name);
            var fresh = Target(staging, item.Name);
            // An untouched file still has its staging copy and no backup.
            if (File.Exists(fresh) && !File.Exists(backup)) continue;
            if (item.Before != null && Hash(backup) != item.Before)
                throw new IOException("备份校验失败，已保留现有资料。");
            string? current = Hash(path);
            // Consuming the final item or turning recovery off deletes the queue.
            // Do not resurrect it on undo. A fresh file means an interrupted undo
            // has already moved the imported queue and still needs its backup.
            if (undo && item.Name == ClosedQueue && current == null && !File.Exists(fresh)) { retained++; continue; }
            if (current != null && current != item.After)
            {
                if (!undo) throw new IOException("迁移时原文件被其他应用修改。");
                retained++;
                continue;
            }
            if (current != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fresh)!);
                File.Move(path, fresh);
            }
            if (item.Before != null) File.Move(backup, path);
        }
        return retained;
    }

    // A durable marker is written before the first live rename. Interruption
    // between the backup move and the staged move is recoverable on next start.
    public string? Activate()
    {
        if (!Directory.Exists(root)) return null;
        using var gate = Lock();
        string applying = Safe(root, "applying"), last = Safe(root,"last");
        string undo = Safe(root,"undo"), restoring = Safe(root,"restoring");
        if (File.Exists(applying))
        {
            var id = File.ReadAllText(applying);
            Restore(id, Read(id), false);
            File.Delete(applying);
            return "上次导入中断，已恢复导入前的资料。";
        }
        if (File.Exists(undo)) File.Move(undo, restoring);
        if (File.Exists(restoring))
        {
            var id = File.ReadAllText(restoring);
            int retained = Restore(id, Read(id), true);
            File.Delete(last);
            File.Delete(restoring);
            return retained == 0 ? "已撤销上次导入。" : $"已撤销导入，保留 {retained} 个后来修改的文件。";
        }
        string pending = Safe(root,"pending");
        if (!File.Exists(pending)) return null;
        var next = File.ReadAllText(pending);
        var dir = Folder(next);
        var items = Read(next);
        var staging = Safe(dir, "new");
        CheckPinConflicts(items.Select(i => i.Name));
        foreach (var item in items)
        {
            if (NeedsSession(item.Name) && QueuePolicy() != item.QueuePolicy ||
                Hash(Target(data,item.Name)) != item.Before || Hash(Target(staging,item.Name)) != item.After)
                throw new IOException("导入副本或本机资料已变化，请取消待办并重新选择。");
        }
        var old = Directory.CreateDirectory(Safe(dir, "old")).FullName;
        File.Move(pending, applying);
        try
        {
            foreach (var item in items)
            {
                var path = Target(data,item.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (item.Before != null)
                {
                    string backup = Target(old, item.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Move(path, backup);
                }
                File.Move(Target(staging,item.Name), path);
            }
            File.Move(applying, last, true);
        }
        catch
        {
            Restore(next, items, false);
            File.Delete(applying);
            throw;
        }
        return $"旧资料导入完成，共 {items.Length} 个文件。可在设置中撤销。";
    }
}
