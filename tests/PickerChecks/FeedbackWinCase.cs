#if CLASSIC_NATIVE
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckFeedbackWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["both","image","text","busy"];
        var cases = Environment.GetEnvironmentVariable("FLYPIN_FEEDBACK_WIN")?.Split(',') ?? all;
        if (cases.Except(all).Any() || cases.Distinct().Count() != cases.Length ||
            !OperatingSystem.IsWindows() || app.MainWindow != this || !workbench || IsVisible || source != null ||
            closed || capturing || tray != null || registered.Count != 0 || canReactivate ||
            testFeedbackWrite != null || testFeedbackBusy != null ||
            Portable.Data != Path.Combine(Path.GetFullPath(Evidence.Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("A fresh private Windows workbench is required");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = limit.Token;
        Task Wait(Func<bool> ready,string step) => InkUndoCase.Until(ready,step,token);
        static void Click(Button b)
        {
            if (!b.IsEffectivelyVisible || !b.IsEffectivelyEnabled) throw new IOException("Disabled "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static SKBitmap Sample(SKColor color)
        {
            var image = new SKBitmap(240,120,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(color);
            return image;
        }
        var appearance = DesktopTheme.Appearance;
        Show();
        try
        {
            foreach (string id in cases)
            {
                string label = "F05-23 "+id+" ";
                int format = id switch { "image" => 1, "text" or "busy" => 2, _ => 0 };
                int sent = 0, checks = 0;
                DataTransfer? transfer = null;
                testFeedbackBusy = () => { checks++; return false; };
                testFeedbackWrite = data => { sent++; transfer = data; return Task.CompletedTask; };
                var copy = workbenchCommands["复制图文反馈"];
                if (id == "busy")
                {
                    DesktopTheme.Appearance = appearance with { FeedbackFormat = 2 };
                    SetSource(Sample(SKColors.Teal));
                    workbenchNote!.Text = "暂时占用";
                    await pendingPreview.WaitAsync(token);
                    testFeedbackBusy = () => ++checks <= 2;
                    Click(copy);
                    await Wait(() => sent == 1 && Message.Text == "反馈文字已复制。","busy released");
                    Evidence.Check(checks == 3 && transfer!.Items.Single().TryGetText()!.EndsWith("暂时占用"),
                        label+"two occupied checks, a single delivery after release");
                    checks = sent = 0;
                    testFeedbackBusy = () => { checks++; return true; };
                    Click(copy);
                    await Wait(() => Message.Text == "无法复制反馈。剪贴板正忙，请稍后重试。","bounded waits");
                    Evidence.Check(checks == 6 && sent == 0, label+"initial probe and five retries, no clipboard write");
                    checks = 0;
                    testFeedbackBusy = () => { checks++; return false; };
                    testFeedbackWrite = _ =>
                    {
                        sent++;
                        throw new COMException("fixture",unchecked((int)0x800401D0));
                    };
                    Report("单次传输");
                    Click(copy);
                    await Wait(() => Message.Text?.Contains("剪贴板正忙") == true,"OLE refused");
                    Evidence.Check(checks == 1 && sent == 1, label+"no second write after an OLE refusal");
                    continue;
                }
                var prefs = new ClassicPreferences();
                var editor = new PreferenceEditor(this,prefs);
                editor.OpenFeedbackDraft((format+1)%3);
                var settings = ShowSettingsDialog(prefs,this);
                try
                {
                    await Wait(() => prefs.IsVisible, "feedback preference");
                    var selector = prefs.Rows.GetVisualDescendants().OfType<ComboBox>().Single(b =>
                        AutomationProperties.GetName(b) == "复制图文反馈时");
                    selector.SelectedIndex = format;
                    Click(prefs.ApplyButton);
                    await Wait(() => settings.IsCompleted, "apply feedback preference");
                    if (!await settings || DesktopTheme.FeedbackFormat != format)
                        throw new IOException("Feedback preference was not applied.");
                }
                finally { if (prefs.IsVisible) prefs.Close(false); }
                var mark = new PinMark(PinTool.Cover,0xffca2430,5,[new(40,34),new(60,54)]);
                using var baseline = Sample(new SKColor(20,60,90));
                using var marked = RegionPicker.RenderSelection(baseline,[mark]);
                var earliest = DateTime.Now;
                LoadSelection(marked,baseline,[mark],null,null);
                var entered = DateTime.Now;
                string note = "复核 "+id+" 甲与乙";
                workbenchNote!.Text = note;
                await pendingPreview.WaitAsync(token);
                var (seed,_) = await BuildWorkbenchSeed(note);
                if (baselineTime is not { } captured || captured < earliest || captured > entered ||
                    (DateTime?)seed.Info.Element("Captured") != captured)
                    throw new IOException(label+"fresh screenshot has no fixed capture time");
                if (id == "both") Evidence.Check(true,label+"capture timestamp fixed before baseline save");
                var first = new DateTime(2023,3,2,14,36,0);
                var repeated = first.AddDays(1).AddMinutes(9);
                seed.Info.SetElementValue("Captured",first);
                seed.Info.SetElementValue("Repeated",repeated);
                using var after = Sample(id == "text" ? baseline.GetPixel(0,0) : new SKColor(64,150,90));
                var record = await LegacyReview.Store(Path.Combine(Portable.Data,"history"),first,seed.Info,
                    seed.Baseline,EditorInkRenderer.Png(after),token);
                await LoadReviewInWorkbench(record,token);
                await Wait(() => comparisonView != null && copy.IsEffectivelyEnabled && pendingPreview.IsCompleted,"reopened feedback");
                string expected = $"前后对照  ·  240 × 120 px\r\n基准 {first:g}  /  复拍 {repeated:g}  /  "+
                    (id == "text" ? "未检出显著差异" : "橙色区域发生变化")+"\r\n"+note;
                string result = format switch { 1 => "反馈图已复制。", 2 => "反馈文字已复制。", _ => "已复制图片与文字，粘贴格式取决于目标应用。" };
                copy.BringIntoView();
                Click(copy);
                await Wait(() => transfer != null && Message.Text == result,label+"real workbench command");
                // Simulate a paste after disposing the underlying screenshot.
                SetSource(Sample(SKColors.Magenta));
                await pendingPreview.WaitAsync(token);
                var item = transfer!.Items.Single();
                Evidence.Check(sent == 1 && checks == 1 && item.Formats.Count() == (format == 0 ? 2 : 1) &&
                    item.TryGetText() == (format == 1 ? null : expected) &&
                    item.Formats.Contains(DataFormat.Bitmap) == (format != 2),
                    label+"single transfer item, requested formats, saved dates, notes and change description");
                if (format == 2) continue;
                using var rich = item.TryGetBitmap() ?? throw new IOException("Missing delayed image");
                using var image = CopyBitmapPixels(rich);
                var again = item.TryGetBitmap() ?? throw new IOException("Missing repeat image");
                using var separateImage = ReferenceEquals(rich,again) ? null : again;
                using var second = CopyBitmapPixels(again);
                Evidence.Check(image.Width == 516 && image.Height > 182 &&
                    image.GetPixel(42,42) == baseline.GetPixel(30,10) && image.GetPixel(294,42) != image.GetPixel(42,42) &&
                    image.GetPixel(62,76) == new SKColor(0xffca2430) && image.GetPixel(314,76) == new SKColor(0xffca2430) &&
                    image.GetPixelSpan().SequenceEqual(second.GetPixelSpan()),
                    label+"delayed and repeated request, baseline left, retake right and both masks preserved");
            }
        }
        finally
        {
            testFeedbackBusy = null;
            testFeedbackWrite = null;
            DesktopTheme.Appearance = appearance;
            if (IsVisible) Hide();
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenFeedbackDraft(int initial)
        {
            unavailable["privacy"]=unavailable["menu"]=unavailable["documents"]=unavailable["login"]="isolated";
            OpenDraft(new PreferenceDraft { Look=DesktopTheme.Appearance with { FeedbackFormat=initial },
                Theme=DesktopTheme.Index, Quick=QuickOptions.Defaults with { Folder=Evidence.Root } },"系统");
        }
    }
}
#endif
