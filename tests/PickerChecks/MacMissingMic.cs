#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckMacMissingMic(IClassicDesktopStyleApplicationLifetime app)
    {
        const string missing="env/recorder/FlyPin.Microphone";
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string appRoot=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var rid=ProfileTestDesktop.RequireProfileDesktop();
        if (!OperatingSystem.IsMacOS() || rid!=Env("RID") || appRoot!=Env("FLYPIN_NO_MIC_APP") ||
            Env("FLYPIN_MAC_MISSING_MIC")!="isolated" || Path.GetFileName(Root)!="capture-mac-missing-mic" ||
            app.MainWindow!=this || !workbench || canReactivate || tray!=null || registered.Count!=0 ||
            IsVisible || capturing || source!=null || TestRecordDialog || RecordingHost.Fixture ||
            repairFixtureRoot!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || File.Exists(Path.Combine(appRoot,missing)) ||
            RecordingAvailability.Inspect(appRoot) is not { CanRecord:true, Audio:missing, Camera:null })
            throw new IOException("Expected a private Mac build missing only its microphone helper");

        // The recording dialog inspects the actual executable directory.
        // The repair window separately verifies an offline bundle inventory.
        var bundle=new DesktopRepairSample("missing-microphone",missing);
        var output=Directory.CreateDirectory(Path.Combine(Root,"output")).FullName;
        var scratch=Portable.Workspace("temp");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token=deadline.Token;
        Task Wait(Func<bool> ready,string stage)=>InkUndoCase.Until(ready,"Missing microphone: "+stage,token);
        Window? Repair()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="FlyPin 组件检查与修复");
        RecordingOptions? Options()=>app.Windows.OfType<RecordingOptions>().SingleOrDefault(w=>w.IsVisible);
        static void Press(Button button)
        {
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible || button.Bounds.Width<=0)
                throw new IOException("Unavailable button "+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        using var preview=new SKBitmap(1024,768);
        preview.Erase(SKColors.Teal);
        Show();
        try
        {
            var run=RecordingToolbar.Run(this,new(0,0,1024,768),new(40,60,320,180),1,output,null,preview,false);
            await Wait(()=>Options()?.ClientSize.Width>300 || run.IsCompleted,"options");
            if (run.IsCompleted) throw new IOException("Early result "+await run);
            var options=Options()!;
            T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var system=Field<CheckBox>("systemAudio");
            var mic=Field<CheckBox>("microphone");
            var repair=Field<Button>("repairDevices");
            var refresh=Field<Button>("refreshDevices");
            var hint=Field<TextBlock>("deviceNotice");
            void State(int source,string step)
            {
                options.UpdateLayout();
                Check(options.Availability is { Audio:missing, Camera:null } && options.Source==source &&
                    system.IsEffectivelyEnabled && system.IsChecked==(source==1) &&
                    !mic.IsEffectivelyEnabled && mic.IsChecked!=true &&
                    !Field<ComboBox>("microphoneDevice").IsEffectivelyEnabled &&
                    Field<ComboBox>("systemAudioDevice") is { IsEffectivelyEnabled:false, ItemCount:1 } device &&
                    device.SelectedItem?.ToString()=="由屏幕共享提供" &&
                    hint.IsEffectivelyVisible && hint.Text=="麦克风组件不可用 · 仍可录系统声" &&
                    repair.IsEffectivelyVisible && repair.IsEffectivelyEnabled && Field<Button>("start").IsEffectivelyEnabled,
                    $"F09-06 {step} mode {source}, mic disabled, notice={hint.Text}");
            }
            State(0,"open");
            system.IsChecked=true;
            Press(refresh);
            await Wait(()=>refresh.IsEffectivelyEnabled,"rescan");
            State(1,"refresh");
            repairFixtureRoot=bundle.Root;
            Press(repair);
            Button? CloseButton()=>Repair()?.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b=>b.Content as string=="关闭" && b.IsEffectivelyEnabled && b.Bounds.Width>0);
            await Wait(()=>CloseButton()!=null,"repair window");
            var check=Repair()!;
            Check(check.Owner==options && check.GetVisualDescendants().OfType<TextBox>().Any(t=>t.IsReadOnly &&
                t.IsEffectivelyVisible && t.Text?.Contains("缺失或不可读  "+missing)==true) &&
                check.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible &&
                    t.Text?.Contains("签名可信的 FlyPin.app")==true) &&
                !check.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
                    b.Content is "选择离线 ZIP 修复" or "从链接修复…"),
                "F09-06 repair identifies only FlyPin.Microphone and guides full app replacement");
            Press(CloseButton()!);
            await Wait(()=>Repair()==null && Options()==options && refresh.IsEffectivelyEnabled,"same options");
            State(1,"return");
            system.IsChecked=false;
            Check(options.Source==0 && bundle.Matches(missing),"Silent fallback, inventory intact");
            Press(Field<Button>("cancel"));
            Check(await run.WaitAsync(token)==null && Options()==null && !Directory.EnumerateFileSystemEntries(output).Any() &&
                !Directory.EnumerateDirectories(scratch,".FlyPin-*").Any(),
                "F09-06 silent fallback and cancel, no session or movie");
        }
        finally { repairFixtureRoot=null; Repair()?.Close(); Options()?.Close(false); Hide(); }
    }
}
#endif
