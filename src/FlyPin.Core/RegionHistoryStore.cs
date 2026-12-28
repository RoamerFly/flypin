using System.Globalization;

namespace FlyPin.Core;

public readonly record struct StoredRegion(PixelBox Rect, string Scope = "", string? Shape = null);

// Version is encoded in the filename. The legacy file is always read-only.
public sealed class RegionHistoryStore(string data, bool boundsOnly = false)
{
    public const string FileName = "capture-regions-v2.txt";
    private const int MaxBytes = 20_000_000;
    private const int MaxShape = ShapeData.MaxText;

    private static string Format(StoredRegion entry)
    {
        var r = entry.Rect;
        var line = FormattableString.Invariant($"{r.X},{r.Y},{r.Width},{r.Height}");
        if (entry.Scope.Length != 0 || entry.Shape != null) line += "," + entry.Scope;
        if (entry.Shape != null) line += "," + entry.Shape;
        return line;
    }

    private bool Valid(StoredRegion entry)
    {
        var r = entry.Rect;
        return r.Width >= 2 && r.Height >= 2 && (long)r.X + r.Width <= int.MaxValue &&
            (long)r.Y + r.Height <= int.MaxValue && entry.Scope is { Length: <= 140 } &&
            !entry.Scope.Contains('\uFFFD') && entry.Scope.AsSpan().IndexOfAny(',', '\r', '\n') < 0 &&
            (entry.Shape is not string shape ||
                (shape.Length is > 0 and <= MaxShape && shape.AsSpan().IndexOfAny(',', '\r', '\n') < 0 &&
                 ShapeData.IsValid(shape)));
    }

    private StoredRegion? Parse(string line, bool legacy)
    {
        if (line.Length > 180 + MaxShape) return null;
        string[] fields = line.Split(',', 7);
        if (fields.Length != 4 && (legacy || fields.Length is not (5 or 6))) return null;
        bool Number(int n, out int value) =>
            int.TryParse(fields[n], NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        if (!Number(0, out int x) || !Number(1, out int y) || !Number(2, out int w) || !Number(3, out int h))
            return null;
        var entry = new StoredRegion(new(x, y, w, h), fields.Length >= 5 ? fields[4] : "",
            fields.Length == 6 ? fields[5] : null);
        if (!Valid(entry)) return null;
        // Older cross-platform builds persisted a mask. Classic R navigates
        // positions, so collapse equal boxes before enforcing the history cap.
        return boundsOnly ? entry with { Shape = null } : entry;
    }

    private static FileStream? Open(string path)
    {
        try { return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public IEnumerable<StoredRegion> Read(int limit) => Entries(limit, replacing: false);

    private IEnumerable<StoredRegion> Entries(int limit, bool replacing)
    {
        if (limit <= 0) yield break;
        var current = Open(Path.Combine(data, FileName));
        using var file = current ?? Open(Path.Combine(data, "capture-regions.txt"));
        if (file == null) yield break;
        if (file.Length > MaxBytes) throw new IOException("历史选区文件过大。");
        using var input = new StreamReader(file);
        var seen = new HashSet<StoredRegion>();
        // Read usable rows even after a bad line. Before replacing v2, check the
        // entire source so a lower limit cannot silently discard unknown records.
        bool protect = replacing && current != null;
        while ((protect || seen.Count < limit) && input.ReadLine() is string line)
        {
            if (Parse(line, current == null) is not { } entry)
            {
                if (protect) throw new InvalidDataException("历史选区含有损坏或不支持的记录，已保留原文件。");
                continue;
            }
            if (seen.Count < limit && seen.Add(entry)) yield return entry;
        }
    }

    // Merge in one pass into a fresh migration draft. Preserve the local order
    // and decline to replace an unrecognized local v2 format.
    public int MergeInto(string source, string staging)
    {
        var existing = Entries(99_999, replacing: true).ToList();
        var seen = existing.ToHashSet();
        var additions = new RegionHistoryStore(source).Entries(99_999, replacing: true)
            .Where(seen.Add).ToList();
        if (additions.Count == 0) return 0;
        using var file = File.Open(Path.Combine(staging, FileName), FileMode.CreateNew, FileAccess.Write);
        using var output = new StreamWriter(file);
        foreach (var entry in existing.Concat(additions)) output.WriteLine(Format(entry));
        output.Flush();
        if (file.Length > MaxBytes || seen.Count > 99_999)
            throw new IOException("合并后的历史选区过多，请先整理历史记录。");
        return additions.Count;
    }

    // Hold the same writer lock used by the retention settings while updating.
    public void Remember(StoredRegion latest, int limit)
    {
        if (limit <= 0) return;
        if (!Valid(latest) || Format(latest).Length > 180 + MaxShape)
            throw new InvalidDataException("选区坐标或形状无效。");
        Replace(boundsOnly ? latest with { Shape = null } : latest, limit);
    }

    // Explicit clear writes an empty v2 file to suppress later legacy imports.
    public void Clear() => Replace(null, 0);

    private void Replace(StoredRegion? latest, int limit)
    {
        Directory.CreateDirectory(data);
        var path = Path.Combine(data, FileName);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new StreamWriter(temp))
            {
                if (latest is { } first)
                {
                    var head = Format(first);
                    output.WriteLine(head);
                    long bytes = output.Encoding.GetByteCount(head) + output.NewLine.Length;
                    int remaining = limit - 1;
                    foreach (var item in Entries(limit, replacing: true))
                    {
                        if (remaining == 0 || item == first) continue;
                        var line = Format(item);
                        bytes += output.Encoding.GetByteCount(line) + output.NewLine.Length;
                        if (bytes <= MaxBytes) output.WriteLine(line);
                        remaining--;
                    }
                }
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
