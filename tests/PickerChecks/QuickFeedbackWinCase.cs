#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckQuickFeedbackWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] groups=["path","replace"];
        string[] runs=Environment.GetEnvironmentVariable("FLYPIN_QUICK_FEEDBACK_WIN")?.Split(',',StringSplitOptions.TrimEntries) ?? groups;
        if (runs.Except(groups).Any() || runs.Distinct().Count()!=runs.Length || app.MainWindow!=this || !workbench ||
            app.Windows.Any(w=>w.IsVisible) || canReactivate || tray!=null || registered.Count!=0 ||
            savingImage || capturing || quickNotice!=null || testRevealFile!=null || testQuickRevealRequest!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Private workbench with no tray and a fresh profile required");
        var attempts=new List<ProcessStartInfo>();
        testQuickRevealRequest=attempts.Add;
        using var frame=new SKBitmap(52,32,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Teal);
        var spec=new PreviewSpec(52,32,0,"",92,false,true);
        async Task<string> SaveHere(string folder,string name,bool notify=true)
        {
            var directory=Path.Combine(Root,folder);
            new QuickOptions(directory,name,false,notify).Store();
            if (!await QuickWrite(this,frame,spec)) throw new IOException("Test export failed");
            string output=Path.Combine(directory,name);
            if (!File.Exists(output) || Message.Text!="已保存："+output || IsVisible)
                throw new IOException("Missing full saved path "+Message.Text);
            return output;
        }
        static Button ActionOf(Window window)=>window.Content as Button ?? throw new IOException("Missing locate action");
        static void Click(Button item)=>item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Selects(ProcessStartInfo request,string file)=>!request.UseShellExecute &&
            request.FileName==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe") &&
            request.ArgumentList.Count==0 && request.Arguments=="/select,\""+file+"\"";
        try
        {
            foreach (var id in runs)
            {
                attempts.Clear();
                if (id=="path")
                {
                    var path=await SaveHere("快存, 100% & 复拍 参考",
                        "原始标注 对照, 确认 #2 "+new string('宽',35)+".png");
                    var popup=quickNotice ?? throw new IOException("No path notice");
                    await Snap(popup,"full-path");
                    var action=ActionOf(popup);
                    var text=action.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Text==path);
                    var top=text.TranslatePoint(default,popup) ?? throw new IOException("Detached location label");
                    Check(text.MaxLines==0 && text.TextWrapping==TextWrapping.Wrap && text.TextTrimming==TextTrimming.None &&
                        text.Bounds.Height>36 && top.Y>=0 && top.Y+text.Bounds.Height<=popup.ClientSize.Height+1 &&
                        top.X>=0 && top.X+text.Bounds.Width<=popup.ClientSize.Width+1 &&
                        ToolTip.GetTip(action) as string==path && AutomationProperties.GetHelpText(action)==path &&
                        popup.Title=="截图已保存，点击定位文件" && !IsVisible && popup.IsVisible,
                        $"F03-20 full path in status and wrapped notice, body={text.Bounds} popup={popup.ClientSize}");
                    Click(action);
                    Check(attempts.Count==1 && Selects(attempts[0],path) && !IsVisible && quickNotice==null,
                        "F03-20 captured Explorer request only, single /select, switch with quoted Unicode, spaces, comma and ampersand");
                    File.WriteAllText(Path.Combine(Root,"explorer-arguments.txt"),attempts[0].Arguments);
                }
                else
                {
                    const string file="同名结果.png";
                    var first=await SaveHere("甲",file);
                    var former=quickNotice!;
                    var old=ActionOf(former);
                    var second=await SaveHere("乙",file);
                    var current=quickNotice!;
                    var active=ActionOf(current);
                    Click(old);
                    Check(!former.IsVisible && current.IsVisible && quickNotice==current && attempts.Count==0 &&
                        quickLocation==second && File.Exists(first),"F03-20 stale click cannot reveal or dismiss the replacement");
                    Click(active); Click(active);
                    Check(attempts.Count==1 && Selects(attempts[0],second) && quickNotice==null && !IsVisible,
                        "F03-20 same basename, only the current directory is selected, closed button cannot fire twice");
                    QuickSaved(first,true);
                    var outstanding=ActionOf(quickNotice!);
                    var silent=await SaveHere("静默",file,false);
                    Click(outstanding);
                    Check(attempts.Count==1 && quickLocation==null && quickNotice==null && Message.Text=="已保存："+silent,
                        "F03-20 silent save invalidates pending click while retaining the full path");
                    QuickSaved(Path.Combine(Root,"已移动.png"),true);
                    Click(ActionOf(quickNotice!));
                    Check(attempts.Count==1 && quickNotice==null && !IsVisible,
                        "F03-20 missing target ignored without launching Explorer");
                }
            }
        }
        finally
        {
            quickNotice?.Close();
            testQuickRevealRequest=null;
        }
    }
}
#endif
