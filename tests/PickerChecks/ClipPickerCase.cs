#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using DBus = Tmds.DBus.Protocol;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckClipPicker(IClassicDesktopStyleApplicationLifetime app)
    {
        if ((Environment.GetEnvironmentVariable("FLYPIN_CLIP_PICKER")??"formats")!="formats")
            throw new ArgumentException("Unknown recording picker case");
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || tray!=null || canReactivate ||
            IsVisible || app.MainWindow!=this || RecordingDestination.TestClipPicker!=null ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires detached workbench and fresh private data");
        string output=Directory.CreateDirectory(Path.Combine(Root,"导出 目录")).FullName;
        string session=Directory.CreateDirectory(Path.Combine(Root,"draft")).FullName;
        string marker=Path.Combine(session,"clip-000000-0000000012.mkv");
        // Only the draft manifest is needed. Never show the preview or start an encoder.
        File.WriteAllText(marker,"test marker");
        var draft=new RecordingDraft(session,new PixelSize(320,180),12,false,false,output);
        var editor=new VideoExportDialog(Path.Combine(Root,"unused"),draft.Suggested,draft);
        int calls=0;
        bool quick=false;
        string? response=null;
        int choice=-1;
        string[] labels=["MP4 视频","GIF 动图","WebP 动图"];
        string[] patterns=["*.mp4","*.gif","*.webp"];
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        string FileAt(string name)=>Path.Combine(output,name);
        RecordingDestination.TestClipPicker=(owner,options,folder,filters)=>
        {
            calls++;
            var types=options.FileTypeChoices;
            int count=quick?1:3;
            if (owner!=(quick?(Window)this:editor) || folder!=output || options.DefaultExtension!="mp4" ||
                options.ShowOverwritePrompt!=false || options.Title!=(quick?"保存快速 MP4":"导出录屏") ||
                types==null || types.Count!=count || options.SuggestedFileName is not { } suggested ||
                !(quick?suggested.EndsWith(".mp4",StringComparison.Ordinal):
                    System.Text.RegularExpressions.Regex.IsMatch(suggested,@"^录屏-\d{8}-\d{6}$")))
                throw new IOException("Unexpected picker defaults");
            for (int i=0;i<count;i++)
                if (types[i].Name!=labels[i] || types[i].Patterns?.Single()!=patterns[i])
                    throw new IOException("Unexpected picker filter "+i);
            if (filters.HasValue!=DesktopCapture.UsesPortal)
                throw new IOException("Wrong desktop picker route");
            if (filters is { } offered)
            {
                var fields=FolderPortal.Options("isolated",folder,suggested,offered);
                var choices=fields["filters"];
                if (choices.Count!=count || FolderPortal.SelectedPattern(choices,fields["current_filter"])!="*.mp4" ||
                    fields["current_name"].GetString()!=suggested)
                    throw new IOException("Unexpected initial portal filter");
                for (int i=0;i<count;i++)
                {
                    var type=choices.GetItem(i);
                    if (type.GetItem(0).GetString()!=labels[i] || type.GetItem(1).Count!=1 ||
                        FolderPortal.SelectedPattern(choices,type)!=patterns[i])
                        throw new IOException("Unexpected portal filter "+i);
                }
                var other=FolderPortal.SaveFilters([new FilePickerFileType("Text"){Patterns=["*.txt"]}]);
                if (FolderPortal.SelectedPattern(choices,other.GetItem(0))!=null ||
                    FolderPortal.SelectedPattern(choices,null)!=null) throw new IOException("Unrequested portal glob");
            }
            return (response,choice);
        };
        try
        {
            await editor.CancelClipPicker().WaitAsync(limit.Token);
            Check(calls==1,"F09-23 one three-format picker defaults to MP4, cancel leaves draft and controls available");
            async Task<string?> Pick(string name,int index)
            {
                int before=calls;
                response=FileAt(name);
                choice=index;
                var result=quick?await RecordingDestination.Choose(this,output,true,limit.Token):
                    await editor.PickClipOutput(limit.Token);
                if (calls!=before+1) throw new IOException("Expected exactly one picker");
                return result;
            }
            for (int i=0;i<3;i++)
            {
                string target="剪辑 "+i;
                string? result=await Pick(i==2?target+".mp4":target,i);
                Check(result==FileAt(target+patterns[i][1..]),"F09-23 "+labels[i]+" picker returned "+Path.GetFileName(result));
            }
            Check(await Pick("手填.GIF",-1)==FileAt("手填.GIF"),
                "F09-23 missing native filter preserves typed extension");
            string protect=FileAt("原件.gif");
            File.WriteAllText(protect,"unchanged");
            try { await Pick("原件.mp4",1); throw new InvalidOperationException("Allowed replacement after suffix change"); }
            catch (IOException error) when (error.Message.Contains("同名文件")) { }
            quick=true;
            Check(await Pick("快速",0)==FileAt("快速.mp4"),"F09-23 quick recording retains its single MP4 filter");
            try { await Pick("拒绝.webp",0); throw new InvalidOperationException("Quick mode accepted WebP"); }
            catch (IOException error) when (error.Message.Contains("快速录制")) { }
            Check(File.ReadAllText(marker)=="test marker" && File.ReadAllText(protect)=="unchanged" &&
                Directory.GetFiles(output).SequenceEqual([protect]),
                "F09-23 final-path collision and quick-only restriction leave existing data untouched; no encoding");
        }
        finally
        {
            RecordingDestination.TestClipPicker=null;
            await editor.ReleasePreview();
            editor.ClosePickerFixture();
        }
    }

    private sealed partial class VideoExportDialog
    {
        internal async Task CancelClipPicker()
        {
            if (draft==null || export.Content as string!="导出文件…" || format.Parent!=null)
                throw new IOException("Wrong stopped-session export layout");
            await Export();
            if (LastExport!=null || Discarded || exporting!=null || !workspace.IsEnabled || !export.IsEnabled ||
                feedback.Text!="已取消选择，可继续调整片段。")
                throw new IOException("Draft cancel failed: "+feedback.Text);
        }

        internal Task<string?> PickClipOutput(CancellationToken token)=>ChooseOutput("mp4",token);
        internal void ClosePickerFixture() { Discarded=true; Close(); }
    }
}
#endif
