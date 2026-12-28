using Avalonia;
using Tmds.DBus.Protocol;

namespace FlyPin.Desktop;

internal sealed partial class WindowCast
{
    private const string RemoteDesktop = "org.freedesktop.portal.RemoteDesktop";
    private bool requestWheel;
    private PixelSize? wheelSize;
    internal bool CanScroll => wheelSize.HasValue && !Revoked.IsCancellationRequested;

    internal static PixelSize? ReadWheelSize(IReadOnlyDictionary<string,VariantValue> properties)
    {
        if (!properties.TryGetValue("logical_size", out var pair) && !properties.TryGetValue("size", out pair))
            return null;
        if (pair.Type != VariantValueType.Struct || pair.Count != 2 ||
            pair.GetItem(0).Type != VariantValueType.Int32 || pair.GetItem(1).Type != VariantValueType.Int32)
            return null;
        int w = pair.GetItem(0).GetInt32(), h = pair.GetItem(1).GetInt32();
        return w is > 0 and <= 65536 && h is > 0 and <= 65536 ? new PixelSize(w, h) : null;
    }

    private MessageBuffer PointerMessage(bool position, double x, double y, bool horizontal, int direction)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Bus, Root, RemoteDesktop,
            position ? "NotifyPointerMotionAbsolute" : "NotifyPointerAxisDiscrete",
            position ? "oa{sv}udd" : "oa{sv}ui");
        writer.WriteObjectPath(session!);
        writer.WriteDictionary(new Dictionary<string, VariantValue>());
        if (position)
        {
            writer.WriteUInt32(node);
            writer.WriteDouble(x);
            writer.WriteDouble(y);
        }
        else
        {
            writer.WriteUInt32(horizontal ? 1u : 0u);
            writer.WriteInt32(direction);
        }
        return writer.CreateMessage();
    }

    internal async Task ScrollStep(PixelSize frame, PixelRect region, bool horizontal, int direction,
        CancellationToken cancel)
    {
        if (session == null || wheelSize is not PixelSize size || direction is not (1 or -1))
            throw new IOException("共享窗口未授予自动滚动权限。");
        var point = ScrollDriver.Center(new PixelRect(size), frame, region);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel, Revoked);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var token = timeout.Token;
        token.ThrowIfCancellationRequested();
        await connection.CallMethodAsync(PointerMessage(true, point.X, point.Y, horizontal, direction)).WaitAsync(token);
        token.ThrowIfCancellationRequested();
        await connection.CallMethodAsync(PointerMessage(false, point.X, point.Y, horizontal, direction)).WaitAsync(token);
    }
}
