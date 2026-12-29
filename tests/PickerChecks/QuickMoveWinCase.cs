#if CLASSIC_NATIVE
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
    private sealed partial class PreferenceEditor
    {
        internal void OpenQuickMoveDraft(string picker)
        {
            unavailable["privacy"]=unavailable["menu"]=unavailable["documents"]=unavailable["login"]="isolated";
            testPreferenceFolder=picker;
            OpenDraft(new PreferenceDraft { Quick=QuickOptions.Read(), Look=DesktopTheme.Appearance,
                Theme=DesktopTheme.Index, Translation=LanguageService.Current },"保存");
        }
    }

    internal async Task CheckQuickMoveWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string home=Path.Combine(Root,"env","data");
        if (app.MainWindow!=this || !workbench || IsVisible || closed || capturing || canReactivate ||
            tray!=null || registered.Count!=0 || source!=null || Portable.Data!=home ||
            Directory.EnumerateFileSystemEntries(home).Any())
            throw new IOException("An empty private Windows workbench is required");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token=timeout.Token;
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Preferences(string folder,bool browse=false,bool templateOnly=false)
        {
            var view=new ClassicPreferences();
            new PreferenceEditor(this,view).OpenQuickMoveDraft(folder);
            var applied=ShowSettingsDialog(view,this);
            T Find<T>(string name) where T:Control => view.Rows.GetVisualDescendants().OfType<T>()
                .Single(c=>AutomationProperties.GetName(c)==name);
            try
            {
                await InkUndoCase.Until(()=>view.IsVisible && view.Rows.Bounds.Width>0,"quick preference controls",token);
                if (browse) Click(Find<Button>("选择快速保存目录"));
                else if (templateOnly) view.Rows.GetVisualDescendants().OfType<TextBox>()
                    .Single(t=>AutomationProperties.GetName(t)=="文件名模板" && t.Text=="旧名.png").Text="成品.png";
                else Find<TextBox>("输出目录（留空使用桌面）").Text=folder;
                Click(view.ApplyButton);
                if (!await applied.WaitAsync(token)) throw new IOException("Quick settings rejected");
            }
            finally { if (view.IsVisible) view.Close(false); }
        }
        async Task RetryDialog(string folder)
        {
            var applied=ConfigureQuick(this);
            Window? Current()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="快速保存设置");
            await InkUndoCase.Until(()=>Current()!=null,"retry destination editor",token);
            var dialog=Current()!;
            try
            {
                dialog.GetVisualDescendants().OfType<TextBox>().Single(t=>t.MaxLength==4096).Text=folder;
                Click(dialog.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"保存设置")));
                if (!await applied.WaitAsync(token)) throw new IOException("Retry settings rejected");
            }
            finally { if (dialog.IsVisible) dialog.Close(false); }
        }

        // All roots, including the external sibling, belong to this single fixture.
        string fixture=Directory.CreateDirectory(Path.Combine(Root,"移动-"+Guid.NewGuid().ToString("N"))).FullName;
        string client=Path.Combine(fixture,"原目录");
        var previous=LanguageService.Current;
        try
        {
            Portable.Data=Directory.CreateDirectory(Path.Combine(client,"env","data")).FullName;
            string older=Path.Combine(Portable.Data,"旧快存");
            var original=new QuickOptions(older,"旧名.png",false,false);
            original.Store();
            await Preferences(older,templateOnly:true);
            Check(QuickOptions.Read()==(original with { Template="成品.png" }),
                "F12-05 template-only edit preserves an existing absolute path inside the profile");
            string external=Path.Combine(Portable.Data+"-外部","目标");
            await Preferences(external);
            var outside=QuickOptions.Read();
            const string relative=@"导出\相对目录";
            Check(outside.Folder==external && outside.DirectoryPath()==external && outside.EditedFolder("")=="" &&
                outside.EditedFolder(relative)==relative && (outside with { Folder=relative }).DirectoryPath()==
                Path.GetFullPath(relative,AppContext.BaseDirectory),
                "F12-05 similarly prefixed external path, empty default and program-relative paths stay distinct");

            using var bitmap=new SKBitmap(24,16,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(SKColors.Teal);
            var spec=new PreviewSpec(24,16,0,".png",92,false,true);
            foreach (string route in new[] { "选择目录","输入目录","重试设置" })
            {
                string selected=Directory.CreateDirectory(Path.Combine(Portable.Data,route+" 成品")).FullName;
                if (route=="重试设置") await RetryDialog(selected);
                else await Preferences(route=="输入目录" ? selected.Replace('\\','/') : selected,route=="选择目录");
                string stored="env/data/"+route+" 成品";
                Check(QuickOptions.Read().Folder==stored,"F12-05 "+route+" persists only the profile-relative destination");

                string old=client;
                client=Path.Combine(fixture,route+" 移动后");
                if (Path.GetDirectoryName(Path.GetFullPath(old))!=fixture ||
                    Path.GetDirectoryName(Path.GetFullPath(client))!=fixture ||
                    !Path.GetFullPath(fixture).StartsWith(Path.GetFullPath(Root)+Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                    (File.GetAttributes(old) & FileAttributes.ReparsePoint)!=0 || Path.Exists(client))
                    throw new IOException("Expected a move between fresh private fixture folders");
                Directory.Move(old,client);
                Portable.Data=Path.Combine(client,"env","data");
                var moved=QuickOptions.Read();
                string target=Path.Combine(Portable.Data,route+" 成品");
                if (moved.Folder!=stored || moved.DirectoryPath()!=target || moved.Template!="成品.png")
                    throw new IOException("Moved quick destination is outside the expected private folder");
                string saved=ExportQuick(bitmap,spec,moved,new DateTime(2026,1,2,3,4,5));
                using var image=SKBitmap.Decode(saved);
                Check(saved==Path.Combine(target,"成品.png") && image is { Width:24,Height:16 } &&
                    image.GetPixel(8,8)==SKColors.Teal && !Directory.Exists(old),
                    "F12-05 "+route+" reloads from the moved profile and exports one PNG without recreating the previous location");
            }
        }
        finally { Portable.Data=home; LanguageService.Current=previous; }
    }
}
#endif
