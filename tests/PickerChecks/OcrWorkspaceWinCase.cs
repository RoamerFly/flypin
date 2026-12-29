#if CLASSIC_NATIVE
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckOcrWorkspaceWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string previous = Portable.Data;
        if (PortableLaunch.Managed || app.MainWindow != this || IsVisible || tray != null || canReactivate ||
            registered.Count != 0 || source != null || previous != Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(previous).Any() || OfflineOcr.InspectWorkspaceStart != null)
            throw new IOException("OCR workspace checks require the empty isolated standalone profile");
        string[] all = ["read","table","missing"];
        var routes = Environment.GetEnvironmentVariable("FLYPIN_OCR_WORKSPACE_WIN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count() != routes.Length)
            throw new ArgumentException("Unknown or duplicate FLYPIN_OCR_WORKSPACE_WIN case");
        string fixtures = Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ?? Path.Combine("tests","fixtures","ocr");
        string env = Path.Combine(AppContext.BaseDirectory,"env"), node = Path.Combine(env,"bin","node.exe");
        string home = Path.Combine(Root,"便携 识别"), temp = Path.Combine(home,"env","temp");
        string data = Directory.CreateDirectory(Path.Combine(home,"env","data")).FullName;
        string blocker = Path.Combine(data,"temp");
        string neighbor = Directory.CreateDirectory(Path.Combine(temp,"ocr-保留")).FullName;
        string sentinel = Path.Combine(neighbor,"input.png");
        File.WriteAllText(blocker,"preserve data");
        File.WriteAllText(sentinel,"preserve neighbor");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        try
        {
            Portable.Data = data;
            foreach (string route in routes)
            {
                bool table = route == "table";
                string name = table ? "ruled.png" : "baseline.png";
                string expected = table ? "D780A7D004BC9579BF82954ADA054E4FA0769EF2572C2691DA42F1A15AECB773"
                    : "B24AAF1D07A9938CD7C5D3CA7362BAA738656E9E1E125453E8DB9E4C4A982D2E";
                byte[] bytes = File.ReadAllBytes(Path.Combine(fixtures,name));
                if (Convert.ToHexString(SHA256.HashData(bytes)) != expected) throw new IOException("Unexpected fixture "+name);
                using var image = SKImage.FromEncodedData(bytes) ?? throw new IOException("Cannot decode "+name);
                string label = "F11 OCR "+route;
                string probe = Path.Combine(home,route+".cjs");
                // Observe the actual child, leaving its OCR worker, standard output and models intact.
                File.WriteAllText(probe,"""
                    require('node:fs').writeFileSync(__filename+'.json',JSON.stringify([
                        process.execPath, process.cwd(), process.env.TEMP, process.env.TMP, require('node:os').tmpdir()
                    ]),{flag:'wx'});
                    """);
                int starts = 0;
                OfflineOcr.InspectWorkspaceStart = start =>
                {
                    var args = start.ArgumentList;
                    string folder = Path.GetDirectoryName(args[1])!;
                    Check(++starts == 1 && start.FileName == node && start.WorkingDirectory == env &&
                        !start.UseShellExecute && !start.Environment.ContainsKey("NODE_PATH") &&
                        !start.Environment.ContainsKey("NODE_OPTIONS") &&
                        args[0] == Path.Combine(env,"ocr","ocr.cjs") && Path.GetDirectoryName(folder) == temp &&
                        Path.GetFileName(folder).StartsWith("ocr-",StringComparison.Ordinal) &&
                        args[1] == Path.Combine(folder,"input.png") && File.Exists(args[1]) &&
                        (table ? args[2] == Path.Combine(folder,"cells.json") && File.Exists(args[2])
                               : args[3] == Path.Combine(folder,"original.png") && File.Exists(args[3])),
                        label+" staged only the expected input and companion in env/temp");
                    // Simulate loss of the worker after preflight and staging without touching the package.
                    if (route == "missing") args[0] = Path.Combine(home,"缺少 组件","ocr.cjs");
                    start.Environment["PATH"] = "";
                    args.Insert(0,probe);
                    args.Insert(0,"--require");
                };
                if (table)
                {
                    var result = await OfflineOcr.ReadTable(image,0,deadline.Token);
                    Check(result.Rows[1][1] == "NEW YORK",label+" packaged worker read B2");
                }
                else
                {
                    try
                    {
                        var result = await OfflineOcr.Read(image,0,deadline.Token);
                        Check(route == "read" && result == "FLYPIN 6789",label+" packaged worker read baseline");
                    }
                    catch (IOException ex) when (route == "missing" && ex.Message.StartsWith("离线识别失败",StringComparison.Ordinal))
                    {
                        Check(starts == 1,label+" unavailable worker reported after staging");
                    }
                }
                var child = JsonSerializer.Deserialize<string[]>(File.ReadAllText(probe+".json"));
                Check(starts == 1 && child != null && child.SequenceEqual([node,env,temp,temp,temp],StringComparer.OrdinalIgnoreCase),
                    label+" packaged Node reported expected executable, cwd, TEMP, TMP and os.tmpdir()");
                Check(Directory.EnumerateFileSystemEntries(temp).SequenceEqual([neighbor]) &&
                    Directory.EnumerateFileSystemEntries(neighbor).SequenceEqual([sentinel]) &&
                    Directory.EnumerateFileSystemEntries(data).SequenceEqual([blocker]) &&
                    File.ReadAllText(blocker) == "preserve data" && File.ReadAllText(sentinel) == "preserve neighbor",
                    label+" no residual OCR files, unrelated workspace and data preserved");
            }
        }
        finally
        {
            OfflineOcr.InspectWorkspaceStart = null;
            Portable.Data = previous;
        }
    }
}
#endif
