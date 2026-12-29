#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckClassicHeaders(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || IsVisible || canReactivate || registered.Count!=0 || tray!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires private review profile");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        using var sample=new SKBitmap(42,23);
        sample.Erase(SKColors.White);
        TableResult table=new([["项目","数量"],["示例","17"]],[]);
        string[] all = ["join","table","text"];
        string[] requested = Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_HEADERS")?.Split(',') ?? all;
        if (requested.Except(all).Any() || requested.Distinct().Count()!=requested.Length)
            throw new ArgumentException("Unexpected header request");
        foreach (string kind in requested)
        {
            Window window=kind switch
            {
                "join"=>JoinDirectionDialog(),
                "table"=>new OcrTableWindow(table,(_,_)=>Task.FromResult(table),loadAtOpen:true),
                _=>new OcrWindow(SKImage.FromBitmap(sample),0,recovered:"工作台文字校对",problem:"图片转文字 · 可编辑",workbenchReview:true)
            };
            try
            {
                window.Show();
                await InkUndoCase.Until(()=>window.IsVisible && window.GetVisualDescendants().OfType<AuroraSky>()
                    .Any(s=>s.Bounds.Width>100),"classic banner "+kind,timeout.Token);
                bool CloseTo(double a,double b)=>Math.Abs(a-b)*window.RenderScaling<=1.001;
                var sky=window.GetVisualDescendants().OfType<AuroraSky>().Single();
                var (width,height)=kind=="join"?(410,149):(610,471);
                Check(CloseTo(window.ClientSize.Width,width) && CloseTo(window.ClientSize.Height,height) &&
                    CloseTo(sky.Bounds.Height,41) && CloseTo(sky.Bounds.Width,width),
                    $"1.0.1 {kind} includes 41 banner outside content; {window.ClientSize}");
                if (kind!="join")
                {
                    var bar=window.GetVisualDescendants().OfType<WrapPanel>().Single(v=>v.Name=="ocrBar");
                    var buttons=bar.Children.OfType<Button>().ToArray();
                    var expected=new[]{kind=="text"?"复制文字":"复制表格","导出文档…","左转 90° 重识","右转 90° 重识"};
                    Check(buttons.Select(b=>b.Content as string).SequenceEqual(expected) &&
                        buttons.Select(b=>b.Width).SequenceEqual([104d,115d,126d,126d]) &&
                        buttons.All(b=>b.Height==37 && b.Bounds.Y==buttons[0].Bounds.Y) &&
                        buttons[0].Background is ISolidColorBrush actual &&
                        Avalonia.Application.Current?.TryGetResource("FlyPinMint",window.ActualThemeVariant,out var mint)==true &&
                        mint is ISolidColorBrush primary && primary.Color==actual.Color,
                        kind+" original four buttons in one row and mint primary: "+buttons[0].Background+" "+
                        string.Join(", ",buttons.Select(b=>$"{b.Content} {b.Bounds}")));
                }
                await Snap(window,kind+"-banner");
            }
            finally { window.Close(); }
        }
    }
}
#endif
