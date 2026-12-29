#if CLASSIC_NATIVE
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // F10-13. Preferences.cs (5aa87bb) fields and confirmed reset followed
    // by Apply. Decline and cancel after reset are covered by settings-detail.
    internal async Task CheckResetPreference(IClassicDesktopStyleApplicationLifetime app)
    {
        string data=Path.Combine(Root,"env","data");
        if (Portable.Data!=data || app.MainWindow!=this || IsVisible || canReactivate ||
            tray!=null || registered.Count!=0 || Directory.EnumerateFileSystemEntries(data).Any())
            throw new IOException("Expected an empty isolated reset profile");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token=deadline.Token;
        string FileAt(string name)=>Path.Combine(data,name);
        const string originalXml="""
            <Preferences><ProtectedVisionKey>legacy-vision-placeholder</ProtectedVisionKey>
            <ProtectedTranslationKey>legacy-translation-placeholder</ProtectedTranslationKey>
            <ProtectedYoudaoKey>legacy-youdao-placeholder</ProtectedYoudaoKey>
            <SaveFolder>env/data/旧目录</SaveFolder></Preferences>
            """;
        File.WriteAllText(FileAt("settings.xml"),originalXml);
        var sample=new PreferenceDraft
        {
            Tray=false,OpenPins=true,Global=false,Pause=true,ToolbarOnRelease=false,OcrCopy=true,
            Theme=ThemePreference.DarkIndex,History=11,Regions=12,SaveFolder="env/data/旧目录",
            Look=new(false,false,unchecked((int)0xff257878),12,14,8,19,24f,2),
            Guides=new(2,false,false,false,true,false,5,false,false),
            Scroll=new(true,true,false,false),Mouse=new(SelectionMouseAction.Pin,SelectionMouseAction.Save),
            Pins=new(false,true,false,65),Plan=new(2,14,27,320,160,true,4.5m),
            Keys=["Ctrl+Shift+K","F3","F4","F5","F6","F7"],
            Toolbar=RegionToolbarSettings.Defaults with {TextButtons=true,IncludeCursor=true},
            Quick=new("env/data/快存","示例.png",true,false),
            Archive=new(true,ArchiveTrigger.Save,"env/data/留存","历史.png",true,8),
            Model="local-example",VisionAddress="https://vision.invalid/test",VisionKey="fixture-vision",
            Translation=new(true,5,"fixture-app","fixture-youdao","https://translation.invalid/test",
                "sample-model","fixture-translation"),
            Instructions="仅测试使用的旧要求"
        };
        Array.Reverse(sample.Toolbar.Items);
        sample.Validate();
        Directory.CreateDirectory(FileAt("旧目录"));
        history.Update(s=>
        {
            s.LastFolder=sample.SaveFolder;
            s.Recent.Add(sample.SaveFolder);
            s.Favorites.Add(sample.SaveFolder);
        });
        await LegacyReview.SaveLimit(data,sample.History);
        await LegacyReview.SaveLimit(data,sample.Regions,true);
        using (var pixels=new SKBitmap(64,48))
        {
            pixels.Erase(new SKColor(40,112,96));
            await LegacyReview.Archive(data,pixels,null,token,note:"待保留的截图记录");
        }
        await RegionHistory.Remember(data,new RegionEntry("",new PixelRect(15,26,64,48)));
        string archive=Directory.EnumerateFiles(FileAt("history"),"*.flypin").Single();
        var archived=File.ReadAllBytes(archive);
        var region=File.ReadAllBytes(FileAt(RegionHistory.FileName));

        // Build a synthetic configuration directly. No system preferences,
        // sessions, credentials, portals, or desktop hotkeys are queried.
        CloseToTrayPreference.Write(data,sample.Tray);
        OpenAsPins.Write(data,sample.OpenPins);
        RegionReleasePreference.Write(data,sample.ToolbarOnRelease);
        OcrCopyPreference.Write(data,sample.OcrCopy);
        ThemePreference.Write(data,sample.Theme);
        File.WriteAllBytes(FileAt(ClassicAppearance.FileName),JsonSerializer.SerializeToUtf8Bytes(sample.Look));
        File.WriteAllBytes(FileAt(LanguageService.ChoicesFile),JsonSerializer.SerializeToUtf8Bytes(sample.Translation.Options));
        File.WriteAllText(FileAt("question-instructions.txt"),sample.Instructions);
        File.WriteAllText(FileAt("question-model.txt"),sample.Model);
        sample.Guides.Store(data);
        sample.Scroll.Store(data);
        sample.Mouse.Store(data);
        sample.Toolbar.Store(data);
        sample.Pins.Store(data);
        sample.Plan.Write(data);
        sample.Quick.Store();
        sample.Archive.Store();
        ShortcutProfile.Write(data,sample.Keys);
        File.WriteAllText(FileAt("global-f1"),"0");
        File.WriteAllText(FileAt("pause-fullscreen"),"1");
        var view=new ClassicPreferences();
        var editor=new PreferenceEditor(this,view);
        var oldTranslation=LanguageService.Current;
        var oldVision=LanguageService.Vision;
        var vision=ChatConnection.Create(sample.VisionAddress,sample.Model,sample.VisionKey);
        var defaults=new ClassicAppearance(true,true,unchecked((int)0xffD84A2F),8,5,62,28,16.603f,0);
        string[] keys=["F1","Ctrl+2","Alt+1","Ctrl+3","Alt+2",""];
        const string rules="回答我截图中的问题，给出答案和简要理由。";
        try
        {
            LanguageService.Current=sample.Translation;
            LanguageService.Vision=vision;
            DesktopTheme.Appearance=sample.Look;
            DesktopTheme.Apply(Application.Current!,sample.Theme);
            bindShortcut=(_,key,callback)=>new LifecycleKey(key,callback);
            interceptShortcut=_=>true;
            copyDialog=(_,_)=>Task.FromResult(false);
            SetupShortcut(owner:true,portal:false);
            editor.OpenResetFixture(sample);
            var result=ShowSettingsDialog(view,this);
            static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await InkUndoCase.Until(()=>view.IsVisible && view.Rows.Bounds.Width>0,"reset dialog",token);
            TextBox ColorField()=>view.Rows.GetVisualDescendants().OfType<TextBox>()
                .Single(t=>AutomationProperties.GetName(t)=="标注颜色");
            ColorField().Text="#xx";
            await InkUndoCase.Until(()=>!string.IsNullOrWhiteSpace(view.Feedback.Text),"invalid draft color",token);
            Click(view.ResetButton);
            Window? Prompt()=>view.OwnedWindows.SingleOrDefault(w=>w.Title=="恢复默认" && w.IsVisible);
            await InkUndoCase.Until(()=>Prompt()!=null,"reset confirmation",token);
            Click(Prompt()!.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="恢复默认"));
            await InkUndoCase.Until(()=>editor.ResetReady && view.IsEnabled,"confirmed reset",token);
            Check(ColorField().Text=="#D84A2F" && editor.ResetDraft.Look==defaults &&
                editor.ResetDraft.Instructions==rules && editor.ResetDraft.Keys.SequenceEqual(keys) &&
                DesktopTheme.Appearance==sample.Look && ClassicAppearance.Read(data)==sample.Look &&
                ShortcutProfile.Read(data).SequenceEqual(sample.Keys) && File.ReadAllText(FileAt("question-instructions.txt"))==sample.Instructions,
                "F10-13 reset discards invalid color and replaces only the editable values before Apply");
            Click(view.ApplyButton);
            await InkUndoCase.Until(()=>result.IsCompleted || !string.IsNullOrWhiteSpace(view.Feedback.Text),
                "reset Apply result",token);
            if (!result.IsCompleted || !await result) throw new IOException("Reset Apply failed: "+view.Feedback.Text);

            Check(ThemePreference.Read(data)==ThemePreference.SystemIndex && DesktopTheme.Index==ThemePreference.SystemIndex &&
                DesktopTheme.Appearance==defaults && ClassicAppearance.Read(data)==defaults,
                "F10-13 system theme, motion, sky, ink ARGB, arrow, box, pen, mosaic, font and feedback");
            Check(CloseToTrayPreference.Read(data) && !OpenAsPins.Read(data) && RegionReleasePreference.Read(data) &&
                !OcrCopyPreference.Read(data) && editor.ResetDraft is {Privacy:false,Login:false,FileMenu:false,Documents:false,Updates:true},
                "F10-13 tray, ordinary opening, toolbar on release, OCR and system draft defaults (no OS integration)");
            Check(ShortcutProfile.Read(data).SequenceEqual(keys) && File.ReadAllText(FileAt("global-f1"))=="1" &&
                File.ReadAllText(FileAt("pause-fullscreen"))=="0" && GlobalF1.IsChecked==true && PauseFullscreen.IsChecked==false &&
                registered.Keys.ToHashSet().SetEquals(ShortcutProfile.Parse(keys).Keys) && registered.Values.All(k=>k is LifecycleKey),
                "F10-13 five configured bindings and blank copy, global enabled, fullscreen pause disabled");
            Check(CapturePlan.Read(data)==new CapturePlan(0,0,0,640,480,false,3) &&
                CaptureGuideSettings.Read(data)==new CaptureGuideSettings(0,true,true,true,false,true,11,true,true) &&
                LongCaptureSettings.Read(data)==new LongCaptureSettings(false,false,true,true) &&
                SelectionMouseSettings.Read(data)==new SelectionMouseSettings(SelectionMouseAction.Copy,SelectionMouseAction.None) &&
                PinSessionSettings.Load(data)==new PinSessionSettings(true,false,true,100),
                "F10-13 capture placement, delay, guides, nested cursor, long capture, mouse and pin controls");
            var toolbar=RegionToolbarSettings.Read(data);
            Check(!toolbar.TextButtons && !toolbar.IncludeCursor && toolbar.LegacyLayout()==
                "ink-box,ink-arrow,ink-pen,ink-eraser,inkOptions,undoInk,actionEdit,actionLong,actionRecord,actionPin,"+
                "actionSave,actionTranslate,actionCopyText,actionAsk,refreshFrame,actionCopy,cancel,actionQuickSave:menu,actionPrint:hide,scrollAcross:hide",
                "F10-13 1.0.1 toolbar order and placements");
            const string template="FlyPin_$yyyy-MM-dd_HH-mm-ss$.png";
            var saved=ImageSaveHistory.Load();
            var automatic=CaptureArchiveOptions.Read();
            Check(QuickOptions.Read()==new QuickOptions("",template,false,true) &&
                automatic==new CaptureArchiveOptions(false,ArchiveTrigger.All,"",template,false,0) &&
                automatic.Output().Folder==FileAt("自动保存") && saved.ConfiguredFolder()=="" &&
                saved.LastFolder==sample.SaveFolder && saved.Recent.SequenceEqual([sample.SaveFolder]) &&
                saved.Favorites.SequenceEqual([sample.SaveFolder]),
                "F10-13 default quick save and inactive archive, cleared folder override retains recent and favorite places");
            Check(HistorySettings.Read(data)==100 && HistorySettings.Read(data,true)==100 &&
                File.ReadAllBytes(archive).SequenceEqual(archived) && File.ReadAllBytes(FileAt(RegionHistory.FileName)).SequenceEqual(region),
                "F10-13 both limits reset to 100 with unchanged screenshot and region history bytes");
            Check(LanguageService.Vision==vision && LanguageService.Current==(sample.Translation with {Custom=false,Language=0}) &&
                LanguageService.LoadChoices(data).Options==new LanguageService.Choices(false,0) &&
                QuestionWindow.ReadModel()==sample.Model && File.ReadAllText(FileAt("question-instructions.txt"))==rules &&
                File.ReadAllText(FileAt("settings.xml"))==originalXml &&
                !Directory.EnumerateFiles(data).Any(path=>File.ReadAllText(path).Contains("fixture-",StringComparison.Ordinal)),
                "F10-13 restore rules, translation provider and language while preserving all three synthetic credentials in memory and legacy XML");
        }
        finally
        {
            if (view.IsVisible) view.Close();
            fullscreenTimer.Stop();
            ReleaseBindings();
            LanguageService.Current=oldTranslation;
            LanguageService.Vision=oldVision;
        }
    }

    private sealed partial class PreferenceEditor
    {
        internal void OpenResetFixture(PreferenceDraft sample)
        {
            unavailable["login"]=unavailable["menu"]=unavailable["documents"]=unavailable["privacy"]="isolated";
            OpenDraft(sample,"标注");
            draft.VisionAddress="https://unsaved.invalid/test";
            draft.VisionKey="unsaved-vision";
            draft.Translation=draft.Translation with {Token="unsaved-translation",YoudaoKey="unsaved-youdao"};
        }
        internal bool ResetReady=>!busy && pendingColor==null && draft.Look!=original.Look;
        internal PreferenceDraft ResetDraft=>draft;
    }
}
#endif
