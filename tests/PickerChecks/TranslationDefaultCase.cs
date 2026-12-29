#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // 5aa87bb ServiceSettings.cs:55-60 and YoudaoTranslation.cs:17-18,115,155.
    private static readonly string[] TranslationChoices101=
        ["简体中文","繁體中文","英语","日语","韩语","法语","德语","西班牙语","俄语"];

    private sealed partial class PreferenceEditor
    {
        // Use the real editing and Apply paths, without querying machine startup,
        // file associations, or any existing profile for an initial draft.
        internal void OpenLanguageDraft()=>OpenDraft(new PreferenceDraft
        {
            Translation=LanguageService.Current, Quick=QuickOptions.Defaults with { Folder=Root }
        },"视觉识别");
    }

    internal async Task CheckTranslationDefault(IClassicDesktopStyleApplicationLifetime app)
    {
        var route=Environment.GetEnvironmentVariable("FLYPIN_TRANSLATION_DEFAULT") ?? "language";
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null || canReactivate || registered.Count!=0 ||
            source!=null || pins.Count!=0 || LanguageService.Current!=new LanguageService() || LanguageService.Vision!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            route is not ("language" or "language-reader"))
            throw new IOException("Expected an empty, disconnected translation profile");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var token=timeout.Token;
        var path=Path.Combine(Portable.Data,LanguageService.ChoicesFile);
        if (route=="language-reader")
        {
            if (Path.GetFileName(Root)!="language-reread") throw new IOException("Unexpected translation reader directory");
            var original=Path.Combine(Directory.GetParent(Root)!.FullName,"env","data",LanguageService.ChoicesFile);
            File.Copy(original,path);
            // The test host only accepts a new empty output directory. Re-run
            // the startup loader after mounting the saved choice in this process.
            DesktopTheme.Initialize(Application.Current!);
            Check(LanguageService.Current==new LanguageService(Language:5) && LanguageService.Current.LanguageCode=="fr",
                "F08-06 new process loaded French from saved choices without a connection");
            await ExerciseTranslationTargets(app,path,token);
            return;
        }

        var page=new ClassicPreferences();
        new PreferenceEditor(this,page).OpenLanguageDraft();
        var modal=ShowSettingsDialog(page,this);
        try
        {
            await InkUndoCase.Until(()=>page.IsVisible && page.Bounds.Height>200,"translation preferences",token);
            page.UpdateLayout();
            var combo=page.Rows.GetVisualDescendants().OfType<ComboBox>()
                .Single(c=>AutomationProperties.GetName(c)=="默认目标语言");
            combo.BringIntoView();
            Check(combo.IsEffectivelyEnabled && combo.IsEffectivelyVisible && combo.SelectedIndex==0 &&
                combo.Items.Cast<string>().SequenceEqual(TranslationChoices101),
                "F08-06 nine original targets, Simplified Chinese initially selected");
            combo.SelectedIndex=5;
            Check(combo.SelectedItem as string=="法语" && !File.Exists(path) && LanguageService.Current.Language==0,
                "F08-06 choosing French changes only the settings draft");
            Press(page.ApplyButton);
            await InkUndoCase.Until(()=>modal.IsCompleted || !string.IsNullOrEmpty(page.Feedback.Text),
                "apply French preference",token);
            if (!modal.IsCompleted || !await modal) throw new IOException("Setting not applied: "+page.Feedback.Text);
        }
        finally { if (page.IsVisible) page.Close(false); }
        var saved=File.ReadAllBytes(path);
        using var doc=JsonDocument.Parse(saved);
        Check(doc.RootElement.EnumerateObject().Count()==2 && doc.RootElement.GetProperty("Language").GetInt32()==5 &&
            !doc.RootElement.GetProperty("Custom").GetBoolean() && LanguageService.Current.LanguageCode=="fr",
            "F08-06 Apply writes only the provider choice and French index");
        await RestartTranslationReader(token);
        Check(File.ReadAllBytes(path).SequenceEqual(saved),"F08-06 original settings file remains unchanged");
    }

    private static async Task RestartTranslationReader(CancellationToken token)
    {
        var entry=System.Reflection.Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck) ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLYPIN_CHECK_INCREMENT")))
            throw new IOException("Unexpected reader entry point");
        var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false,CreateNoWindow=true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        var next=Path.Combine(Root,"language-reread");
        start.ArgumentList.Add(next);
        start.Environment["FLYPIN_TRANSLATION_DEFAULT"]="language-reader";
        using var child=Process.Start(start) ?? throw new IOException("Cannot start isolated translation reader");
        try
        {
            await child.WaitForExitAsync(token);
            var error=Path.Combine(next,"error.txt");
            if (child.ExitCode!=0) throw new IOException(File.Exists(error)?File.ReadAllText(error):"Reader exit "+child.ExitCode);
            var report=File.ReadAllLines(Path.Combine(next,"checks.txt"));
            Check(child.Id!=Environment.ProcessId && report.Last()=="PASS" && report.Any(line=>line.Contains("fr,ja,fr")),
                "F08-06 separate reader verified selection, temporary Japanese and next French request");
        }
        finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
    }

    private async Task ExerciseTranslationTargets(IClassicDesktopStyleApplicationLifetime app,string path,CancellationToken token)
    {
        var saved=File.ReadAllBytes(path);
        var original=LanguageService.Current;
        var fullscreen=translationFullscreen;
        var handler=new TextFixtures.Provider { Mode="absent" };
        using var local=new HttpClient(handler);
        // Only supply synthetic credentials and an in-memory handler. The target
        // is taken from the startup loader, never injected into the service.
        LanguageService.Current=original with { AppId="fixture",YoudaoKey="local-only",Transport=local };
        translationFullscreen=()=>false;
        Task Wait(Func<bool> ready,string step)=>InkUndoCase.Until(ready,step,token);
        try
        {
            using var frame=new SKBitmap(1024,680,SKColorType.Bgra8888,SKAlphaType.Premul);
            frame.Erase(SKColors.AliceBlue);
            var box=new PixelRect(160,150,560,202);
            var area=new PixelRect(0,0,frame.Width,frame.Height);
            RegionAction? selected=null;
            var choice=RegionPicker.Select(frame,area,initial:box,action:value=>selected=value,revoked:token);
            Window? Picker()=>app.Windows.SingleOrDefault(w=>w.Title=="选择截图区域" && w.IsVisible);
            await Wait(()=>Picker() is { Bounds.Width:>300 } || choice.IsCompleted,"translation selection");
            var host=Picker() ?? throw new IOException("No translation selection");
            try
            {
                host.UpdateLayout();
                var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                await Wait(()=>picker.DefaultTranslationCommand!=null,"selection translation button");
                Press(picker.DefaultTranslationCommand!);
                if (await choice.WaitAsync(token)!=box || selected!=RegionAction.Translate)
                    throw new IOException("Wrong selection translation action");
            }
            finally { if (host.IsVisible) host.Close(); }
            SelectionDelivery? delivery=null;
            await UseSelection(frame,area,box,null,false,null,nested:true,directAction:selected,deliver:value=>delivery=value);
            using var item=delivery ?? throw new IOException("Missing translation crop");
            await DeliverSelection(item).WaitAsync(token);
            Check(handler.Targets.SequenceEqual(["fr"]) && pins.Count==1 && pins[0].IsVisible &&
                pins[0].Translation?.Contains("Alpha fr")==true && !app.Windows.OfType<LanguageWindow>().Any(),
                "F08-06 selection Translate uses saved French without prompting");
            pins[0].ExitSession(false);
            SetSource(item.Image.Copy());
            Show();
            await pendingPreview.WaitAsync(token);
            var command=workbenchCommands["翻译图片"];
            foreach (bool temporary in new[]{true,false})
            {
                int calls=handler.Targets.Count;
                command.BringIntoView();
                await Wait(()=>command.IsEffectivelyEnabled && command.IsEffectivelyVisible,"workbench translate");
                Press(command);
                await Wait(()=>OwnedWindows.OfType<LanguageWindow>().Any(w=>w.IsVisible && w.Bounds.Width>200),
                    "translation window");
                var dialog=OwnedWindows.OfType<LanguageWindow>().Single(w=>w.IsVisible);
                dialog.UpdateLayout();
                var controls=dialog.GetVisualDescendants().ToArray();
                var combo=controls.OfType<ComboBox>().Single(c=>c.Name=="translationLanguage");
                var send=controls.OfType<Button>().Single(b=>b.Name=="sendTranslation");
                var result=controls.OfType<TextBox>().Single(t=>t.Name=="translationResult");
                if (combo.SelectedItem as string!="法语" || !combo.Items.Cast<string>().SequenceEqual(TranslationChoices101) ||
                    !combo.IsEffectivelyEnabled || handler.Targets.Count!=calls)
                    throw new IOException("The workbench did not open in French");
                if (temporary) combo.SelectedIndex=3;
                var target=temporary ? "ja" : "fr";
                if (handler.Targets.Count!=calls || LanguageService.Current.LanguageCode!="fr")
                    throw new IOException("Language selection changed the default or sent a request");
                Press(send);
                await Wait(()=>combo.IsEnabled && send.Content as string=="开始翻译","translation complete");
                Check(handler.Targets.Count==calls+1 && handler.Targets.Last()==target &&
                    result.Text?.Contains("Alpha "+target)==true && combo.SelectedItem as string==(temporary?"日语":"法语"),
                    "F08-06 workbench explicit submission "+target+" / "+result.Text?.ReplaceLineEndings(" "));
                dialog.Close();
                await Wait(()=>!imageLanguageOpen && IsEnabled,"close translation window");
            }
            Check(handler.Targets.SequenceEqual(["fr","ja","fr"]) && LanguageService.Current.LanguageCode=="fr" &&
                File.ReadAllBytes(path).SequenceEqual(saved),"F08-06 fr,ja,fr request sequence and unchanged saved choices");
        }
        finally
        {
            foreach (var window in app.Windows.OfType<LanguageWindow>().ToArray()) window.Close();
            foreach (var pin in pins.ToArray()) pin.ExitSession(false);
            Hide();
            LanguageService.Current=original;
            translationFullscreen=fullscreen;
        }
    }
}

internal sealed partial class RegionPicker
{
    internal Button? DefaultTranslationCommand=>Child?.IsVisible==true &&
        toolButtons.TryGetValue(RegionAction.Translate,out var button) && button.IsEffectivelyEnabled &&
        button.IsEffectivelyVisible ? button : null;
}
#endif
