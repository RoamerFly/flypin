using System.Globalization;
using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

// A normal Windows/X11 desktop uses absolute pixels. Scaled frames and portals
// require the same capture geometry before a local pixel rectangle is meaningful.
internal sealed record RegionSpace(PixelRect Area, PixelSize Frame, PixelRect[] Displays, string Backend)
{
    private bool Absolute => Backend is "win" or "x11" && Area.Size == Frame;
    private string Scope => Absolute ? "" : FormattableString.Invariant(
        $"{Backend}:{Area.X}:{Area.Y}:{Area.Width}:{Area.Height}:{Frame.Width}:{Frame.Height}");

    internal RegionEntry Entry(PixelRect local) => new(Scope, Absolute
        ? new PixelRect(checked(Area.X + local.X), checked(Area.Y + local.Y), local.Width, local.Height) : local);

    internal PixelRect? Local(RegionEntry entry)
    {
        if (entry.Scope != Scope)
        {
            // Older portal records included the primary monitor as a placeholder.
            // Only restore a preview (R) on an equal-sized authorized image.
            if (Backend!="portal") return null;
            var parts = entry.Scope.Split(':');
            if (parts.Length!=7 || parts[0]!="portal" ||
                parts.Skip(1).Any(s => !int.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out _)) ||
                parts[5]!=Frame.Width.ToString(CultureInfo.InvariantCulture) ||
                parts[6]!=Frame.Height.ToString(CultureInfo.InvariantCulture)) return null;
        }
        var r = entry.Rect;
        long x = (long)r.X - (Absolute ? Area.X : 0), y = (long)r.Y - (Absolute ? Area.Y : 0);
        if (x < 0 || y < 0 || x + r.Width > Frame.Width || y + r.Height > Frame.Height) return null;
        if (Absolute && !Displays.Any(d => d.Contains(r)) && !Covered(r)) return null;
        if (Backend == "mac" && Displays.Length > 1 && !Displays.Contains(Area) &&
            !r.Box().CoveredBy(Displays.Select(m => MacPointer.DisplayPixels(Area,Frame,m).Box()).ToArray()))
            return null;
        return new PixelRect((int)x, (int)y, r.Width, r.Height);
    }

    private bool Covered(PixelRect r) => r.Box().CoveredBy(Displays.Select(d => d.Box()).ToArray());
}

internal readonly record struct RegionEntry(string Scope, PixelRect Rect)
{
    internal StoredRegion Stored => new(Rect.Box(), Scope);
    internal static RegionEntry From(StoredRegion item) => new(item.Scope, item.Rect.Rect());
}

internal sealed record RegionHistory(PixelRect[] Areas, string? Notice)
{
    internal const string FileName = RegionHistoryStore.FileName;

    private static RegionHistoryStore Store(string data) => new(data, boundsOnly: true);

    internal static RegionHistory Load(string data, RegionSpace space)
    {
        try
        {
            int limit = HistorySettings.Read(data, regions: true);
            if (limit == 0) return new([], "历史选区已关闭");
            var areas = new List<PixelRect>();
            foreach (var entry in Store(data).Read(limit).Select(RegionEntry.From))
                if (space.Local(entry) is PixelRect area) areas.Add(area);
            return new(areas.ToArray(), areas.Count == 0 ? "当前屏幕没有可用的历史选区" : null);
        }
        catch (Exception ex) { return new([], "无法读取历史选区。" + ex.Message); }
    }

    internal static async Task Remember(string data, RegionEntry? entry)
    {
        if (entry is { } value && (value.Rect.Width < 2 || value.Rect.Height < 2 ||
            HistorySettings.Read(data, regions: true) == 0)) return;
        Directory.CreateDirectory(data);
        using var writer = await LegacyReview.RegionWriter(data);
        var store = Store(data);
        if (entry is { } latest) store.Remember(latest.Stored, HistorySettings.Read(data, regions: true));
        else store.Clear();
    }
}

internal sealed partial record LegacyReview
{
    internal static Task<FileStream> RegionWriter(string data) =>
        AcquireWriter(System.IO.Path.Combine(data, "capture-regions"), CancellationToken.None);
}
