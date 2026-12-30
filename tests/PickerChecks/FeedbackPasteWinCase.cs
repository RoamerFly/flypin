using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace FlyPin.Desktop;

// DesktopCase.targets links this without CLASSIC_NATIVE. The workbench
// therefore writes the real Windows clipboard, including delayed formats.
public partial class SaveWindow
{
    [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();

    internal async Task<string> RunDesktopCase(string directory,CancellationToken stop)
    {
        static string Env(string name)=>Environment.GetEnvironmentVariable(name) ?? "";
        string temp=Env("RUNNER_TEMP"), mode=Path.GetFileName(directory);
        if (!OperatingSystem.IsWindows() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_OS")!="Windows" ||
            Env("RUNNER_ENVIRONMENT")!="github-hosted" || !ulong.TryParse(Env("GITHUB_RUN_ID"),out _) ||
            !Path.IsPathFullyQualified(temp) || Path.GetDirectoryName(directory)!=Path.Combine(temp,"flypin-feedback-session") ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=Path.Combine(temp,"flypin-feedback-publish") ||
            Portable.Data!=Path.Combine(directory,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            source!=null || tray!=null || capturing || registered.Count!=0 || canReactivate || !IsVisible ||
            !int.TryParse(Env("FLYPIN_FEEDBACK_RECEIVER_PID"),out int pid) || pid==Environment.ProcessId)
            throw new IOException("A hosted Windows feedback case with an isolated profile is required");
        using var receiver=Process.GetProcessById(pid);
        if (receiver.MainModule?.FileName!=Path.Combine(temp,"flypin-feedback-receiver","FeedbackPasteReceiver.exe"))
            throw new IOException("Unexpected feedback receiver");
        int format=mode switch { "both"=>0, "image"=>1, "text"=>2, _=>throw new ArgumentException("Unknown case") };
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
        DesktopTheme.Initialize(Application.Current!);
        DesktopTheme.Appearance=DesktopTheme.Appearance with { FeedbackFormat=format };
        ConfigureWorkbench();

        // The same mark, times and dimensions as S165. Only the receiver
        // and the cross-process transfer are new; do not reopen preferences.
        var first=new DateTime(2023,3,2,14,36,0);
        var repeated=first.AddDays(1).AddMinutes(9);
        string note="复核 "+mode+" 甲与乙";
        var mark=new PinMark(PinTool.Cover,0xffca2430,5,[new(40,34),new(60,54)]);
        using var before=new SKBitmap(240,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        before.Erase(new SKColor(20,60,90));
        using var marked=RegionPicker.RenderSelection(before,[mark]);
        LoadSelection(marked,before,[mark],null,null);
        workbenchNote!.Text=note;
        await pendingPreview.WaitAsync(stop);
        var (seed,marks)=await BuildWorkbenchSeed(note);
        seed.Info.SetElementValue("Captured",first);
        seed.Info.SetElementValue("Repeated",repeated);
        using var after=new SKBitmap(240,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        after.Erase(format==2 ? before.GetPixel(0,0) : new SKColor(64,150,90));
        byte[] latest=EditorInkRenderer.Png(after);
        var record=await LegacyReview.Store(Path.Combine(Portable.Data,"history"),first,seed.Info,seed.Baseline,latest,stop);
        await LoadReviewInWorkbench(record,stop);
        var copy=workbenchCommands["复制图文反馈"];
        copy.BringIntoView();
        while (comparisonView==null || !copy.IsEffectivelyVisible || !copy.IsEffectivelyEnabled || !pendingPreview.IsCompleted)
            await Task.Delay(25,stop);

        if (format!=2)
        {
            // Build the expected sheet from the input fixtures, independent
            // of BuildFeedback and of anything returned by the clipboard.
            string caption=$"前后对照  ·  240 × 120 px\r\n基准 {first:g}  /  复拍 {repeated:g}  /  橙色区域发生变化\r\n"+note;
            var difference=new ReviewDiff(seed.Baseline,latest,marks,repeated,stop);
            var highlighted=difference.Highlight(difference.Regions([],stop));
            var sheet=LegacyReview.Compare(PinWindow.Flatten(seed.Baseline,marks),PinWindow.Flatten(highlighted,marks),caption);
            File.WriteAllBytes(Path.Combine(directory,"expected.png"),sheet);
        }
        uint previous=GetClipboardSequenceNumber();
        if (receiver.HasExited) throw new IOException("Feedback receiver closed");
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string done=format switch { 1=>"反馈图已复制。", 2=>"反馈文字已复制。", _=>"已复制图片与文字，粘贴格式取决于目标应用。" };
        while (Message.Text!=done)
        {
            if (Message.Text?.StartsWith("无法复制反馈。")==true) throw new IOException(Message.Text);
            await Task.Delay(20,stop);
        }
        uint current=GetClipboardSequenceNumber();
        if (previous==current) throw new IOException("Copy left the Windows clipboard unchanged");
        File.WriteAllText(Path.Combine(directory,"sequence.tmp"),current.ToString(CultureInfo.InvariantCulture));
        File.Move(Path.Combine(directory,"sequence.tmp"),Path.Combine(directory,"ready"));
        while (!File.Exists(Path.Combine(directory,"pasted")) && !receiver.HasExited) await Task.Delay(20,stop);
        if (receiver.HasExited) throw new IOException("Feedback receiver quit before paste");
        return "F05-23 "+mode+" workbench Copy command published to the system clipboard";
    }
}
