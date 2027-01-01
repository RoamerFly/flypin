using System.Security.Cryptography;
using FlyPin.Updates;

if (args is not [var directory]) throw new ArgumentException("Expected the temporary catalog fixture directory");
using var key = RSA.Create();
key.FromXmlString(File.ReadAllText(Path.Combine(directory, "public.xml")));
var catalog = PackageCatalog.Read(File.ReadAllBytes(Path.Combine(directory, "catalog.json")), key);
var installed = new Version(1, 0, 0);
if (catalog.Version != new Version(1, 2, 3) || catalog.MinimumVersion != installed)
    throw new InvalidDataException("Unexpected catalog or minimum version");

(string Rid, string Format, string Asset)[] expected =
[
    ("win-x64", "nsis", "FlyPin-Desktop-1.2.3-Windows-x64-installer.exe"),
    ("win-x64", "zip", "FlyPin-Desktop-1.2.3-Windows-x64-portable.zip"),
    ("osx-arm64", "dmg", "FlyPin-1.2.3-osx-arm64.dmg"),
    ("osx-arm64", "zip", "FlyPin-1.2.3-osx-arm64.zip"),
    ("osx-x64", "dmg", "FlyPin-1.2.3-osx-x64.dmg"),
    ("osx-x64", "zip", "FlyPin-1.2.3-osx-x64.zip"),
    ("linux-x64", "tar.gz", "FlyPin-1.2.3-linux-x64.tar.gz"),
    ("linux-x64", "AppImage", "FlyPin-1.2.3-linux-x64.AppImage"),
    ("linux-x64", "deb", "flypin_1.2.3-1_amd64.deb"),
    ("linux-x64", "rpm", "flypin-1.2.3-1.x86_64.rpm")
];
foreach (var (rid, format, asset) in expected)
{
    bool desktop = rid == "win-x64";
    var selected = catalog.Select(rid, format, installed, desktop);
    var action = format is "deb" or "rpm" ? UpdateAction.PackageManager : UpdateAction.Stage;
    if (selected.Asset != asset || selected.Action != action || selected.IsDesktop != desktop)
        throw new InvalidDataException($"Unexpected selection for {rid} {format}");
    Console.WriteLine($"PASS {rid} {format} {selected.Action} {selected.Asset}");
    if (!desktop) continue;
    try { catalog.Select(rid, format, installed); }
    catch (InvalidDataException) { continue; }
    throw new InvalidOperationException($"Legacy Windows client accepted desktop {format}");
}
Console.WriteLine("PASS 1.0.0 to 1.2.3, four targets, ten packages, legacy Windows rejected");
