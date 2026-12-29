#if CLASSIC_NATIVE
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using CellRange = System.Drawing.Rectangle;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // 5aa87bb tests/TableSmoke.cs and tests/MergedTableSmoke.cs, before any edits.
    // The 3x3 images are the original WinForms smoke output. The existing 5x5
    // fixture has the same six spans and original C4 lines as the 1.0.1 report.
    internal async Task CheckTableLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || IsVisible || tray!=null || canReactivate || registered.Count!=0 ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Table recognition requires the isolated empty profile");
        string[] all=["ruled","unruled","merged"];
        var parts=Environment.GetEnvironmentVariable("FLYPIN_TABLE_LAYOUT")?.Split(',') ?? ["ruled","unruled"];
        if (parts.Except(all).Any() || parts.Distinct().Count()!=parts.Length)
            throw new ArgumentException("Unknown or duplicate FLYPIN_TABLE_LAYOUT case");
        var fixtures=Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ?? Path.Combine("tests","fixtures","ocr");
        string[][] cities=[["NAME","CITY","TOTAL"],["ALPHA","NEW YORK","125"],["BETA","","240"]];
        string[][] report=[
            ["REGION","SALES REPORT","","",""],
            ["","LOCAL","","EXPORT",""],
            ["","PLAN","ACTUAL","PLAN","ACTUAL"],
            ["NORTH","","FIRST\nSECOND\nTHIRD","TOTAL",""],
            ["","","125","250","375"]
        ];
        CellRange[] spans=[new(0,0,1,3),new(1,0,4,1),new(1,1,2,1),new(3,1,2,1),new(0,3,2,2),new(3,3,2,1)];
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        foreach (var part in parts)
        {
            var expectedHash=part switch
            {
                "ruled"=>"D780A7D004BC9579BF82954ADA054E4FA0769EF2572C2691DA42F1A15AECB773",
                "unruled"=>"D4818C38CE2EA2C5276220713BD1DCF2D4DBAC27BFD3395F4AE3E41158ED0A21",
                _=>"98728037D077A8893E6C8972A505F40440F1B933E161C856B7EC7F9633DBBD72"
            };
            var bytes=File.ReadAllBytes(Path.Combine(fixtures,part+".png"));
            string hash=Convert.ToHexString(SHA256.HashData(bytes));
            if (hash!=expectedHash) throw new IOException($"{part}.png unexpected fixture SHA256 {hash}");
            using var image=SKImage.FromEncodedData(bytes) ?? throw new IOException("Cannot decode "+part);
            // No precomputed cell rectangles or injected OCR answers. The production
            // reader scales the PNG, finds the cells and runs the bundled Node worker.
            var actual=await OfflineOcr.ReadTable(image,0,deadline.Token);
            var ranges=actual.Merges.Select(r=>new[]{r.X,r.Y,r.Width,r.Height}).ToArray();
            var evidence=new { sample=part, sha256=hash, image.Width, image.Height, actual.Rows, ranges };
            File.WriteAllText(Path.Combine(Root,part+".json"),JsonSerializer.Serialize(evidence));
            var expected=part=="merged" ? report : cities;
            CellRange[] merges=part=="merged" ? spans : [];
            string label="F07-13 "+part;
            if (actual.Rows.Length!=expected.Length || actual.Rows.Any(r=>r.Length!=expected[0].Length) ||
                !actual.Merges.SequenceEqual(merges))
                throw new IOException(label+" unexpected layout "+JsonSerializer.Serialize(evidence));
            for (int y=0;y<expected.Length;y++)
                for (int x=0;x<expected[y].Length;x++)
                    if (actual.Rows[y][x]!=expected[y][x])
                        throw new IOException($"{label} {(char)('A'+x)}{y+1} expected "+
                            JsonSerializer.Serialize(expected[y][x])+" got "+JsonSerializer.Serialize(actual.Rows[y][x]));
            Check(!Directory.EnumerateFileSystemEntries(Path.Combine(Portable.Data,"temp"),"ocr-*").Any(),
                label+(part=="merged"
                    ? " 25 positions, six exact spans, three header levels and three literal lines in C4"
                    : " nine positions, NEW YORK in B2, empty B3, 240 in C3 and no merges")+
                " via packaged OCR, no temporary image or layout retained");
        }
    }
}
#endif
