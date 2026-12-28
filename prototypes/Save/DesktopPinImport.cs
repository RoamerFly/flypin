using System.Text.Json;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    // One preview for both profile formats. Reserve whole identities, not just
    // individual files: mixing an existing .ink with new pixels loses edits.
    private sealed class PinImport(string data, ProfileTransfer.Draft draft, CancellationToken cancel)
    {
        private const string Manual = "pin-prototype", Automatic = "auto-pins";
        private readonly HashSet<Guid> occupied = [];
        private List<ReopenData>? queue;
        private bool? enabled;
        private int open, auto, conflicts, incomplete, prior, duplicate, skipped, converted;

        private static bool Present(string path, bool folder)
        {
            FileSystemInfo entry = folder ? new DirectoryInfo(path) : new FileInfo(path);
            if (entry.LinkTarget != null || entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("贴图迁移不支持链接目录或链接文件。");
            if (!entry.Exists && (File.Exists(path) || Directory.Exists(path)))
                throw new IOException("贴图文件或目录被同名项目占用。");
            return entry.Exists;
        }

        private static void CheckParents(string folder)
        {
            for (DirectoryInfo? dir = new(folder); dir != null; dir = dir.Parent)
                if (!Present(dir.FullName, true)) throw new IOException("找不到贴图资料目录。");
        }

        private Dictionary<Guid, Dictionary<string, string>> GroupsIn(string folder)
        {
            var result = new Dictionary<Guid, Dictionary<string, string>>();
            if (!Present(folder, true)) return result;
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                cancel.ThrowIfCancellationRequested();
                string part = Path.GetExtension(path).ToLowerInvariant();
                if (!Parts.Contains(part) || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                    continue;
                if (!Present(path, false)) throw new IOException("贴图文件已变化，请重新检查。");
                if (!result.TryGetValue(id, out var files)) result[id] = files = [];
                if (!files.TryAdd(part, path)) throw new IOException("贴图会话包含同名副本，请先核对来源目录。");
            }
            return result;
        }

        internal bool AllowSession()
        {
            if (enabled.HasValue) return enabled.Value;
            enabled = PinSessionSettings.ForImport(data, draft.Staging).RestoreSession;
            if (enabled.Value) draft.PrepareClosedPinMerge(cancel);
            return enabled.Value;
        }

        internal bool Reserve(Guid id)
        {
            if (occupied.Add(id)) return true;
            conflicts++;
            return false;
        }

        internal void StageDesktop(string source)
        {
            cancel.ThrowIfCancellationRequested();
            CheckParents(source);
            CheckParents(draft.Staging);
            CheckParents(data);
            foreach (string folder in new[] { Manual, Automatic })
                occupied.UnionWith(GroupsIn(Path.Combine(data, folder)).Keys);
            // The running app also prefers the manual copy if a pin was
            // promoted and the old automatic copy was not removed.
            foreach (string folder in new[] { Manual, Automatic })
            foreach (var (id, files) in GroupsIn(Path.Combine(source, folder)))
            {
                cancel.ThrowIfCancellationRequested();
                if (!files.ContainsKey(".json")) { incomplete++; continue; }
                if (folder == Automatic && !AllowSession() || !Reserve(id)) continue;
                ReadOpen(id, folder == Automatic, files);
            }
            string closed = Path.Combine(source, "closed-pins");
            if (!Present(closed, true) || !Present(Path.Combine(closed, "queue-v1.bin"), false) || !AllowSession()) return;
            var records = ClosedPinStore.LoadForImport(source, ConvertFileCard);
            for (int i = records.Count - 1; i >= 0; i--)
            {
                cancel.ThrowIfCancellationRequested();
                Prepend(records[i]);
            }
        }

        private byte[] Read(string path, int limit)
        {
            CheckParents(Path.GetDirectoryName(path)!);
            if (!Present(path, false)) throw new IOException("贴图文件已变化，请重新检查。");
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length < 1 || file.Length > limit) throw new InvalidDataException("贴图文件为空或超出大小限制。");
            byte[] bytes = new byte[(int)file.Length];
            for (int offset = 0; offset < bytes.Length; offset += 65536)
            {
                cancel.ThrowIfCancellationRequested();
                file.ReadExactly(bytes.AsSpan(offset, Math.Min(bytes.Length - offset, 65536)));
            }
            if (file.ReadByte() != -1) throw new IOException("贴图文件已变化，请重新检查。");
            return bytes;
        }

        private void ReadOpen(Guid id, bool automatic, Dictionary<string, string> files)
        {
            var bodies = files.Keys.Where(k => k is not (".json" or ".ink")).ToArray();
            if (bodies.Length != 1) throw new InvalidDataException("每张桌面贴图必须有且只有一份内容文件。");
            string ext = bodies[0];
            byte[] metadata = Read(files[".json"], 4096);
            byte[]? ink = files.TryGetValue(".ink", out var path) ? Read(path, MaxInkBytes) : null;
            byte[] body = Read(files[ext], ext switch
            {
                ".png" => 144 << 20, ".gif" => 32 << 20, ".files" => MaxCardBytes, ".text" => TextLimit * 3,
                _ => throw new InvalidDataException("未知贴图类型。")
            });
            if (ext == ".png") DecodeLegacyPhoto(body);
            if (ext == ".gif") CheckLegacyGif(body, null, cancel);
            var layout = ReadLayout(metadata);
            // Closed snapshots must always reopen visibly. An existing desktop
            // session may have intentionally hidden a group; preserve that bit.
            var visible = layout.GroupHidden ? JsonSerializer.SerializeToUtf8Bytes(layout with { GroupHidden = false }) : metadata;
            string? text = ext == ".text" ? CheckedText(StrictUtf8.GetString(body)) : null;
            if (text?.Contains('\0') == true) throw new InvalidDataException("文字贴图包含无效字符。");
            string[]? card = ext != ".files" ? null : JsonSerializer.Deserialize<string[]>(body)
                ?? throw new InvalidDataException("文件贴图内容为空。");
            var record = new ReopenData(ext is ".png" or ".gif" ? body : null, ext == ".gif", text, card, visible, ink);
            ValidateReopenData(record);
            if (card != null && ConvertFileCard(record).Text is string paths)
            {
                ext = ".text";
                body = StrictUtf8.GetBytes(paths);
                metadata = JsonSerializer.SerializeToUtf8Bytes(layout with { Selected = 0 });
            }
            StageOpen(id, automatic, ext, body, metadata, ink);
        }

        private static Layout ReadLayout(byte[] bytes) =>
            JsonSerializer.Deserialize<Layout>(bytes, ReopenJson) ?? throw new InvalidDataException("贴图布局为空。");

        private ReopenData ConvertFileCard(ReopenData record)
        {
            var files = record.Files!;
            if (files.Length is 0 or > 4096 || files.Any(p => p is not { Length: > 0 and <= 32767 } ||
                p.Any(char.IsControl))) throw new InvalidDataException("文件贴图路径无效。");
            // These are labels only. Never probe, resolve, copy or open the paths.
            if (files.All(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\", StringComparison.Ordinal) &&
                !p.StartsWith("//", StringComparison.Ordinal) &&
                !p.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(s => s is "." or "..") &&
                (!OperatingSystem.IsWindows() || p.Length >= 3 && p[1] == ':' && p.AsSpan(2).IndexOfAny(":*?\"<>|") < 0)))
                return record;
            ValidateReopenData(record);
            var placement = ReadLayout(record.Placement) with { Selected = 0 };
            converted++;
            return record with { Text = CheckedText(string.Join(Environment.NewLine, files)), Files = null,
                Placement = JsonSerializer.SerializeToUtf8Bytes(placement) };
        }

        internal void StageOpen(Guid id, bool automatic, string extension, byte[] content, byte[] metadata, byte[]? ink)
        {
            if (metadata.Length > 4096) throw new InvalidDataException("贴图布局文件过大。");
            string folder = Path.Combine(draft.Staging, automatic ? Automatic : Manual);
            Directory.CreateDirectory(folder);
            CheckParents(folder);
            void Put(string suffix, byte[] bytes)
            {
                cancel.ThrowIfCancellationRequested();
                using var output = File.Open(Path.Combine(folder, id.ToString("N") + suffix),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(bytes);
                output.Flush(true);
            }
            Put(extension, content);
            if (ink != null) Put(".ink", ink);
            Put(".json", metadata);
            if (automatic) auto++;
            open++;
        }

        internal void Prepend(ReopenData item)
        {
            if (queue == null)
            {
                try { queue = ClosedPinStore.Load(data); }
                catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    throw new IOException("本机最近关闭的贴图无法安全合并。已保留原队列，可取消勾选贴图后再迁移其他资料。", error);
                }
                prior = queue.Count;
            }
            if (queue.Any(existing => SameClosedPin(existing, item))) { duplicate++; return; }
            queue.Insert(0, item);
            if (!ClosedPinStore.Fits(queue)) { queue.RemoveAt(0); skipped++; }
        }

        internal (int Open, string Notice) Finish()
        {
            cancel.ThrowIfCancellationRequested();
            if (enabled == true && !PinSessionSettings.ForImport(data, draft.Staging).RestoreSession)
                throw new IOException("贴图会话恢复设置已变化，请重新检查。");
            var notice = new List<string>();
            if (auto > 0) notice.Add($"其中 {auto} 张为自动恢复贴图。");
            if (enabled == false) notice.Add("迁移后贴图会话恢复为关闭，跳过自动副本及最近关闭记录，本机队列保留。");
            if (conflicts > 0) notice.Add($"跳过 {conflicts} 张同编号贴图，优先保留本机内容。");
            if (incomplete > 0) notice.Add($"另有 {incomplete} 张缺少布局的贴图未导入。");
            if (queue != null)
            {
                int added = queue.Count - prior;
                if (added > 0) ClosedPinStore.Save(draft.Staging, queue);
                notice.Add($"最近关闭记录新增 {added} 条，保留本机 {prior} 条。Ctrl+3 优先恢复本机贴图。");
            }
            if (duplicate > 0) notice.Add($"跳过 {duplicate} 条重复记录。");
            if (skipped > 0) notice.Add($"另有 {skipped} 条超出容量或格式限制，仍保留在来源资料中。");
            if (converted > 0) notice.Add($"检测到 {converted} 张文件贴图包含异系统或不可用路径，按纯文字处理，不会访问原文件。");
            return (open, string.Join("", notice));
        }
    }
}
