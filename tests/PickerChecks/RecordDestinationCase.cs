#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Test the real options window. Only the Save As return value is supplied
    // by the fixture. No recording worker, system picker or device is opened.
    internal async Task CheckRecordDestination(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || registered.Count!=0 || tray!=null || canReactivate || IsVisible ||
            Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Fresh isolated destination test required");
        string[] all=["cancel","switch","draft","retry"];
        string[] cases=Environment.GetEnvironmentVariable("FLYPIN_RECORD_DESTINATION")?.Split(',') ?? all;
        if (cases.Except(all).Any() || cases.Distinct().Count()!=cases.Length)
            throw new IOException("Unknown destination case");
        var output=Directory.CreateDirectory(Path.Combine(Root,"录制输出 A")).FullName;
        var stale=Path.Combine(output,"失效目录");
        var temp=Path.Combine(Root,"env","temp");
        using var time=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int asks=0;
        async Task<(bool Accepted,string? Path)> Confirm(bool quick, string? file)
        {
            var dialog=new RecordingOptions(new(true,null,null,null,null,null),
                new(50,60,340,220),stale,false,true,false,true,true,null,[]);
            dialog.ChooseQuickPath=()=>{
                if (!dialog.IsVisible) throw new IOException("Destination requested before showing options");
                asks++;
                return Task.FromResult(file);
            };
            var result=ShowCapturableDialog<bool>(dialog,this);
            try
            {
                await InkUndoCase.Until(()=>dialog.IsVisible && dialog.ClientSize.Width>300,
                    "open options before saving",time.Token);
                var fields=dialog.GetVisualDescendants().OfType<Control>().ToArray();
                var toggle=fields.OfType<CheckBox>().Single(b=>b.Name=="quick");
                toggle.IsChecked=quick;
                var start=fields.OfType<Button>().Single(b=>b.Name=="start");
                if (!start.IsEffectivelyEnabled) throw new IOException("Missing path disabled the start button");
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool accepted=await result.WaitAsync(time.Token);
                return (accepted,dialog.FastPath);
            }
            finally { if (dialog.IsVisible) dialog.Close(false); }
        }
        bool NoFiles()=>!Directory.EnumerateFileSystemEntries(output).Any() &&
            (!Directory.Exists(temp) || !Directory.EnumerateFileSystemEntries(temp).Any());
        if (cases.Contains("cancel"))
        {
            var response=await Confirm(true,null);
            Check(asks==1 && !response.Accepted && response.Path==null && NoFiles() &&
                !app.Windows.Any(w=>w.IsVisible),"F09-17 cancelling the quick picker exits both dialogs without a session");
        }
        if (cases.Contains("switch"))
        {
            int count=asks;
            var folder=Directory.CreateDirectory(Path.Combine(Root,"另一个输出 B")).FullName;
            var first=await Confirm(true,Path.Combine(output,"课件"));
            var second=await Confirm(true,Path.Combine(folder,"新文件.mp4"));
            var normal=await Confirm(false,null);
            Check(asks==count+2 && normal==(true,null) && first==(true,Path.Combine(output,"课件.mp4")) &&
                second==(true,Path.Combine(folder,"新文件.mp4")),
                "F09-17 quick output is chosen only on start, normal never asks for a path");
            var a=RecordingRecovery.SessionForOutput(first.Path);
            var b=RecordingRecovery.SessionForOutput(second.Path);
            var c=RecordingRecovery.SessionForOutput(normal.Path);
            Check(Path.GetDirectoryName(a)==output && Path.GetDirectoryName(b)==folder &&
                Path.GetDirectoryName(c)==temp && NoFiles() && !Directory.EnumerateFileSystemEntries(folder).Any(),
                "F09-17 each confirmation places its session beside that MP4 or in env/temp for editing");
            File.WriteAllText(second.Path!,"untouched");
            bool rejected=false;
            try { RecordingRecovery.SessionForOutput(second.Path); }
            catch (IOException) { rejected=true; }
            Check(rejected && File.ReadAllText(second.Path!)=="untouched" && !Directory.Exists(b),
                "F09-17 a name taken after confirmation cannot be overwritten at session creation");
        }
        if (cases.Contains("retry"))
        {
            int before=asks;
            var modal=new RecordingOptions(new(true,null,null,null,null,null),new(0,0,176,82),
                stale,false,true,false,true,true,null,[]);
            var selected=Path.Combine(output,"第二次.mp4");
            modal.ChooseQuickPath=()=>Task.FromResult<string?>(++asks==before+1
                ? Path.Combine(stale,"旧的目标.mp4") : selected);
            var result=ShowCapturableDialog<bool>(modal,this);
            try
            {
                await InkUndoCase.Until(()=>modal.IsVisible && modal.Bounds.Width>300,
                    "open recovery options",time.Token);
                T Field<T>(string name) where T:Control =>
                    modal.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
                Field<CheckBox>("quick").IsChecked=true;
                void Start()=>Field<Button>("start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Start();
                await InkUndoCase.Until(()=>Field<TextBlock>("deviceNotice").Text?.Contains("本地文件夹")==true &&
                    Field<Button>("start").IsEffectivelyEnabled,"failed path notice",time.Token);
                Check(!result.IsCompleted && asks==before+1 && NoFiles(),
                    "F09-17 an unavailable fast path does not start recording or close options");
                Start();
                Check(await result.WaitAsync(time.Token) && asks==before+2 && modal.FastPath==selected &&
                    Path.GetDirectoryName(RecordingRecovery.SessionForOutput(modal.FastPath))==output && NoFiles(),
                    "F09-17 retry picks the new writable folder, leaves no probe and no file before the worker");
            }
            finally { if (modal.IsVisible) modal.Close(false); }
        }
        if (cases.Contains("draft"))
        {
            Check(RecordingDestination.InitialFolder(stale)==null &&
                RecordingDestination.InitialFolder("")==null &&
                RecordingDestination.InitialFolder("relative")==null &&
                RecordingDestination.InitialFolder(output)==output,
                "F09-16 only an existing absolute directory can seed the export picker");
            var session=RecordingRecovery.SessionForOutput(null);
            Directory.CreateDirectory(session);
            File.WriteAllBytes(Path.Combine(session,"clip-000000-0000000012.mkv"),[1,2,3]);
            foreach (string invalid in new[]{stale,"","relative"})
            {
                var draft=new RecordingDraft(session,new(340,220),12,false,false,invalid);
                Check(string.IsNullOrEmpty(draft.Folder) && !Path.IsPathRooted(draft.Suggested) &&
                    !Directory.Exists(stale) && !Directory.EnumerateFileSystemEntries(output).Any(),
                    "F09-16 unreadable destination does not prevent draft creation or select the working folder");
            }
        }
    }
}
#endif
