#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Preferences.cs (5aa87bb): empty strings unbind, only Apply commits the
    // draft. Each route gets its own new env/data and a cold reader process.
    internal async Task CheckPreferenceRestart(IClassicDesktopStyleApplicationLifetime app)
    {
        var home=Path.Combine(Root,"env","data");
        if (Portable.Data!=home || app.MainWindow!=this || IsVisible || canReactivate ||
            tray!=null || registered.Count!=0 || Directory.EnumerateFileSystemEntries(home).Any())
            throw new IOException("Fresh isolated settings host required");
        string[] all=["apply","cancel","close","fail"];
        string part=Environment.GetEnvironmentVariable("FLYPIN_PREFERENCE_RESTART") ?? string.Join(",",all);
        bool reader=part.StartsWith("read-",StringComparison.Ordinal);
        string[] routes=reader ? [part[5..]] : part.Split(',');
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Unexpected settings route");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        foreach (var route in routes)
        {
            var parent=reader ? Directory.GetParent(Root)!.FullName : Path.Combine(Root,route);
            string data=Path.Combine(parent,"env","data");
            if (reader)
            {
                // The harness creates a separate empty output folder. Accept only
                // its direct sibling profile marked by the still-running writer.
                if (Path.GetFileName(parent)!=route || !Guid.TryParseExact(Path.GetFileName(Root),"N",out _) ||
                    !File.Exists(Path.Combine(parent,Path.GetFileName(Root)+".fixture")) ||
                    new DirectoryInfo(data).LinkTarget!=null || !Directory.Exists(data))
                    throw new IOException("Unexpected settings reader location");
            }
            else
            {
                if (Directory.Exists(parent)) throw new IOException("Reused settings fixture");
                Directory.CreateDirectory(data);
            }
            try
            {
                Portable.Data=data;
                DesktopTheme.Initialize(Application.Current!);
                var owner=new SaveWindow();
                try
                {
                    var calls=new List<int>();
                    // Install both substitutes before enabling the resident code
                    // path. Never enter a system shortcut portal or dispatch F1.
                    owner.bindShortcut=(_,key,callback)=>new LifecycleKey(key,callback);
                    owner.interceptShortcut=i=>{calls.Add(i);return true;};
                    owner.copyDialog=(_,_)=>Task.FromResult(false);
                    owner.canReactivate=true;
                    owner.SetupShortcut(owner:true,portal:false);
                    if (!reader) await owner.EditRestartPreferences(route,limit.Token);
                    bool applied=route=="apply";
                    var chord=ShortcutBinding.Parse(applied ? "Ctrl+Shift+K" : "F1")!.Value;
                    ((LifecycleKey)owner.registered[chord]).Fire();
                    string[] expected=applied ? ["Ctrl+Shift+K","","Alt+1","Ctrl+3","Alt+2",""] : ShortcutProfile.Defaults;
                    string phase=route+(reader ? " cold startup" : " after dialog");
                    Check(owner.GlobalF1.IsChecked==true && calls.SequenceEqual([0]) &&
                        ShortcutProfile.Read(data).SequenceEqual(expected) && owner.registered.Count==(applied ? 4 : 5) &&
                        owner.registered.Keys.ToHashSet().SetEquals(ShortcutProfile.Parse(expected).Keys) &&
                        !owner.TryLocalShortcut(new KeyEventArgs {RoutedEvent=InputElement.KeyDownEvent,
                            Key=applied ? Key.D2 : Key.K,KeyModifiers=applied ? KeyModifiers.Control : KeyModifiers.Control|KeyModifiers.Shift}),
                        (applied ? "F10-18 " : "F10-12 ")+phase+" binding dispatch, retired keys and explicit blank");
                    Check(DesktopTheme.Index==(applied ? ThemePreference.DarkIndex : ThemePreference.SystemIndex) &&
                        DesktopTheme.Animations==!applied && owner.history.ConfiguredFolder()==(applied ? "env/data/导出 图片" : "") &&
                        !Directory.EnumerateFiles(data,"*.tmp").Any(),
                        "F10-12 "+phase+" theme, animation and PNG directory");
                }
                finally
                {
                    owner.fullscreenTimer.Stop();
                    owner.ReleaseBindings();
                    owner.canReactivate=false;
                    owner.Close();
                }
                if (!reader) await RestartPreferences(parent,route,limit.Token);
            }
            finally { Portable.Data=home; }
        }
    }

    private async Task EditRestartPreferences(string route,CancellationToken token)
    {
        string folder=Directory.CreateDirectory(Path.Combine(Portable.Data,"导出 图片")).FullName;
        var view=new ClassicPreferences();
        var editor=new PreferenceEditor(this,view);
        editor.OpenRestartDraft(folder);
        var result=ShowSettingsDialog(view,this);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        T Find<T>(string name) where T:Control => view.Rows.GetVisualDescendants().OfType<T>()
            .Single(c=>AutomationProperties.GetName(c)==name);
        void Page(string title)
        {
            Click(view.Navigation.Children.OfType<Button>().Single(b=>b.Content as string==title));
            view.UpdateLayout();
        }
        try
        {
            await InkUndoCase.Until(()=>view.IsVisible && view.Rows.Bounds.Width>0,"settings mapped",token);
            Find<TextBox>("截图").Text="Ctrl+Shift+K";
            Find<TextBox>("贴出剪贴板内容").Text="";
            Page("外观");
            Find<ComboBox>("界面主题").SelectedIndex=ThemePreference.DarkIndex;
            var motion=Find<ToggleButton>("按钮悬停动画");
            motion.IsChecked=false;
            Click(motion);
            Page("保存");
            Click(Find<Button>("PNG 默认保存目录"));
            Check(editor.RestartDraftReady() && DesktopTheme.Animations && DesktopTheme.Index==ThemePreference.SystemIndex &&
                history.ConfiguredFolder()=="" && !Directory.EnumerateFiles(Portable.Data).Any(),
                "F10-12 "+route+" four draft changes leave active settings and files untouched");
            if (route=="cancel") Click(view.DismissButton);
            else if (route=="close") view.Close();
            else if (route=="fail")
            {
                // The key file is written last, after theme, animation and folder.
                string blocked=Path.Combine(Portable.Data,ShortcutProfile.FileName);
                Directory.CreateDirectory(blocked);
                try
                {
                    Click(view.ApplyButton);
                    await InkUndoCase.Until(()=>view.Feedback.Text?.Contains(ShortcutProfile.FileName)==true,
                        "missing late settings write failure",token);
                    Check(view.IsVisible && view.ApplyButton.IsEffectivelyEnabled && editor.RestartDraftReady() &&
                        !File.Exists(Path.Combine(Portable.Data,"theme.txt")) &&
                        !File.Exists(Path.Combine(Portable.Data,ClassicAppearance.FileName)),
                        "F10-12 failed final file write rolls back earlier writes and keeps retry draft");
                }
                finally { Directory.Delete(blocked); }
                Click(view.DismissButton);
            }
            else Click(view.ApplyButton);
            if (await result.WaitAsync(token)!=(route=="apply")) throw new IOException("Unexpected settings result "+route);
        }
        finally { if (view.IsVisible) view.Close(); }
    }

    private sealed partial class PreferenceEditor
    {
        private string? testPreferenceFolder;
        internal void OpenRestartDraft(string folder)
        {
            // Skip ReadPreferences: no OS integration, credentials or user profile.
            unavailable["privacy"]=unavailable["menu"]=unavailable["documents"]=unavailable["login"]="isolated";
            testPreferenceFolder=folder;
            OpenDraft(new PreferenceDraft {Keys=ShortcutProfile.Read(Data),Look=DesktopTheme.Appearance,
                Theme=DesktopTheme.Index,SaveFolder=host.history.ConfiguredFolder()},"快捷键与动作");
        }
        internal bool RestartDraftReady()=>draft.Keys[0]=="Ctrl+Shift+K" && draft.Keys[1]=="" &&
            draft.Theme==ThemePreference.DarkIndex && !draft.Look.Animations && draft.SaveFolder=="env/data/导出 图片";
    }

    private static async Task RestartPreferences(string parent,string route,CancellationToken token)
    {
        var entry=System.Reflection.Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck)) throw new IOException("Unexpected restart program");
        var start=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        string output=Path.Combine(parent,Guid.NewGuid().ToString("N"));
        start.ArgumentList.Add(output);
        start.Environment["FLYPIN_CHECK_INCREMENT"]="preference-restart";
        start.Environment["FLYPIN_PREFERENCE_RESTART"]="read-"+route;
        File.WriteAllText(output+".fixture",route);
        using var reader=Process.Start(start) ?? throw new IOException("Cannot launch settings reader");
        try
        {
            await reader.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10),token);
            string error=Path.Combine(output,"error.txt");
            if (reader.ExitCode!=0) throw new IOException(File.Exists(error)?File.ReadAllText(error):"Reader exit "+reader.ExitCode);
            var log=File.ReadAllLines(Path.Combine(output,"checks.txt"));
            Check(reader.Id!=Environment.ProcessId && log.Length==3 && log[^1]=="PASS",
                "F10-12 "+route+" independent startup "+Path.GetFileName(output)+"/checks.txt");
        }
        finally
        {
            if (!reader.HasExited) { reader.Kill(); await reader.WaitForExitAsync(); }
            File.Delete(output+".fixture");
        }
    }
}
#endif
