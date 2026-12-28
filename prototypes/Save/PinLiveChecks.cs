using Avalonia;
using Avalonia.Input;
using SkiaSharp;
using System.Text;

namespace FlyPin.Desktop;

internal static partial class DesktopCapture
{
    internal static SnapWindow? FindBoundFixture(string id)
    {
        if (!OperatingSystem.IsWindows() || !Guid.TryParseExact(id,"N",out _)) throw new IOException("A unique Windows fixture is required");
        var clients = new Dictionary<int,SnapWindow>();
        WindowsBoxes(clients);
        var label = new StringBuilder(140);
        foreach (var window in clients.Values)
        {
            if (GetWindowText(window.Handle,label,label.Capacity) > 0 && label.ToString() == "FlyPinFixture-" + id)
                return window;
        }
        return null;
    }
}

public partial class SaveWindow
{
    private async Task VerifyBoundPin(string folder)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var log = new StreamWriter(Path.Combine(folder,"bound-pin.txt")) { AutoFlush = true };
        string id = Environment.GetEnvironmentVariable("FLYPIN_LIVE_FIXTURE") ?? "";
        void Check(bool passed,string label)
        {
            log.WriteLine((passed ? "PASS " : "FAIL ")+label);
            if (!passed) throw new IOException(label);
        }
        Hide();
        SnapWindow? snapshot;
        while ((snapshot=DesktopCapture.FindBoundFixture(id)) == null) await Task.Delay(30,limit.Token);
        var found = snapshot.Value;
        var rect = found.Bounds;
        var scene = await SnapTargets.Read(rect,rect.Size,limit.Token,false);
        var point = new PixelPoint(rect.Width/2,rect.Height/2);
        using var pixels = new SKBitmap(rect.Width,rect.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.White);
        var selection = scene.Hit(pixels,point) ?? throw new IOException("Fixture did not snap");
        var hit = scene.LiveTarget(point,selection) ?? throw new IOException("No trusted client");
        Check(hit.Window.Handle == found.Handle && hit.Window.Process == found.ProcessId &&
            hit.Window.Thread != 0 && selection == new PixelRect(rect.Size),"native hit retains exact HWND, PID, thread and rectangle");
        Check(scene.LiveTarget(point,new PixelRect(-1,0,rect.Width,rect.Height)) == null,"out-of-window selection refused");
        var anchor = new ReviewAnchor(rect,rect.Size,selection,ReviewAnchor.CurrentBackend) { ActiveWindow = hit };
        ConfigureWorkbench();
        LoadSelection(pixels,null,[],null,anchor);
        Check(CurrentReviewAnchor()?.ActiveWindow == hit && anchor.Xml().Elements().All(x =>
            x.Name.LocalName is "CaptureSource" or "Display" or "Frame" or "Selection" or "Area"),
            "workbench receives the in-memory target, history omits it");
        File.WriteAllText(Path.Combine(folder,"move"),"");
        while (DesktopCapture.FindBoundFixture(id)?.Bounds == rect) await Task.Delay(30,limit.Token);
        var follow = ShareWindowPin(anchor:CurrentReviewAnchor());
        while (!follow.IsCompleted && !pins.Any(p=>p.IsLive)) await Task.Delay(40,limit.Token);
        if (follow.IsCompleted) { await follow; throw new IOException("Could not follow fixture"); }
        var pin = pins.Single();
        Check(pin.MatchesLiveSource && pin.SnapshotSize == selection.Size,"moved client matched without chooser or new rectangle");
        pin.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.F });
        await follow.WaitAsync(limit.Token);
        Check(!pin.IsLive && pin.SnapshotSize == selection.Size,"freeze stops the stream and preserves the image");
        pin.Close();
        File.WriteAllText(Path.Combine(folder,"retire"),"");
        while (DesktopCapture.FindBoundFixture(id) != null) await Task.Delay(30,limit.Token);
        bool rejected = false;
        try { await ShareWindowPin(anchor:CurrentReviewAnchor()).WaitAsync(limit.Token); }
        catch (IOException) { rejected = true; }
        Check(rejected && pins.Count==0,"retired window cannot be replaced by a similarly placed client");
    }
}
