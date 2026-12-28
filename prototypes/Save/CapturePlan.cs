using System.Text.Json;
using Avalonia;
using Avalonia.Input;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed record CapturePlan(int Placement = 0, int X = 0, int Y = 0, int Width = 640, int Height = 480,
    bool LockRatio = false, decimal Seconds = 3)
{
    private const string FileName = "capture-setup.json";

    internal CapturePlan Validate()
    {
        CaptureDelay.Validate(Seconds);
        if (Placement is < 0 or > 2)
            throw new InvalidDataException("请选择初始选区类型。");
        if (Width is < 2 or > 32768 || Height is < 2 or > 32768 || (long)Width*Height > 32000000)
            throw new InvalidDataException("宽高应在 2 到 32768 之间，总计不超过 3200 万像素。");
        if (X is < -32768 or > 32768 || Y is < -32768 or > 32768)
            throw new InvalidDataException("坐标应在 -32768 到 32768 之间。");
        return this;
    }

    internal static CapturePlan Read(string data)
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(data,FileName));
            if (input.Length > 4096) throw new InvalidDataException();
            return (JsonSerializer.Deserialize<CapturePlan>(input) ?? throw new InvalidDataException()).Validate();
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        var old = HistorySettings.LegacyElement(data,"CaptureSetup");
        int Number(string key,int fallback = 0) => (int?)old?.Element(key) ?? fallback;
        decimal delay = old?.Element("DelaySeconds") is { Value.Length: > 0 } field
            ? CaptureDelay.Parse(field.Value) : DelayedCapture.DefaultSeconds(data);
        return new CapturePlan(Number("Placement"),Number("X"),Number("Y"),Number("Width",640),
            Number("Height",480),(bool?)old?.Element("LockRatio") ?? false,delay).Validate();
    }

    internal void Write(string data)
    {
        Validate();
        Directory.CreateDirectory(data);
        string path = Path.Combine(data,FileName), temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    // Windows and X11 can capture a contiguous rectangle spanning monitors.
    // A portal's coordinate system is local to the image the user authorizes.
    internal PixelRect Source(PixelRect[] displays, int current, string backend)
    {
        if (Placement != 2 || backend == "portal") return displays[current];
        if (backend == "mac")
        {
            foreach (var screen in displays)
                if (screen.Contains(new PixelPoint(X,Y))) return screen;
        }
        else
        {
            var box = new PixelRect(X,Y,Width,Height);
            foreach (var screen in displays)
                if (screen.Contains(box)) return screen;
            var all = DesktopCapture.Combined(displays);
            var space = new RegionSpace(all,all.Size,displays,backend);
            if (space.Local(new RegionEntry("",box)) != null) return all;
        }
        throw new IOException("选区超出屏幕或包含屏幕之间的空隙，请核对坐标。");
    }

    internal PixelRect Initial(PixelRect area, PixelSize frame, PixelPoint? pointer, string backend)
    {
        if (Width > frame.Width || Height > frame.Height) throw new IOException("选区尺寸超出截图范围。");
        var map = area.TransformTo(frame);
        if (Placement == 1)
        {
            if (pointer == null && backend != "portal") throw new IOException("无法获取鼠标位置，请使用指定坐标。");
            int cx = pointer is { } p ? map.ClipX(p.X) : frame.Width/2;
            int cy = pointer is { } q ? map.ClipY(q.Y) : frame.Height/2;
            return new(Math.Clamp(cx-Width/2,0,frame.Width-Width),Math.Clamp(cy-Height/2,0,frame.Height-Height),Width,Height);
        }
        int x = backend == "portal" ? X : map.X(X);
        int y = backend == "portal" ? Y : map.Y(Y);
        if (x < 0 || y < 0 || x > frame.Width-Width || y > frame.Height-Height)
            throw new IOException("所填区域包含截图外的位置，请核对坐标和尺寸。");
        return new(x,y,Width,Height);
    }

    private static PixelExtent Extent(PixelSize size) => new(size.Width, size.Height);

    internal static PixelRect Drag(PixelRect r, PixelSize frame, int dx, int dy, int horizontal, int vertical, PixelSize? ratio) =>
        SelectionGeometry.Drag(r.Box(), Extent(frame), dx, dy, horizontal, vertical,
            ratio is PixelSize size ? Extent(size) : null).Rect();

    internal static PixelRect Resize(PixelRect before, PixelRect candidate, PixelSize frame, Key edge, PixelSize ratio) =>
        SelectionGeometry.Resize(before.Box(), candidate.Box(), Extent(frame), edge switch
        {
            Key.Left => SelectionEdge.Left,
            Key.Right => SelectionEdge.Right,
            Key.Up => SelectionEdge.Up,
            Key.Down => SelectionEdge.Down,
            _ => throw new ArgumentOutOfRangeException(nameof(edge))
        }, Extent(ratio)).Rect();
}
