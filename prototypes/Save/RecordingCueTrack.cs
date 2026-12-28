using Avalonia;
using FlyPin.Core;

namespace FlyPin.Desktop;

// A click lasts half a second and a shortcut 1.25 s at the recorder's 12 fps.
// Store only rendered changes. Scheduling the clean layer now also covers an
// interrupted recording that never receives another UI timer tick.
internal sealed class RecordingCueTrack(string session, PixelSize size, Func<byte[]> blank)
{
    private readonly RecordingInkTimeline timeline = new(session, blank);
    private byte[]? baseLayer, transparent;
    private PixelPoint? point;
    private bool secondary, attached;
    private int pointEnd, keyEnd;
    private string? key;
    internal bool HasInk => timeline.HasInk;

    internal void Attach()
    {
        timeline.Attach();
        attached = true;
        if (point != null || key != null) Render(0, baseLayer, point, secondary, pointEnd, key, keyEnd);
    }

    internal void Publish(int frame, byte[] layer)
    {
        if (attached && (frame < pointEnd || frame < keyEnd))
            Render(frame, layer, point, secondary, pointEnd, key, keyEnd);
        else timeline.Publish(frame, layer);
        baseLayer = layer;
    }

    internal void Insert(int frame, PixelPoint? click, bool right, string? shortcut)
    {
        if (click == null && shortcut == null) return;
        var nextPoint = click ?? point;
        bool nextRight = click == null ? secondary : right;
        string? nextKey = shortcut ?? key;
        int p = click != null ? checked(frame + 6) : pointEnd;
        int k = shortcut != null ? checked(frame + 15) : keyEnd;
        if (attached) Render(frame, baseLayer, nextPoint, nextRight, p, nextKey, k);
        (point, secondary, pointEnd, key, keyEnd) = (nextPoint, nextRight, p, nextKey, k);
    }

    private void Render(int frame, byte[]? layer, PixelPoint? click, bool right, int clickEnd,
        string? text, int textEnd)
    {
        var snapshots = new List<(int, byte[])>(3);
        foreach (int f in new[] { frame, clickEnd, textEnd }.Where(f => f >= frame).Distinct().Order())
        {
            var at = f < clickEnd ? click : null;
            string? label = f < textEnd ? text : null;
            byte[] data = at == null && label == null
                ? layer ?? (transparent ??= blank())
                : RecordingCuePainter.Paint(size.Width, size.Height, layer, at, right, label);
            snapshots.Add((f, data));
        }
        timeline.Project(frame, snapshots);
    }

    internal void Pause(int frames)
    {
        // The final projected layer always has just the persistent drawing.
        timeline.Pause(frames);
        point = null;
        key = null;
        pointEnd = keyEnd = 0;
    }

    internal void RemoveWrittenFiles() => timeline.RemoveWrittenFiles();
}
