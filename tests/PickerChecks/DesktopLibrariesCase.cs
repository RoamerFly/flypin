using System.IO.Compression;
using FlyPin.Core;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task<string> CheckDesktopLibraries(string directory, CancellationToken stop) => Task.Run(() =>
    {
        string zip = Environment.GetEnvironmentVariable("FLYPIN_FIXTURE_ZIP")
            ?? throw new IOException("Supply a Windows desktop portable ZIP");
        string root = Path.Combine(directory, "依赖校验 " + Guid.NewGuid().ToString("N"));
        ZipFile.ExtractToDirectory(zip, root);
        const string library = "zxing.dll";
        using (var file = File.Open(Path.Combine(root, library), FileMode.Open, FileAccess.ReadWrite))
        {
            if (file.ReadByte() != 'M') throw new IOException("Missing original barcode library");
            file.Position = 0;
            file.WriteByte(0); // Break the PE header without changing the package's recorded size.
        }
        var result = RuntimeRepair.ScanDesktop(root, stop);
        if (!result.RequiresFullPackage || !result.Application.SequenceEqual([library]) ||
            result.Damaged.Length != 0 || result.Unlisted.Length != 0)
            throw new IOException("Incorrect recovery advice for same-size corruption: " +
                string.Join(", ", result.Application.Concat(result.Damaged).Concat(result.Unlisted)));
        return "Corrupt zxing.dll detected at original size, full-package recovery required";
    }, stop);
}
