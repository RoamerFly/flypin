#if CLASSIC_NATIVE
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // No recorder, OS shortcut, capture or live input. LifecycleKey keeps
    // callbacks callable after release to exercise delayed native events.
    internal async Task CheckRecordingShortcut(IClassicDesktopStyleApplicationLifetime app)
    {
        string home=Path.Combine(Root,"env","data");
        if (app.MainWindow!=this || Portable.Data!=home || canReactivate || tray!=null || IsVisible ||
            registered.Count!=0 || Directory.EnumerateFileSystemEntries(home).Any())
            throw new IOException("Expected fresh isolated shortcut host");
        string[] all=["own","temporary","conflict","manual"];
        var parts=Environment.GetEnvironmentVariable("FLYPIN_RECORDING_SHORTCUT")?.Split(',') ?? all;
        if (parts.Except(all).Any() || parts.Distinct().Count()!=parts.Length)
            throw new ArgumentException("Unknown recording shortcut route");
        foreach (string part in parts)
        {
            Portable.Data=Directory.CreateDirectory(Path.Combine(home,part)).FullName;
            const string xml="""
                <Preferences><Hotkeys>true</Hotkeys><CaptureKey>F8</CaptureKey>
                <PinKey>Ctrl+2</PinKey><DelayKey>Alt+1</DelayKey><RestoreKey>Ctrl+3</RestoreKey>
                <ClosePinsKey>Alt+2</ClosePinsKey><CopyKey>Ctrl+F8</CopyKey></Preferences>
                """;
            string legacy=Path.Combine(Portable.Data,"settings.xml");
            File.WriteAllText(legacy,xml);
            if (part=="temporary") File.WriteAllText(Path.Combine(Portable.Data,"global-f1"),"0");
            var host=new SaveWindow();
            var calls=new List<int>();
            var keys=new List<LifecycleKey>();
            var temporary=new List<LifecycleKey>();
            bool occupied=part is "conflict" or "manual";
            int pauses=0;
            var modified=new ShortcutBinding("F8",2);
            LifecycleKey Active(ShortcutBinding key)=>(LifecycleKey)host.registered[key];
            bool Local()=>host.TryLocalShortcut(new KeyEventArgs {RoutedEvent=InputElement.KeyDownEvent,Key=Key.F8});
            IDisposable Begin()=>host.UseRecordingPause(this,()=>pauses++);
            host.bindShortcut=(_,chord,callback)=>
            {
                if (chord==RecordingF8 && occupied) throw new InvalidOperationException("externally held");
                var key=new LifecycleKey(chord,callback);
                keys.Add(key);
                return key;
            };
            host.testRecordingPause=(_,callback)=>
            {
                if (occupied) throw new InvalidOperationException("externally held");
                var key=new LifecycleKey(RecordingF8,callback);
                temporary.Add(key);
                return key;
            };
            host.interceptShortcut=index=>{ calls.Add(index); return true; };
            try
            {
                host.SetupShortcut(owner:true,portal:false);
                if (part=="manual")
                {
                    // Forbid automatic retry from satisfying the manual command.
                    host.retryAt=long.MaxValue;
                    var menu=host.BuildClassicTrayMenu();
                    var retry=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header==RetryShortcutLabel);
                    var notice=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header==host.shortcutError);
                    var retained=Active(modified);
                    retained.Fire();
                    Check(notice.IsVisible && !notice.IsEnabled && notice.Header!.Contains("F8") &&
                        retry.IsVisible && retry.IsEnabled && calls.SequenceEqual([5]) && keys.Count==5,
                        "F10-09 tray conflict names the occupied key while the other shortcut still dispatches");
                    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(9));
                    var clicked=typeof(NativeMenuItem).GetMethods(BindingFlags.NonPublic|BindingFlags.Instance)
                        .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal));
                    occupied=false;
                    clicked.Invoke(retry,null);
                    await InkUndoCase.Until(()=>host.Message.Text=="已恢复 1 个快捷键，全部 6 个可用。",
                        "manual retry feedback",stop.Token);
                    var recovered=Active(RecordingF8);
                    Check(!notice.IsVisible && host.shortcutError==null && !host.fullscreenTimer.IsEnabled &&
                        Active(modified)==retained && keys.Count==6 && !host.IsVisible,
                        "F10-09 tray command restores just one key in place and hides the conflict notice");
                    clicked.Invoke(retry,null);
                    await InkUndoCase.Until(()=>host.Message.Text=="全部 6 个快捷键已注册。",
                        "manual repeat feedback",stop.Token);
                    recovered.Fire();
                    retained.Fire();
                    Check(Active(RecordingF8)==recovered && keys.Count==6 && keys.All(k=>k.Released==0) &&
                        calls.SequenceEqual([5,0,5]) && !host.IsVisible,
                        "F10-09 second tray retry neither replaces working keys nor duplicates dispatch");
                }
                else if (part=="own")
                {
                    var original=Active(RecordingF8);
                    original.Fire();
                    Check(calls.SequenceEqual([0]) && host.registered.Count==6 && Local() && calls.Count==1,
                        "F10-14 1.0.1 F8 profile dispatches once and keeps the other five chords");
                    using (Begin())
                    {
                        original.Fire();
                        Active(modified).Fire();
                        Check(Local() && calls.SequenceEqual([0,5]) && pauses==1 && temporary.Count==0,
                            "F09-09 hidden controls borrow only F8, Ctrl+F8 remains independent");
                        bool refused=false;
                        try { using var second=Begin(); }
                        catch (InvalidOperationException) { refused=true; }
                        host.SyncBindings(true,true,true,host.RegisterBinding);
                        original.Fire();
                        Check(refused && host.registered.Count==0 && original.Released==0 && pauses==2,
                            "F09-09 fullscreen suspension keeps the sole pause route and rejects a second recorder");
                        host.SyncBindings(true,false,true,host.RegisterBinding);
                    }
                    original.Fire();
                    Check(Active(RecordingF8)==original && calls.SequenceEqual([0,5,0]) && pauses==2 &&
                        keys.Count(k=>k.Binding==RecordingF8)==1,"F09-09 pause restores original F8 without a second grab");
                    using (Begin())
                    {
                        host.ApplyBindings(["F7","Ctrl+2","Alt+1","F8","Alt+2","Ctrl+F8"]);
                        original.Fire();
                        Check(pauses==3 && calls.Count==3,"F09-09 reassignment cannot redirect an active pause key");
                    }
                    original.Fire();
                    Check(calls.SequenceEqual([0,5,0,3]),"F09-09 resume ordinary dispatch with the latest action");
                    using (Begin())
                    {
                        host.GlobalF1.IsChecked=false;
                        original.Fire();
                        Check(pauses==4 && original.Released==0 && host.registered.Count==0,
                            "F09-09 disabled global actions cannot strand a hidden recorder");
                    }
                    original.Fire();
                    Check(original.Released==1 && calls.Count==4 && pauses==4 && Local() && calls[^1]==3,
                        "F09-09 disabled profile releases native F8 once and keeps local fallback");
                }
                else if (part=="temporary")
                {
                    using (Begin())
                    {
                        temporary.Single().Fire();
                        Check(Local() && pauses==1 && calls.Count==0 && host.registered.Count==0,
                            "F09-09 temporary pause blocks local capture with global shortcuts off");
                    }
                    var retired=temporary.Single();
                    using (Begin())
                    {
                        retired.Fire();
                        host.GlobalF1.IsChecked=true;
                        temporary.Last().Fire();
                        Check(pauses==2 && retired.Released==1 && keys.All(k=>k.Binding!=RecordingF8),
                            "F09-09 stale message ignored, enabling shortcuts cannot take recording F8");
                    }
                    var current=Active(RecordingF8);
                    current.Fire();
                    Check(calls.SequenceEqual([0]) && temporary.All(k=>k.Released==1) &&
                        current!=temporary.Last(),"F09-09 temporary toolbar key replaced by main window binding");
                    var route=Begin();
                    host.ReleaseBindings();
                    route.Dispose();
                    current.Fire();
                    Check(calls.Count==1 && pauses==2 && host.recordingPause==null && keys.All(k=>k.Released==1),
                        "F09-09 owner shutdown releases live registrations once, later cleanup is inert");
                }
                else
                {
                    var other=Active(modified);
                    void Reject(string detail)
                    {
                        try { using var invalid=Begin(); }
                        catch (InvalidOperationException e) when (e.Message.Contains("F8") &&
                            e.Message.Contains(detail) && e.Message.Contains("缩小选区")) { return; }
                        throw new IOException("Expected explicit F8 failure before hiding controls");
                    }
                    Reject("占用");
                    other.Fire();
                    Check(host.recordingPause==null && temporary.Count==0 && calls.SequenceEqual([5]) &&
                        host.registered.Count==5 && keys.All(k=>k.Released==0),
                        "F09-09 external F8 conflict leaves other five keys intact and no recorder callback");
                    host.testRecordingPause=(_,_)=>throw new PlatformNotSupportedException();
                    Reject("此桌面");
                    occupied=false;
                    host.RefreshShortcut(true,out _);
                    Active(RecordingF8).Fire();
                    Check(calls.SequenceEqual([5,0]) && pauses==0 && host.shortcutError==null &&
                        host.registered.Count==6 && Active(modified)==other && keys.Count==6,
                        "F09-09 unsupported native registration is actionable and later retry preserves ordinary keys");
                }
                Check(File.ReadAllText(legacy)==xml,(part=="manual" ? "F10-09 " : "F10-14 ")+part+" leaves legacy XML unchanged");
            }
            finally
            {
                host.fullscreenTimer.Stop();
                host.ReleaseBindings();
                host.Close();
                Portable.Data=home;
            }
        }
    }
}
#endif
