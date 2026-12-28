using Avalonia;
using System.Xml.Linq;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // The private-desktop driver owns the external fixture. This check reads
    // native geometry only, never desktop pixels or a user's stored files.
    private async Task CheckWindowRetake(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!OperatingSystem.IsWindows() || Portable.Data != Path.Combine(folder,"env","data"))
            throw new IOException("Fresh Windows profile required");
        string id = Environment.GetEnvironmentVariable("FLYPIN_LIVE_FIXTURE") ?? "";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var log = new StreamWriter(Path.Combine(folder,"window-retake.txt")) { AutoFlush = true };
        void Check(bool ok,string name)
        {
            log.WriteLine((ok ? "PASS " : "FAIL ")+name);
            if (!ok) throw new IOException(name);
        }
        async Task Step(string command)
        {
            File.WriteAllText(Path.Combine(folder,command),"");
            while (!File.Exists(Path.Combine(folder,command+".done"))) await Task.Delay(20,token);
        }
        Hide();
        SnapWindow? initial;
        while ((initial=DesktopCapture.FindBoundFixture(id))==null) await Task.Delay(25,token);
        var desktop = new PixelRect(0,0,800,600);
        var first = initial.Value.Bounds;
        var crop = new PixelRect(first.X + 20,first.Y + 30,120,60);
        var scene = await SnapTargets.Read(desktop,desktop.Size,token,false);
        var reference = scene.LiveTarget(crop.Position,crop) ?? throw new IOException("Source client not found");
        var anchor = new ReviewAnchor(desktop,desktop.Size,crop,ReviewAnchor.CurrentBackend) {ActiveWindow=reference};
        var saved = ReviewAnchor.Read(new XElement("ReviewInfo",anchor.Xml()),[desktop]);
        bool rejected = false;
        try { saved.Resolve([desktop]); }
        catch (IOException) { rejected = true; }
        Check(rejected && saved.ActiveWindow == null,"F05-18 archive cannot authorize a window or use stale coordinates");
        var shot = new ReviewCapture(null,anchor);
        async Task Blocked(string command,string message)
        {
            await Step(command);
            try { await shot.CheckWindow([desktop],false,token); }
            catch (IOException error)
            {
                Check(error.Message.Contains(message),"F05-18 "+command+" stops capture ("+error.Message+")");
                return;
            }
            throw new IOException(command+" should have stopped capture");
        }
        await Step("move");
        await shot.CheckWindow([desktop],false,token);
        await shot.CheckWindow([desktop],true,token);
        Check(shot.Fixed?.Selection == new PixelRect(200,260,120,60),"F05-18 moved client preserves offset and size");
        await Step("shift");
        rejected = false;
        try { await shot.CheckWindow([desktop],true,token); }
        catch (IOException e) when (e.Message.Contains("移动")) { rejected=true; }
        Check(rejected,"F05-18 reject motion between frame reads");
        await shot.CheckWindow([desktop],false,token);
        await Blocked("cover","遮挡");
        await Blocked("resize","尺寸");
        await Blocked("minimize","恢复");
        await Blocked("retire","恢复");
    }
}
