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
        bool compact=Env("FLYPIN_COMPACT_MIC")=="1";
        var area=compact ? Screens.All.Single().Bounds : new PixelRect(0,0,1024,768);
        var crop=compact ? new PixelRect(area.Size) : new PixelRect(40,60,320,180);
        using var preview=new SKBitmap(area.Width,area.Height);
        preview.Erase(SKColors.Teal);
        Show();
        try
        {
            var run=RecordingToolbar.Run(this,area,crop,1,output,null,preview,false);
            await Wait(()=>Options()?.ClientSize.Width>300 || run.IsCompleted,"options");
            if (run.IsCompleted) throw new IOException("Early result "+await run);
            var options=Options()!;
            T Field<T>(string name) where T:Control=>options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var system=Field<CheckBox>("systemAudio");
            var mic=Field<CheckBox>("microphone");
            var repair=Field<Button>("repairDevices");
            var refresh=Field<Button>("refreshDevices");
            var hint=Field<TextBlock>("deviceNotice");
            const string pause="录制时隐藏工具栏，按 F8 暂停并调出控制条。";
            const string warning="麦克风组件不可用 · 仍可录系统声";
            void CheckCompactHint(bool restored)
            {
                options.UpdateLayout();
                var tooltip=ToolTip.GetTip(hint) as string;
                Check(hint.IsEffectivelyVisible && hint.Bounds.Width>0 &&
                    hint.Text==(restored ? pause : "按 F8 暂停 · 缺麦克风组件，可录系统声") &&
                    tooltip==(restored ? pause : pause+" "+warning) &&
                    !hint.TextLayout.TextLines.Any(line=>line.HasCollapsed),
                    $"F09-06 F09-09 fullscreen {area} restored={restored} notice={hint.Text} width={hint.Bounds.Width} tooltip={tooltip}");
            }
            void State(int source,string step)
            {
                options.UpdateLayout();
                Check(options.Availability is { Audio:missing, Camera:null } && options.Source==source &&
                    system.IsEffectivelyEnabled && system.IsChecked==(source==1) &&
                    !mic.IsEffectivelyEnabled && mic.IsChecked!=true &&
                    !Field<ComboBox>("microphoneDevice").IsEffectivelyEnabled &&
                    Field<ComboBox>("systemAudioDevice") is { IsEffectivelyEnabled:false, ItemCount:1 } device &&
                    device.SelectedItem?.ToString()=="由屏幕共享提供" &&
                    hint.IsEffectivelyVisible && (compact || hint.Text==warning) &&
                    repair.IsEffectivelyVisible && repair.IsEffectivelyEnabled && Field<Button>("start").IsEffectivelyEnabled,
                    $"F09-06 {step} mode {source}, mic disabled, notice={hint.Text}");
                if (compact) CheckCompactHint(false);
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
            if (compact)
            {
                // The disposable offline inventory and the running clone
                // are separate. Only the clone executes the fixture scanner.
                var scanner=Path.Combine(Env("RUNNER_TEMP")!,"flypin-mic-fixture");
                File.Copy(scanner,Path.Combine(appRoot,missing));
                File.WriteAllText(bundle.PathOf(missing),missing);
                File.SetUnixFileMode(bundle.PathOf(missing),UnixFileMode.UserRead | UnixFileMode.UserExecute);
                Check(bundle.Matches(),"F09-06 restored offline microphone entry");
                Press(CloseButton()!);
                await Wait(()=>Repair()==null && Options()==options && refresh.IsEffectivelyEnabled &&
                    Field<ComboBox>("microphoneDevice").ItemCount==3,"restored fixture microphone list");
                Check(options.Availability.Audio==null && mic.IsEffectivelyEnabled && options.Source==1 &&
                    !repair.IsVisible && Field<Button>("start").IsEffectivelyEnabled,
                    "F09-06 system sound retained after component refresh");
                CheckCompactHint(true);
                Press(Field<Button>("cancel"));
                Check(await run.WaitAsync(token)==null && Options()==null && !Directory.EnumerateFileSystemEntries(output).Any() &&
                    !Directory.EnumerateDirectories(scratch,".FlyPin-*").Any(),"F09-09 cancel before recording");
                return;
            }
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
