#if CLASSIC_NATIVE
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckTableTurn(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null || canReactivate || registered.Count!=0 ||
            source!=null || testWorkbenchTableRead!=null || CaptureDialog!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated workbench with the real table recognizer");
        var parts=(Environment.GetEnvironmentVariable("FLYPIN_TABLE_TURN") ?? "left,right").Split(',');
        if (parts.Except(["left","right"]).Any() || parts.Distinct().Count()!=parts.Length)
            throw new ArgumentException("Unknown or repeated table turn");
        var folder=Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ?? Path.Combine("tests","fixtures","ocr");
        using var upright=SKBitmap.Decode(Path.Combine(folder,"ruled.png")) ?? throw new IOException("Missing ruled.png");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        var token=limit.Token;
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,token);
        Show();
        try
        {
            var command=workbenchCommands["表格转 Excel"];
            foreach (var part in parts)
            {
                // As in TextReviewCase, the case name is the button that corrects the tilt.
                // Rotate the actual input pixels, never the editor's orientation setting.
                var tilted=new SKBitmap(upright.Height,upright.Width,SKColorType.Bgra8888,SKAlphaType.Premul);
                for (int y=0;y<upright.Height;y++)
                    for (int x=0;x<upright.Width;x++)
                        if (part=="left") tilted.SetPixel(upright.Height-1-y,x,upright.GetPixel(x,y));
                        else tilted.SetPixel(y,upright.Width-1-x,upright.GetPixel(x,y));
                var pixels=tilted.Bytes;
                SetSource(tilted);
                await pendingPreview.WaitAsync(token);
                bool Unchanged()=>source==tilted && rotation==0 && !flipX && !flipY &&
                    OriginalWidth==175 && OriginalHeight==660 && tilted.Bytes.SequenceEqual(pixels);
                command.BringIntoView();
                await Wait(()=>command.IsEffectivelyVisible && command.IsEffectivelyEnabled && command.Bounds.Width>0,
                    part+" table workbench command");
                command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>OwnedWindows.OfType<OcrTableWindow>().Any(w=>w.IsVisible && w.Title!="表格识别"),
                    part+" table OCR started");
                var window=OwnedWindows.OfType<OcrTableWindow>().Single(w=>w.IsVisible);
                try
                {
                    await window.Reading.WaitAsync(token);
                    await window.CorrectTiltedTable(part,token);
                    Check(window.Owner==this && window.IsVisible && Unchanged(),
                        "F07-07 "+part+" re-recognition keeps the tilted workbench image while open");
                }
                finally { if (window.IsVisible) window.Close(); }
                await Wait(()=>IsEnabled && !OwnedWindows.Contains(window) && CaptureDialog==null,part+" close table");
                Check(Unchanged() && testWorkbenchTableRead==null &&
                    !Directory.EnumerateFileSystemEntries(Path.Combine(Portable.Data,"temp"),"ocr-*").Any(),
                    "F07-07 "+part+" byte-identical tilted source and orientation after close, no OCR remnants");
            }
        }
        finally
        {
            foreach (var window in OwnedWindows.OfType<OcrTableWindow>().ToArray()) window.Close();
            Hide();
        }
    }
}

internal sealed partial class OcrTableWindow
{
    internal async Task CorrectTiltedTable(string part,CancellationToken token)
    {
        UpdateLayout();
        var buttons=this.GetVisualDescendants().OfType<Button>().ToArray();
        var turn=buttons.Single(b=>b.Name==(part=="left" ? "ocrLeft" : "ocrRight"));
        string caption=part=="left" ? "左转 90° 重识" : "右转 90° 重识";
        if (turn.Content as string!=caption || !turn.IsEffectivelyEnabled || !turn.IsEffectivelyVisible)
            throw new IOException($"Unavailable {caption}: {notice.Text}");
        // F07-13 already checks the full upright layout. The asymmetric header,
        // centre and last cell distinguish all four orientations in the live grid.
        static bool Upright(string[][] rows)=>rows is [["NAME",_, "TOTAL"],[_, "NEW YORK",_],["BETA",_, "240"]];
        var before=Values();
        string? initial=notice.Text;
        if (Upright(before)) throw new IOException("Input was upright before the correction");
        var first=Reading;
        turn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var corrected=Reading;
        if (first==corrected || !first.IsCompleted || corrected.IsCompleted || grid.IsEnabled ||
            turn.IsEffectivelyEnabled || notice.Text!="正在识别表格…")
            throw new IOException($"Expected a new recognition pass after {caption}: {notice.Text}");
        await corrected.WaitAsync(token);
        UpdateLayout();
        var after=Values();
        File.WriteAllText(Path.Combine(Root,"table-"+part+".json"),
            JsonSerializer.Serialize(new { caption,initial,before,after,final=notice.Text }));
        Check(Reading==corrected && Upright(after) && grid.IsEnabled && export.IsEffectivelyEnabled &&
            selected.IsEffectivelyEnabled && turn.IsEffectivelyEnabled &&
            !buttons.Any(b=>b.Content as string=="原方向重试" && b.IsEffectivelyVisible),
            $"F07-07 {caption} one click upright via packaged OCR, {notice.Text} {JsonSerializer.Serialize(after)}");
    }
}
#endif
