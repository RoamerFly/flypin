#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckRecordOptions(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || canReactivate || registered.Count!=0 || IsVisible ||
            questions!=null || tray!=null || source!=null || testCaptureSource!=null || testMediaSelection!=null ||
            TestRecordDialog || Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated recording profile required");
        string[] cases=DesktopCapture.UsesPortal ? ["key","click","readonly"] : ["key","click","readonly","workbench"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_RECORD_OPTIONS")?.Split(',',StringSplitOptions.TrimEntries) ?? cases;
        if (routes.Except(cases).Any() || routes.Distinct().Count()!=routes.Length)
            throw new IOException("Unsupported or repeated recording option case");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=timeout.Token;
        Task Until(Func<bool> ready,string label)=>InkUndoCase.Until(ready,label,token);
        Window? Picker()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="选择截图区域");
        RecordingOptions? Options()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
        static SKBitmap Frame(int w,int h)
        {
            var pixels=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
            pixels.Erase(SKColors.CadetBlue);
            return pixels;
        }
        var output=Directory.CreateDirectory(Path.Combine(Root,"record-options")).FullName;
        var temp=Path.Combine(Root,"env","temp");
        bool Empty()=>!Directory.EnumerateFileSystemEntries(output).Any() &&
            (!Directory.Exists(temp) || !Directory.EnumerateFileSystemEntries(temp,".FlyPin-*").Any());
        int copies=0;
        var frames=new List<PixelRect>();
        try
        {
            TestRecordDialog=true;
            testCaptureTray=true;
            testCaptureOutput=_=>{ copies++; return Task.CompletedTask; };
            testCaptureSource=(area,cancel)=>{
                cancel.ThrowIfCancellationRequested();
                frames.Add(area);
                return Task.FromResult<SKBitmap?>(Frame(1200,800));
            };
            WindowSharing.IsChecked=false;
            // F1 starts with a detached workbench. Test its own command last
            // to avoid inadvertently offering the workbench draft to F1.
            foreach (string route in routes.OrderBy(r=>r=="workbench"))
            {
                bool board=route=="workbench", locked=route=="readonly", valid=route=="click" || locked;
                using var protection=locked ? LockTestFolder(output) : null;
                string label="F09-05 "+route+(locked?" protected":valid?" writable":" missing");
                string folder=valid?output:Path.Combine(output,"不存在-"+route);
                Folder.Text=folder;
                int before=frames.Count;
                ReviewAnchor? anchor=null;
                SKBitmap? original=null;
                if (board)
                {
                    var screen=DesktopCapture.Displays(Screens,false).Areas.First();
                    anchor=new ReviewAnchor(screen,new PixelSize(1200,800),new PixelRect(134,92,316,160),ReviewAnchor.CurrentBackend);
                    original=Frame(316,160);
                    SetSource(original,anchor:anchor);
                    workbenchNote!.Text="录制取消保留原图";
                    Show();
                    await pendingPreview.WaitAsync(token);
                    var button=workbenchCommands["长截图 / 录屏…"];
                    await Until(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,label+" media menu");
                    button.BringIntoView();
                    var menu=BuildMediaMenu();
                    var command=menu.Items.OfType<MenuItem>().Single(i=>i.Header as string=="录制 MP4 / GIF / WebP");
                    menu.Open(button);
                    try
                    {
                        await Until(()=>command.IsEffectivelyVisible && command.Bounds.Width>0,label+" record command");
                        Check(CurrentReviewAnchor()==anchor && command.IsEffectivelyEnabled,label+" bound local review");
                        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    finally { if (menu.IsOpen) menu.Close(); }
                }
                else
                {
                    InvokeShortcut(0);
                    await Until(()=>Picker()?.ClientSize.Width>300,label+" ordinary F1 picker");
                    var host=Picker()!;
                    await Task.Delay(120,token);
                    host.GetVisualDescendants().OfType<RegionPicker>().Single().CompleteQuestionSelection(host,"plain-record-"+(locked ? "key":route));
                }
                await Until(()=>Options()?.ClientSize.Width>300,label+" options after selection");
                var dialog=Options()!;
                await Until(()=>dialog.GetVisualDescendants().OfType<Button>().Any(b=>b.Name=="cancel" && b.Bounds.Width>0),
                    label+" options layout");
                dialog.UpdateLayout();
                Check(frames.Count==before+1 && (anchor==null || frames[^1]==anchor.Display) && Picker()==null &&
                    dialog.IsVisible && !IsVisible && questions==null && folderPicker==null && CurrentFolder==folder &&
                    Directory.Exists(folder)==valid && Empty() && registered.Count==0 && scrollController==null &&
                    !app.Windows.Any(w=>w!=dialog && w.IsVisible && w.Opacity>0),
                    label+" only the production options window precedes folder selection and encoding");
                if (locked)
                {
                    T Get<T>(string name) where T:Control =>
                        dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                    int asks=0;
                    dialog.ChooseQuickPath=()=>{
                        asks++;
                        return Task.FromResult<string?>(Path.Combine(output,"只读测试.mp4"));
                    };
                    Get<CheckBox>("quick").IsChecked=true;
                    Get<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>Get<TextBlock>("deviceNotice").Text?.Contains("不可写")==true &&
                        Get<Button>("start").IsEffectivelyEnabled,"unwritable quick target rejected");
                    Check(asks==1 && dialog.IsVisible && Empty() && folderPicker==null,
                        "F09-17 unwritable MP4 chosen after options, warning and no worker or output");
                }
                else CheckRecordFields(dialog,label);
                await Snap(dialog,"record-options-"+route);
                dialog.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="cancel")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(()=>Options()==null && !capturing && IsVisible==board,label+" cancel and return");
                Check(frames.Count==before+1 && copies==0 && folderPicker==null && CurrentFolder==folder &&
                    Directory.Exists(folder)==valid && Empty() && questions==null && pinEditor==null &&
                    registered.Count==0 && source==original && CurrentReviewAnchor()==anchor &&
                    (!board || workbenchNote!.Text=="录制取消保留原图") &&
                    !app.Windows.Any(w=>w!=this && w.IsVisible && w.Opacity>0),
                    label+" cancel preserves origin and path without clips, session, recording or new window");
            }
        }
        finally
        {
            pendingSelection?.Cancel();
            Options()?.Close(false);
            Picker()?.Close();
            if (IsVisible) Hide();
            TestRecordDialog=false;
            testCaptureSource=null;
            testCaptureOutput=null;
            testCaptureTray=null;
        }
    }

    // Only the new empty case directory is modified. Restore the original
    // permissions even when the native dialog check is cancelled.
    private static IDisposable LockTestFolder(string output)
    {
        var folder=new DirectoryInfo(output);
        if (folder.Parent?.FullName!=Path.GetFullPath(Root) || folder.Name!="record-options" ||
            folder.LinkTarget!=null || folder.EnumerateFileSystemInfos().Any())
            throw new IOException("Expected an empty isolated recording folder");
        if (OperatingSystem.IsWindows())
        {
            using var account=System.Security.Principal.WindowsIdentity.GetCurrent();
            var acl=folder.GetAccessControl();
            var deny=new System.Security.AccessControl.FileSystemAccessRule(
                account.User!,System.Security.AccessControl.FileSystemRights.CreateFiles |
                System.Security.AccessControl.FileSystemRights.CreateDirectories,
                System.Security.AccessControl.AccessControlType.Deny);
            acl.AddAccessRule(deny);
            folder.SetAccessControl(acl);
            return new OutputPermissionReset(()=>{
                if (!OperatingSystem.IsWindows()) return;
                acl.RemoveAccessRuleSpecific(deny);
                folder.SetAccessControl(acl);
            });
        }
        var mode=File.GetUnixFileMode(output);
        File.SetUnixFileMode(output,UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new OutputPermissionReset(()=>{
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(output,mode);
        });
    }

    private sealed class OutputPermissionReset(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
    private static void CheckRecordFields(RecordingOptions dialog,string label)
    {
        T Field<T>(string name) where T:Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
        static bool Near(double actual,double expected)=>Math.Abs(actual-expected)<=1.5;
        void Bounds(Control node,int x,int y,int width,int height)
        {
            var top=node.TranslatePoint(default,Field<Border>("recordingBody")) ?? throw new IOException("Detached "+node.Name);
            Check(node.IsEffectivelyVisible && Near(top.X,x) && Near(top.Y,y) && Near(node.Bounds.Width,width) &&
                Near(node.Bounds.Height,height),label+" "+node.Name+" "+new Rect(top,node.Bounds.Size));
        }
        var system=Field<CheckBox>("systemAudio");
        var mic=Field<CheckBox>("microphone");
        var output=Field<ComboBox>("systemAudioDevice");
        var input=Field<ComboBox>("microphoneDevice");
        var camera=Field<Button>("loadCameras");
        var corner=Field<ComboBox>("cameraCorner");
        var cues=Field<CheckBox>("inputCues");
        var quick=Field<CheckBox>("quick");
        var start=Field<Button>("start");
        var cancel=Field<Button>("cancel");
        Check(dialog.Title=="录制选项" && !dialog.CanResize && !dialog.CanMinimize && !dialog.CanMaximize &&
            Near(dialog.ClientSize.Width,455) && Near(dialog.ClientSize.Height,406) &&
            RecordingHeaderMatches(dialog,"录制选项",455,365),label+" fixed body with 41px banner "+dialog.ClientSize);
        Bounds(system,79,12,62,32);
        Bounds(mic,79,55,62,32);
        Bounds(output,147,10,286,34);
        Bounds(input,147,53,286,34);
        Bounds(camera,18,124,415,36);
        Bounds(corner,18,170,415,35);
        Bounds(cues,18,213,415,36);
        Bounds(quick,18,255,415,36);
        Bounds(cancel,166,307,104,36);
        Bounds(start,289,307,144,36);
        Check(dialog.Source==0 && system.IsChecked==false && mic.IsChecked==false &&
            AutomationProperties.GetName(system)=="系统声音" && AutomationProperties.GetName(mic)=="麦克风" &&
            !output.IsEnabled && !input.IsEnabled && output.SelectedIndex==0 && input.SelectedIndex==0 &&
            !string.IsNullOrWhiteSpace(Field<TextBlock>("deviceNotice").Text),label+" silent device defaults");
        Check(dialog.Camera==null && dialog.Corner==0 && !corner.IsEnabled && camera.Content as string=="选择摄像头…" &&
            !Field<ComboBox>("cameraDevice").IsVisible && !dialog.Clicks && cues.IsChecked==false &&
            quick.IsChecked==false && dialog.FastPath==null && (quick.Content as string)?.StartsWith("快速 MP4")==true &&
            start is { IsEnabled:true, IsDefault:true, Content:"开始录制" } && cancel is { IsCancel:true, Content:"取消" },
            label+" camera, cues and quick MP4 initially off, start and cancel available");
    }
}
#endif
