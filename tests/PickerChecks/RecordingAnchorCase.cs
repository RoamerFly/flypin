#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Windows requires a genuine client, thread and DPI proof. Reuse the
    // baseline fixture only as a window owner. Never launch a recorder, read
    // desktop pixels, register keys or open audio/video devices.
    internal async Task CheckRecordingAnchor(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow != this || Portable.Data != Path.Combine(Root,"env","data") || canReactivate ||
            tray != null || IsVisible || registered.Count != 0 || source != null || DesktopCapture.UsesPortal)
            throw new IOException("Expected an isolated non-portal workbench");
        string[] all = ["move","stale","start"];
        var parts = Environment.GetEnvironmentVariable("FLYPIN_RECORDING_ANCHOR")?.Split(',') ?? all;
        if (parts.Except(all).Any() || parts.Distinct().Count() != parts.Length)
            throw new ArgumentException("Unknown recording anchor route");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string folder = Path.Combine(Root,"retake-fixture");
        using var child = OperatingSystem.IsWindows() ? StartBaselineChild(folder,"window-fixture") : null;
        try
        {
            async Task<SnapWindow> WaitForClient(Func<SnapWindow,bool> accept)
            {
                while (!child!.HasExited)
                {
                    await Task.Delay(24,deadline.Token);
                    if (!File.Exists(Path.Combine(folder,"ready"))) continue;
                    var clients = new Dictionary<int,SnapWindow>();
                    DesktopCapture.WindowsBoxes(clients);
                    foreach (var row in clients.Values)
                        if (row.ProcessId == child.Id && row.Bounds.Width >= 230 && row.Bounds.Height >= 148 &&
                            accept(row)) return row;
                }
                throw new IOException("Missing recording fixture");
            }
            var first = child != null ? await WaitForClient(_ => true)
                : new SnapWindow(101,checked((uint)Environment.ProcessId+1),new(-540,210,360,232));
            var area = new PixelRect(first.Bounds.X-280,first.Bounds.Y-130,1600,980);
            bool mac = OperatingSystem.IsMacOS();
            int factor = mac ? 2 : 1;
            PixelRect[] displays = mac ? [area] : [new(area.X-820,area.Y,820,980),area];
            var desktop = DesktopCapture.Combined(displays);
            var frame = new PixelSize(desktop.Width*factor,desktop.Height*factor);
            var preview = new PixelSize(area.Width*factor,area.Height*factor);
            var original = new PixelRect(328*factor,165*factor,132*factor,80*factor);
            var initial = new PixelRect(original.X+area.X-desktop.X,original.Y,original.Width,original.Height);
            var hit = LivePinTarget.FromHit(first,desktop.TransformTo(frame),initial)
                ?? throw new IOException("Fixture has no window proof");
            var anchor = new ReviewAnchor(desktop,frame,initial,ReviewAnchor.CurrentBackend) { ActiveWindow = hit };
            SnapTargets Scene(SnapWindow client, bool covered = false)
            {
                var boxes = new List<SnapBox>();
                if (covered) boxes.Add(new(-1,new(client.Bounds.X+54,client.Bounds.Y+40,22,18)));
                int index = boxes.Count;
                boxes.Add(new(-1,client.Bounds));
                return new SnapTargets(boxes,desktop,frame,false,new Dictionary<int,SnapWindow> { [index] = client });
            }
            PixelRect Resolve(SnapTargets scene, PixelRect? confirmed = null) =>
                ResolveRecordingRegion(anchor,displays,area,preview,original,confirmed,scene);
            static bool Rejected(Action operation)
            {
                try { operation(); return false; }
                catch (IOException) { return true; }
            }
            var expected = new PixelRect(original.X+176*factor,original.Y+120*factor,original.Width,original.Height);
            var shifted = new PixelRect(first.Bounds.X+176,first.Bounds.Y+120,first.Bounds.Width,first.Bounds.Height);
            if (child != null) File.WriteAllText(Path.Combine(folder,"move"),"");
            var moved = child != null ? await WaitForClient(row => row.Handle == first.Handle && row.Bounds == shifted)
                : first with { Bounds = shifted };
            var clear = Scene(moved);
            var blocked = Scene(moved,true);
            var gone = new SnapTargets([],desktop,frame,false);

            if (parts.Contains("move"))
            {
                var region = Resolve(clear);
                var layout = RecordingToolbar.Layout(area,preview,region,1);
                var command = RecordingToolbar.RecordingCommand(Root,layout.Target,region,false);
                var actual = new PixelRect(shifted.X+48,shifted.Y+35,132,80);
                var box = mac ? expected : actual;
                Check(region == expected && layout.Actual == actual &&
                    layout.Placement == new PixelPoint(actual.X,actual.Bottom+12) &&
                    command.ArgumentList.Skip(2).SequenceEqual(new[] { "--region",box.X.ToString(),box.Y.ToString(),
                        box.Width.ToString(),box.Height.ToString() }),
                    "F09-04 post-options "+(mac ? "Retina" : "combined desktop")+" same client, toolbar and recorder "+box);
                using var sample = new SKBitmap(initial.Width,initial.Height);
                sample.Erase(SKColors.Coral);
                LoadSelection(sample,null,[],null,anchor);
                await pendingPreview.WaitAsync(deadline.Token);
                Check(RecordingReference(anchor).GetPixel(0,0) == SKColors.Coral,
                    "F09-04 moved reference uses the bound image, never the previous desktop under its new coordinates");
            }
            if (parts.Contains("start"))
            {
                int launches = 0, starts = 0;
                void Launch(SnapTargets scene,PixelRect accepted) { Resolve(scene,accepted); launches++; }
                void Start(SnapTargets scene,PixelRect accepted) { Resolve(scene,accepted); starts++; }
                Check(Rejected(() => Launch(clear,original)) && launches == 0,
                    "F09-04 movement after confirmation prevents worker launch");
                Launch(clear,expected);
                Check(Rejected(() => Start(clear,original)) && Rejected(() => Start(blocked,expected)) && starts == 0,
                    "F09-04 recheck at READY blocks movement and occlusion");
                Start(clear,expected);
                Check(Rejected(() => Start(gone,expected)) && Rejected(() => Start(blocked,expected)) &&
                    launches == 1 && starts == 1,"F09-04 one stationary start, no resume after loss or occlusion");
            }
            if (parts.Contains("stale"))
            {
                var replacement = Scene(moved with { ProcessId = moved.ProcessId+1 });
                Check(Resolve(clear) == expected && Rejected(() => Resolve(gone)) && Rejected(() => Resolve(replacement)) &&
                    Rejected(() => Resolve(blocked)) && Rejected(() => ResolveRecordingRegion(
                        anchor with { ActiveWindow = null, NeedsWindow = true },displays,area,preview,original,null,clear)),
                    "F09-04 missing, replaced, covered and unlinked windows cannot fall back to a desktop rectangle");
            }
            if (child != null)
            {
                File.WriteAllText(Path.Combine(folder,"end"),"");
                await child.WaitForExitAsync(deadline.Token);
                if (child.ExitCode != 0) throw new IOException("Fixture failed");
                if (parts.Contains("stale")) Check(Rejected(() => Resolve(clear)),
                    "F09-04 previously unobstructed native client cannot be reused after process exit");
            }
        }
        finally
        {
            if (child != null && !child.HasExited) { child.Kill(); await child.WaitForExitAsync(); }
        }
    }
}
#endif
